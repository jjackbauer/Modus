using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Core.Io;
using Wip.Factory.Host.Factory;
using Wip.Factory.Telemetry;
using Xunit;

namespace Wip.Factory.Host.Tests;

/// <summary>
/// The lifecycle from an approved contract to review, and the production gate that refuses an attempt which
/// produced no attributable source. A deterministic runner stands in for the model here; the real-model path
/// is exercised end to end by the operator run, not by this suite.
/// </summary>
public sealed class ImplementationStageTests
{
    private const string Requirement = """
        ---
        title: Book catalog HTTP API
        supportedClass: aspnetcore-http-net10
        ---

        Create an HTTP JSON API to add, retrieve and delete books.

        ## Acceptance expectations
        - Creating a book returns 201 with a stable identifier.
        - Retrieving the identifier returns the created title.
        """;

    private sealed class ScriptedRunner : IImplementationStageRunner
    {
        private readonly ImplementationOutcome _outcome;

        public ScriptedRunner(ImplementationOutcome outcome) => _outcome = outcome;

        public int Calls { get; private set; }

        public ImplementationRequest? Last { get; private set; }

        public ValueTask<ImplementationOutcome> RunAsync(ImplementationRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;
            Last = request;
            return ValueTask.FromResult(_outcome);
        }
    }

    private static FactoryControlRoot Root(out string repository)
    {
        var basePath = Path.Combine(Path.GetTempPath(), "factory-impl-" + Guid.NewGuid().ToString("N"));
        repository = Path.Combine(basePath, "target");
        Directory.CreateDirectory(repository);

        var (root, error) = FactoryControlRoot.Resolve(repository, Path.Combine(basePath, "control"));
        Assert.NotNull(root);
        Assert.Null(error);
        return root!;
    }

    private static async Task<(FactoryRuntime Runtime, string WorkItemId)> ApprovedAsync(
        FactoryControlRoot root,
        IImplementationStageRunner? runner)
    {
        var runtime = new FactoryRuntime(root, runner);
        var submit = await runtime.SubmitAsync(Requirement);
        Assert.True(submit.Accepted, string.Join(";", submit.Errors));

        await runtime.RunAsync(16);
        var (proposal, _) = await runtime.ContractShowAsync(submit.WorkItemId!);
        Assert.NotNull(proposal);
        Assert.True((await runtime.ContractApproveAsync(submit.WorkItemId!, proposal!.ProposalDigest)).Ok);

        return (runtime, submit.WorkItemId!);
    }

    [Fact]
    public async Task Lifecycle_GivenApprovedContract_AdvancesThroughDeterministicGatesToInReview()
    {
        var root = Root(out _);
        var runner = new ScriptedRunner(ImplementationOutcome.Ok("base-1", "head-1", 3, "sha256:diff"));
        var (runtime, _) = await ApprovedAsync(root, runner);

        await runtime.RunAsync(16);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("InReview", status.State);
        Assert.Equal(1, runner.Calls);
        // The runner received the requirement text, not a placeholder.
        Assert.Contains("Book catalog", runner.Last!.RequirementText, StringComparison.Ordinal);
        Assert.Equal(2, runner.Last.Expectations.Count);
    }

