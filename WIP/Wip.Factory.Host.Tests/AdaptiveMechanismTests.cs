using Wip.Abstractions.Identifiers;
using Wip.Factory.Adaptation;
using Wip.Factory.Blackboard;
using Wip.Factory.Contracts.Blackboard;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Core.Fanout;
using Xunit;

namespace Wip.Factory.Host.Tests;

public class AdaptiveMechanismTests
{
    private static readonly AgentDefinitionId Role = new("factory.review");
    private static readonly HashSet<AgentDefinitionId> Admitted = [Role];

    [Fact]
    public async Task Adaptive_GivenScopedDependencies_RejectsPartialStaleAndPrivateReads()
    {
        var board = new FactoryBlackboard();
        var compiler = new ContextCompiler();
        var identity = new AgentExecutionIdentity(Role, new(1), new("session"), "review");
        var query = new ContextQuery(new("work"), Role, new(1), [], 10);
        async Task<BlackboardReference> Publish(string key, BlackboardSensitivity sensitivity, string role) =>
            await board.PublishAsync(new(new(key), "v1", BlackboardView.WorkAndDependencies, "store", key,
                sensitivity, role, 5), identity with { Role = role }, default);
        var shared = await Publish("contract", BlackboardSensitivity.Shared, "implementation");
        var privateFact = await Publish("private", BlackboardSensitivity.RolePrivate, "implementation");
        var holdout = await Publish("evaluation", BlackboardSensitivity.Holdout, "review");
        var item = await Publish("item", BlackboardSensitivity.RolePrivate, "review");
        var advice = await Publish("advice", BlackboardSensitivity.Shared, "review");
        ContextNode[] graph = [new(item, [shared.ArtifactId], true), new(shared, [], false), new(advice, [], false, 10)];
        var result = await compiler.CompileAsync(board, query, identity, graph);
        Assert.Equal([shared, item], result.References);
        Assert.Equal(["advice"], result.TruncatedArtifactIds);
        foreach (var denied in new[] { privateFact, holdout, shared with { Version = "v0" } })
            await Assert.ThrowsAsync<InvalidDataException>(async () =>
                await compiler.CompileAsync(board, query, identity, [new(denied, [], true)]));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await compiler.CompileAsync(board, query with { TokenBudget = 9 }, identity, graph));
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await compiler.CompileAsync(board, query, identity, [graph[0], new(shared, [item.ArtifactId], false)]));
    }

    private static ActorJob Job(string key, int weight, params string[] parents) =>
        new(new(key), Role, parents.Select(x => new WorkItemId(x)).ToArray(), new("v1"), weight, 1, []);

    [Fact]
    public async Task Adaptive_GivenReplan_InvalidatesOnlyAffectedDescendants()
    {
        ActorJob[] plan = [Job("other", 2), Job("build", 1), Job("review", 5, "build"), Job("gate", 3, "review")];
        var scheduler = new ActorScheduler();
        var calls = new List<string>();
        Task<ArtifactIdVersion> Run(ActorJob job, CancellationToken ct)
        {
            calls.Add(job.Id.Value);
            return Task.FromResult(new ArtifactIdVersion(job.Id.Value + job.Input.Value));
        }
        var receipts = await scheduler.RunAsync(plan, Admitted, 1, 4, Run);
        Assert.Equal(["build", "review", "gate", "other"], calls);
        calls.Clear();
        await scheduler.RunAsync(plan, Admitted, 2, 0, Run, receipts);
        Assert.Empty(calls);
        plan[1] = plan[1] with { Input = new("v2") };
        await Assert.ThrowsAsync<InvalidDataException>(() => scheduler.RunAsync(plan, Admitted, 2, 2, Run, receipts));
        Assert.Empty(calls);
        await scheduler.RunAsync(plan, Admitted, 2, 3, Run, receipts);
        Assert.Equal(["build", "review", "gate"], calls);
        await Assert.ThrowsAsync<InvalidDataException>(() => scheduler.RunAsync(
            [Job("a", 1, "b"), Job("b", 1, "a")], Admitted, 2, 2, Run));
        await Assert.ThrowsAsync<InvalidDataException>(() => scheduler.RunAsync(plan, new HashSet<AgentDefinitionId>(), 2, 4, Run));
    }

    [Fact]
    public async Task Adaptive_GivenConflictOrFault_SerializesWritesAndCancelsSiblings()
    {
        var scheduler = new ActorScheduler();
        var a = Job("a", 1) with { Writes = [new("file")] };
        var b = a with { Id = new("b") };
        int active = 0;
        await scheduler.RunAsync([a, b], Admitted, 2, 2, async (job, token) =>
        {
            Assert.Equal(1, ++active);
            await Task.Yield();
            active--;
            return job.Input;
        });
        bool cancelled = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => scheduler.RunAsync(
            [a, Job("b", 1)], Admitted, 2, 2, async (job, token) =>
            {
                if (job.Id == a.Id) throw new InvalidOperationException();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally { cancelled = token.IsCancellationRequested; }
                return job.Input;
            }));
        Assert.True(cancelled);
    }

    [Fact]
    public async Task Adaptive_GivenPaidReviewFault_DrainsSiblingAndDoesNotStartQueuedWork()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new List<string>();
        bool settled = false;
        var group = new ActorScheduler().RunAsync([Job("a", 1), Job("b", 1), Job("c", 1)],
            Admitted, 2, 3, async (job, token) =>
            {
                started.Add(job.Id.Value);
                if (job.Id.Value == "a") throw new InvalidOperationException("review failed");
                await release.Task.WaitAsync(token);
                settled = true;
                return job.Input;
            }, drainOnFailure: true);
        Assert.False(group.IsCompleted);
        release.SetResult();
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => group);
        Assert.Equal("review failed", failure.Message);
        Assert.Equal(["a", "b"], started);
        Assert.True(settled);
    }

    [Fact]
    public void Adaptive_GivenVerifiedProgressOrLimit_RestoresPrimary()
    {
        var router = new ModelRouter(RoutingPolicy.Default with
        {
            Mode = RoutingMode.Sticky, Expert = new(new("glm-5.3"), 10, 20, 40)
        });
        var stuck = new RoutingSignal(2, 0, false, false, false, 0);
        Assert.Equal(RouteKind.Escalated, router.Select(stuck).Kind);
        Assert.Equal(RouteKind.Primary, router.Select(stuck with { VerifiedProgress = true }).Kind);
        Assert.Equal(RouteKind.Primary, router.Select(stuck with { Interventions = 2 }).Kind);
    }
}
