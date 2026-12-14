using System.Text.Json.Nodes;
using Wip.Factory.Adaptation.Improvement;
using Xunit;

namespace Wip.Factory.Agents.Tests;

public sealed class DurableAgentReflectionPolicyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wip-reflection-budget", Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Start = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);

    private DurableAgentReflectionPolicy Policy(int max = 1) =>
        new(_root, cooldown: TimeSpan.FromHours(6), maxPerWindow: max);

    private static ReflectionSignal Signal(string reason, DateTimeOffset observed, int samples = 8) =>
        new(reason, observed, samples);

    [Fact]
    public async Task Decide_GivenRestart_PreservesCooldownWindowAndDeduplication()
    {
        var signal = Signal("failure-rate", Start);
        Assert.True((await Policy().DecideAsync(signal, Start)).ShouldReflect);
        Assert.Equal(AgentReflectionPolicy.CooldownActive,
            (await Policy().DecideAsync(Signal("other", Start.AddHours(1)), Start.AddHours(1))).Reason);
        Assert.Equal(AgentReflectionPolicy.BudgetExhausted,
            (await Policy().DecideAsync(Signal("other", Start.AddHours(6)), Start.AddHours(6))).Reason);
        Assert.Equal(AgentReflectionPolicy.DuplicateReason,
            (await Policy().DecideAsync(signal with { ObservedAtUtc = Start.ToOffset(TimeSpan.FromHours(3)) },
                Start.AddHours(24))).Reason);
        Assert.True((await Policy().DecideAsync(Signal("other", Start.AddHours(24)), Start.AddHours(24))).ShouldReflect);
    }

    [Fact]
    public async Task Decide_GivenConcurrentInstances_ReservesOnlyOneSlot()
    {
        // Start both callers together; the filesystem lease, not a shared object, serializes them.
        using var start = new ManualResetEventSlim(false);
        var tasks = new[] { "first", "second" }.Select(reason => Task.Run(async () =>
        {
            var policy = Policy();
            start.Wait();
            return await policy.DecideAsync(Signal(reason, Start), Start);
        })).ToArray();
        start.Set();
        var decisions = await Task.WhenAll(tasks);
        Assert.Single(decisions, result => result.ShouldReflect);
        Assert.Single(decisions, result => !result.ShouldReflect);
        Assert.Equal(AgentReflectionPolicy.BudgetExhausted,
            (await Policy().DecideAsync(Signal("third", Start.AddHours(7)), Start.AddHours(7))).Reason);
    }

    [Fact]
    public async Task DecideForAttempt_GivenChangedCohortAfterRestart_LeavesBudgetForAnotherAttempt()
    {
        // Retain compatibility with an unkeyed admission and its original digest shape.
        Assert.True((await Policy().DecideAsync(Signal("legacy", Start), Start)).ShouldReflect);
        var first = Start.AddHours(25);
        Assert.True((await Policy().DecideForAttemptAsync(Signal("cohort-a", first), first, "attempt-a")).ShouldReflect);
        var later = first.AddHours(25);
        var path = Path.Combine(_root, "reflection-admissions.json");
        var before = await File.ReadAllTextAsync(path);
        var retry = await Policy().DecideForAttemptAsync(Signal("changed-cohort", later), later, "attempt-a");
        Assert.Equal(DurableAgentReflectionPolicy.AttemptAlreadyReserved, retry.Reason);
        Assert.False(retry.ShouldReflect);
        Assert.Equal(before, await File.ReadAllTextAsync(path));
        Assert.True((await Policy().DecideForAttemptAsync(Signal("changed-cohort", later), later, "attempt-b")).ShouldReflect);
    }

    [Fact]
    public async Task DecideForAttempt_GivenCompetingCohorts_ReservesIdentityOnceEvenWithSpareCapacity()
    {
        DurableAgentReflectionPolicy Open() => new(_root, cooldown: TimeSpan.Zero, maxPerWindow: 3);
        using var start = new ManualResetEventSlim(false);
        var tasks = new[] { "cohort-a", "cohort-b" }.Select(reason => Task.Run(async () =>
        {
            var policy = Open();
            start.Wait();
            return await policy.DecideForAttemptAsync(Signal(reason, Start), Start, "shared-attempt");
        })).ToArray();
        start.Set();
        var decisions = await Task.WhenAll(tasks);
        Assert.Single(decisions, result => result.ShouldReflect);
        Assert.Single(decisions, result => result.Reason == DurableAgentReflectionPolicy.AttemptAlreadyReserved);
        Assert.True((await Open().DecideForAttemptAsync(Signal("distinct", Start), Start, "other-attempt")).ShouldReflect);
    }

    [Fact]
    public async Task Decide_GivenInsufficientSamplesOrInvalidSignal_DoesNotConsumeCapacity()
    {
        Assert.Equal(AgentReflectionPolicy.InsufficientSamples,
            (await Policy().DecideAsync(Signal("thin", Start, 2), Start)).Reason);
        Assert.Equal(DurableAgentReflectionPolicy.InvalidSignal,
            (await Policy().DecideAsync(Signal("future", Start.AddHours(1)), Start)).Reason);
        Assert.Equal(DurableAgentReflectionPolicy.InvalidSignal,
            (await Policy().DecideAsync(Signal("metric", Start) with { MetricValue = double.NaN }, Start)).Reason);
        Assert.True((await Policy().DecideAsync(Signal("valid", Start), Start)).ShouldReflect);
    }

    [Fact]
    public async Task Decide_GivenChangedSettingsOrClockRegression_DoesNotResetBudget()
    {
        Assert.True((await Policy().DecideAsync(Signal("initial", Start), Start)).ShouldReflect);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Policy(max: 3).DecideAsync(Signal("new", Start.AddHours(7)), Start.AddHours(7)).AsTask());
        Assert.Equal(DurableAgentReflectionPolicy.ClockRegression,
            (await Policy().DecideAsync(Signal("earlier", Start.AddHours(-1)), Start.AddHours(-1))).Reason);
        Assert.Equal(AgentReflectionPolicy.BudgetExhausted,
            (await Policy().DecideAsync(Signal("new", Start.AddHours(7)), Start.AddHours(7))).Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Decide_GivenCorruptedBudget_FailsClosed(bool malformed)
    {
        Assert.True((await Policy().DecideAsync(Signal("initial", Start), Start)).ShouldReflect);
        var path = Path.Combine(_root, "reflection-admissions.json");
        if (malformed)
        {
            await File.WriteAllTextAsync(path, "{");
        }
        else
        {
            var document = JsonNode.Parse(await File.ReadAllTextAsync(path))!;
            document["State"]!["Admissions"]!.AsArray().Clear();
            await File.WriteAllTextAsync(path, document.ToJsonString());
        }
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Policy().DecideAsync(Signal("new", Start.AddHours(25)), Start.AddHours(25)).AsTask());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