    [Fact]
    public async Task Production_GivenEmptyDiff_FailsStage()
    {
        var root = Root(out _);
        // A runner that claims success but reports zero changed files: the factory must not believe it.
        var runner = new ScriptedRunner(new ImplementationOutcome(true, "base-1", "head-1", "sha256:diff", 0, null, null));
        var (runtime, _) = await ApprovedAsync(root, runner);

        await runtime.RunAsync(16);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("InImplementation", status.State);
        Assert.DoesNotContain("InReview", status.State, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_GivenConversationalAnswerWithoutDiff_FailsNoAttributableChange()
    {
        var root = Root(out _);
        var runner = new ScriptedRunner(ImplementationOutcome.Failed(ImplementationOutcome.NoAttributableChange));
        var (runtime, _) = await ApprovedAsync(root, runner);

        await runtime.RunAsync(16);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("InImplementation", status.State);
    }

    [Fact]
    public async Task Lifecycle_GivenNoImplementationRunner_FailsWithCategory()
    {
        var root = Root(out _);
        var (runtime, _) = await ApprovedAsync(root, runner: null);

        await runtime.RunAsync(16);

        var status = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("InImplementation", status.State);
    }

    [Fact]
    public async Task Lifecycle_GivenApprovedContract_ReachesRequirementsAlignedBeforeImplementation()
    {
        var root = Root(out _);
        var runner = new ScriptedRunner(ImplementationOutcome.Ok("b", "h", 1, "d"));
        var runtime = new FactoryRuntime(root, runner);

        var submit = await runtime.SubmitAsync(Requirement);
        await runtime.RunAsync(16);

        var afterProposal = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("Proposed", afterProposal.State);

        var (proposal, _) = await runtime.ContractShowAsync(submit.WorkItemId!);
        await runtime.ContractApproveAsync(submit.WorkItemId!, proposal!.ProposalDigest);

        // One pass advances to RequirementsAligned; the implementation must not run before that.
        await runtime.RunAsync(1);
        var first = Assert.Single(await runtime.StatusAsync());
        Assert.Equal("RequirementsAligned", first.State);
        Assert.Equal(0, runner.Calls);
    }

    [Fact]
    public async Task RealRunner_GivenRepeatedInvocations_PreservesWorkspaceButRecordsDistinctSessions()
    {
        var root = Root(out var repository);
        var init = new ProcessStartInfo("git") { WorkingDirectory = repository, UseShellExecute = false };
        init.ArgumentList.Add("init");
        init.ArgumentList.Add("-b");
        init.ArgumentList.Add("main");
        using (var git = Process.Start(init)!)
        {
            await git.WaitForExitAsync();
            Assert.Equal(0, git.ExitCode);
        }

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var endpoint = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/");
            var responses = ReplyToModelAsync(listener, 2, deadline.Token);
            var request = new ImplementationRequest("work-repeat", repository, Requirement, ["test expectation"]);
            var first = await new RealModelImplementationRunner(root, endpoint, "fixture-key")
                .RunAsync(request, deadline.Token);
            Assert.False(first.Succeeded);
            Assert.Equal(ImplementationOutcome.NoAttributableChange, first.FailureCategory);

            // An ignored file left in the existing worktree must survive a rework invocation.
            var worktrees = Path.Combine(root.Root, "worktrees");
            var workspace = Assert.Single(Directory.GetDirectories(worktrees));
            Assert.Equal("session-impl-work-repeat", Path.GetFileName(workspace));
            Directory.CreateDirectory(Path.Combine(workspace, "bin"));
            var marker = Path.Combine(workspace, "bin", "prior-attempt.txt");
            await File.WriteAllTextAsync(marker, "retained", deadline.Token);

            var second = await new RealModelImplementationRunner(root, endpoint, "fixture-key")
                .RunAsync(request with { ReworkContext = "repair prior attempt" }, deadline.Token);
            await responses;
            Assert.False(second.Succeeded);
            Assert.Equal(ImplementationOutcome.NoAttributableChange, second.FailureCategory);
            Assert.Equal(workspace, Assert.Single(Directory.GetDirectories(worktrees)));
            Assert.Equal("retained", await File.ReadAllTextAsync(marker, deadline.Token));

            var traces = await new LocalAgentSessionTraceStore(Path.Combine(root.Root, "telemetry"))
                .QueryAsync(new WorkItemId(request.WorkItemId), deadline.Token);
            Assert.Equal(2, traces.Count);
            Assert.NotEqual(traces[0].SessionId, traces[1].SessionId);
            Assert.All(traces, trace =>
            {
                Assert.Equal("Completed", trace.Outcome);
                Assert.Equal(7, trace.InputTokens);
                Assert.Equal(3, trace.OutputTokens);
                Assert.StartsWith("session-impl-attempt-", trace.SessionId.Value);
            });
        }
        finally
        {
            deadline.Cancel();
            listener.Stop();
        }
    }

    [Fact]
    public async Task RealRunner_GivenWorkspaceAlreadyLeased_CancellationCannotStartAnotherOwner()
    {
        var root = Root(out var repository);
        using var owner = await CrossProcessFileLock.AcquireAsync(
            Path.Combine(root.Root, "implementation-locks", "session-impl-work-busy.lock"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        var runner = new RealModelImplementationRunner(root, new Uri("http://127.0.0.1:1/"), "fixture-key");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await runner.RunAsync(new ImplementationRequest("work-busy", repository, Requirement, []), deadline.Token);
        });

        Assert.False(Directory.Exists(Path.Combine(root.Root, "worktrees", "session-impl-work-busy")));
        Assert.False(File.Exists(Path.Combine(root.Root, "telemetry", "session-traces.jsonl")));
    }

    // An HTTP fixture exercises the actual model adapter and runtime, not a live model or PA evidence.
    private static async Task ReplyToModelAsync(TcpListener listener, int count, CancellationToken token)
    {
        for (var i = 0; i < count; i++)
        {
            using var client = await listener.AcceptTcpClientAsync(token);
            var stream = client.GetStream();
            var header = new List<byte>();
            var one = new byte[1];
            do
            {
                await stream.ReadExactlyAsync(one, token);
                header.Add(one[0]);
                Assert.True(header.Count <= 16384);
            }
            while (header.Count < 4 || header[^4] != 13 || header[^3] != 10 || header[^2] != 13 || header[^1] != 10);

            var lengthHeader = Assert.Single(Encoding.ASCII.GetString(header.ToArray())
                .Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
                .Where(line => line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)));
            var length = int.Parse(lengthHeader.Split(':')[1], System.Globalization.CultureInfo.InvariantCulture);
            await stream.ReadExactlyAsync(new byte[length], token);

            const string body = """{"model":"deepseek-chat","choices":[{"message":{"role":"assistant","content":"DONE"},"finish_reason":"stop"}],"usage":{"prompt_tokens":7,"completion_tokens":3}}""";
            var reply = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\nConnection: close\r\n\r\n{body}";
            await stream.WriteAsync(Encoding.UTF8.GetBytes(reply), token);
        }
    }
}
