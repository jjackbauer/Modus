using Wip.Abstractions.Identifiers;
using Wip.Factory.Adaptation.Improvement;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Contracts.Telemetry;
using Wip.Factory.Telemetry;
using Xunit;

namespace Wip.Factory.Agents.Tests;

public sealed class EvidenceBoundReflectionAdmissionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wip-reflection-evidence", Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly WorkItemId Item = new("W-1042");
    private static readonly AgentDefinitionId Definition = new("factory.review-analyst");
    private static readonly AgentProfileVersion Version = new(1);

    private LocalAgentSessionTraceStore Store() => new(Path.Combine(_root, "traces"));
    private EvidenceBoundReflectionAdmission Admission() => new(Store(),
        new DurableAgentReflectionPolicy(Path.Combine(_root, "budget")));

    private static AgentSessionTrace Trace(string session, DateTimeOffset at) => new(
        new SessionId(session), Item, Definition, Version, new ModelId("deepseek-chat"),
        120, 40, "Failed", "MaxStepsReached", [], "observed failure", at);

    private async ValueTask<ReflectionEvidenceDecision> Decide(DateTimeOffset at) =>
        await Admission().DecideAsync(Item, Definition, Version, "MaxStepsReached",
            TimeSpan.FromDays(7), at);

    [Fact]
    public async Task Decide_GivenRepeatedObservationsOfOneSession_DoesNotManufactureSamples()
    {
        var store = Store();
        for (var i = 0; i < 5; i++)
            await store.AppendAsync(Trace("one", Start.AddMinutes(-i)));
        var result = await Decide(Start);
        Assert.Equal(AgentReflectionPolicy.InsufficientSamples, result.Decision.Reason);
        Assert.Single(result.Sessions);

        await store.AppendAsync(Trace("two", Start));
        await store.AppendAsync(Trace("three", Start));
        result = await Decide(Start);
        Assert.True(result.Decision.ShouldReflect);
        Assert.Equal(3, result.Sessions.Count);
    }

    [Fact]
    public async Task Decide_GivenUnrelatedOrOutOfWindowObservations_UsesOnlyScopedEvidence()
    {
        var store = Store();
        await store.AppendAsync(Trace("valid", Start));
        await store.AppendAsync(Trace("other-work", Start) with { WorkItemId = new WorkItemId("W-other") });
        await store.AppendAsync(Trace("other-role", Start) with { AgentDefinitionId = new AgentDefinitionId("factory.operations-analyst") });
        await store.AppendAsync(Trace("other-version", Start) with { AgentProfileVersion = new AgentProfileVersion(2) });
        await store.AppendAsync(Trace("other-category", Start) with { FailureCategory = "Timeout" });
        await store.AppendAsync(Trace("old", Start.AddDays(-8)));
        await store.AppendAsync(Trace("future", Start.AddHours(1)));
        var result = await Decide(Start);
        Assert.Equal(AgentReflectionPolicy.InsufficientSamples, result.Decision.Reason);
        Assert.Equal("valid", Assert.Single(result.Sessions).Value);
    }

    [Fact]
    public async Task Decide_GivenMultipleRowsAndUnrelatedTraces_ReturnsOnlyCanonicalObservedCounters()
    {
        var store = Store();
        await store.AppendAsync(Trace("a", Start) with { InputTokens = 999 });
        await store.AppendAsync(Trace("a", Start.AddMinutes(-1)) with { InputTokens = 17, OutputTokens = 3 });
        await store.AppendAsync(Trace("b", Start));
        await store.AppendAsync(Trace("c", Start));
        await store.AppendAsync(Trace("unrelated", Start) with { FailureCategory = "Timeout", InputTokens = 888 });
        var result = await Decide(Start);
        Assert.True(result.Decision.ShouldReflect);
        Assert.Equal(result.Sessions.ToArray(), result.Observations.Select(x => x.Session).ToArray());
        var first = result.Observations[0];
        Assert.Equal("a", first.Session.Value);
        Assert.Equal(Start.AddMinutes(-1), first.RecordedAtUtc);
        Assert.Equal(17, first.InputTokens);
        Assert.Equal(3, first.OutputTokens);
        Assert.DoesNotContain(result.Observations, x => x.InputTokens == 999 || x.InputTokens == 888);
    }

    [Fact]
    public async Task Decide_GivenRestartAndSameCohort_DoesNotAdmitAnotherReflection()
    {
        var store = Store();
        foreach (var id in new[] { "c", "a", "b" })
            await store.AppendAsync(Trace(id, Start));
        var first = await Decide(Start);
        Assert.True(first.Decision.ShouldReflect);
        Assert.Equal(new[] { "a", "b", "c" }, first.Sessions.Select(x => x.Value).ToArray());

        // A later report of an already observed failure is not an additional session.
        await store.AppendAsync(Trace("a", Start.AddHours(25)));
        var replay = await Decide(Start.AddHours(25));
        Assert.Equal(AgentReflectionPolicy.DuplicateReason, replay.Decision.Reason);
        await store.AppendAsync(Trace("d", Start.AddHours(25)));
        Assert.True((await Decide(Start.AddHours(25))).Decision.ShouldReflect);
    }

    [Fact]
    public async Task Decide_GivenCategoryWithoutFailedOutcome_DoesNotReserveBudget()
    {
        var store = Store();
        await store.AppendAsync(Trace("valid", Start));
        await store.AppendAsync(Trace("completed", Start) with { Outcome = "Completed" });
        await store.AppendAsync(Trace("unknown", Start) with { Outcome = "Unknown" });

        var refused = await Decide(Start);
        Assert.False(refused.Decision.ShouldReflect);
        Assert.Equal(AgentReflectionPolicy.InsufficientSamples, refused.Decision.Reason);
        Assert.Equal("valid", Assert.Single(refused.Sessions).Value);
        Assert.Equal(3, (await store.QueryAsync(Item)).Count);

        // A later genuine failed postcondition may coexist with a completed dispatch.
        await store.AppendAsync(Trace("completed", Start) with { InputTokens = 0, OutputTokens = 0 });
        await store.AppendAsync(Trace("unknown", Start));
        var admitted = await Decide(Start);
        Assert.True(admitted.Decision.ShouldReflect);
        Assert.Equal(new[] { "completed", "unknown", "valid" }, admitted.Sessions.Select(x => x.Value).ToArray());
        Assert.Equal(0, admitted.Observations[0].InputTokens);
    }

    [Fact]
    public async Task Decide_GivenInvalidCounters_DoesNotCountOrSelectThoseRows()
    {
        var store = Store();
        await store.AppendAsync(Trace("a", Start.AddMinutes(-2)) with { InputTokens = -1 });
        await store.AppendAsync(Trace("b", Start.AddMinutes(-1)) with { OutputTokens = -1 });
        await store.AppendAsync(Trace("c", Start));
        var refused = await Decide(Start);
        Assert.Equal(AgentReflectionPolicy.InsufficientSamples, refused.Decision.Reason);
        Assert.Equal("c", Assert.Single(refused.Sessions).Value);

        await store.AppendAsync(Trace("a", Start) with { InputTokens = 0, OutputTokens = 0 });
        await store.AppendAsync(Trace("b", Start));
        var admitted = await Decide(Start);
        Assert.True(admitted.Decision.ShouldReflect);
        Assert.Equal(3, admitted.Observations.Count);
        Assert.All(admitted.Observations, row =>
        {
            Assert.Equal(Start, row.RecordedAtUtc);
            Assert.True(row.InputTokens >= 0);
            Assert.True(row.OutputTokens >= 0);
        });
        Assert.Equal(5, (await store.QueryAsync(Item)).Count);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
