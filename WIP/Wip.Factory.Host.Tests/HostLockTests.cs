using Wip.Factory.Adaptation.Improvement;
using Wip.Factory.Host.Factory;
using Xunit;

namespace Wip.Factory.Host.Tests;

/// <summary>
/// One exclusive writer per control root (v0.3 §5.3). The lock is an OS handle, so this exercises real
/// file locking rather than a process-local flag.
/// </summary>
public sealed class HostLockTests
{
    private const string Requirement = """
        ---
        title: Ping HTTP API
        supportedClass: aspnetcore-http-net10
        ---

        Create an HTTP JSON API with a health endpoint.

        ## Acceptance expectations
        - GET /ping returns 200.
        """;

    private static FactoryControlRoot Root(out string lockPath)
    {
        var basePath = Path.Combine(Path.GetTempPath(), "factory-lock-" + Guid.NewGuid().ToString("N"));
        var repository = Path.Combine(basePath, "target");
        Directory.CreateDirectory(repository);

        var (root, error) = FactoryControlRoot.Resolve(repository, Path.Combine(basePath, "control"));
        Assert.NotNull(root);
        Assert.Null(error);

        root!.EnsureCreated();
        lockPath = Path.Combine(root.LocksPath, "run.lock");
        return root;
    }

    [Fact]
    public async Task Host_GivenConcurrentRun_ExitsHostLockHeld()
    {
        var root = Root(out var lockPath);

        // Simulate another process holding the run lock.
        await using var held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        var (reports, error) = await new FactoryRuntime(root).RunExclusiveAsync();

        Assert.Equal("host-lock-held", error);
        Assert.Empty(reports);
    }

    [Fact]
    public async Task Host_GivenLockReleased_RunsNormally()
    {
        var root = Root(out var lockPath);
        var runtime = new FactoryRuntime(root);
        await runtime.SubmitAsync(Requirement);

        var (reports, error) = await runtime.RunExclusiveAsync();

        Assert.Null(error);
        Assert.NotEmpty(reports);

        // The lock is released, so a later run can take it.
        await using var again = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Assert.True(again.CanWrite);
    }

    [Fact]
    public async Task Host_GivenPendingReflections_ReconcilesOnlyPublishedUnderExclusiveRun()
    {
        var root = Root(out var lockPath);
        var journal = new DurableReflectionAttemptJournal(Path.Combine(root.Root, "reflection", "attempts"));
        var hypotheses = new DurableHypothesisLedger(Path.Combine(root.Root, "reflection", "hypotheses"));
        var now = DateTimeOffset.UtcNow;
        const string scope = """{"EvidenceRefs":["trace:a"]}""";
        Assert.True(await journal.TryBeginAsync("reflection:published", scope, now));
        Assert.True(await journal.TryBeginAsync("reflection:unknown", scope, now));
        var hypothesis = await hypotheses.PublishAsync("reflection:published", "A conjecture", ["trace:a"], now);

        await using (var held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("host-lock-held", (await new FactoryRuntime(root).RunExclusiveAsync()).Error);
            Assert.Null((await journal.GetAsync("reflection:published"))!.CompletedAtUtc);
        }

        var runtime = new FactoryRuntime(root); // No implementation runner or model credentials.
        Assert.Null((await runtime.RunExclusiveAsync()).Error);
        var completed = (await journal.GetAsync("reflection:published"))!;
        Assert.Equal(hypothesis.ContentDigest, completed.HypothesisDigest);
        Assert.Equal(hypothesis.PublishedAtUtc, completed.CompletedAtUtc);
        Assert.Null((await journal.GetAsync("reflection:unknown"))!.CompletedAtUtc);
        Assert.Null(await hypotheses.GetAsync("reflection:unknown"));
        Assert.Empty(await runtime.StatusAsync());

        Assert.Null((await new FactoryRuntime(root).RunExclusiveAsync()).Error);
        Assert.Equal(completed, await journal.GetAsync("reflection:published"));
        Assert.False(Directory.Exists(Path.Combine(root.Root, "reflection", "budget")));
    }

    [Fact]
    public async Task Host_GivenConflictingReflection_RefusesDrainAndReleasesLock()
    {
        var root = Root(out var lockPath);
        var journal = new DurableReflectionAttemptJournal(Path.Combine(root.Root, "reflection", "attempts"));
        var hypotheses = new DurableHypothesisLedger(Path.Combine(root.Root, "reflection", "hypotheses"));
        var now = DateTimeOffset.UtcNow;
        Assert.True(await journal.TryBeginAsync("reflection:conflict", """{"EvidenceRefs":["trace:a"]}""", now));
        await hypotheses.PublishAsync("reflection:conflict", "A conjecture", ["trace:b"], now);

        var runtime = new FactoryRuntime(root);
        Assert.True((await runtime.SubmitAsync(Requirement)).Accepted);
        var before = Assert.Single(await runtime.StatusAsync());
        var (reports, error) = await runtime.RunExclusiveAsync();
        Assert.Equal("reflection-recovery-integrity-conflict", error);
        Assert.Empty(reports);
        Assert.Equal(before, Assert.Single(await runtime.StatusAsync()));
        Assert.Null((await journal.GetAsync("reflection:conflict"))!.CompletedAtUtc);
        await using var again = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        Assert.True(again.CanWrite);
    }
}
