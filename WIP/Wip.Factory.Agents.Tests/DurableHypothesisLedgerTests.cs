using Wip.Factory.Adaptation.Improvement;
using Xunit;

namespace Wip.Factory.Agents.Tests;

public sealed class DurableHypothesisLedgerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "factory-hypotheses", Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);
    private DurableHypothesisLedger Ledger() => new(_root);

    [Fact]
    public async Task Hypothesis_GivenRestartAndIdenticalReplay_PreservesPublicationAndSnapshot()
    {
        var refs = new List<string> { "trace:original" };
        var first = await Ledger().PublishAsync("H-1", "Investigate", refs, Now);
        refs[0] = "trace:changed";
        var recovered = await Ledger().GetAsync("H-1");
        Assert.NotNull(recovered);
        Assert.Equal(first.ContentDigest, recovered.ContentDigest);
        Assert.Equal(Now, recovered.PublishedAtUtc);
        Assert.Equal("trace:original", Assert.Single(recovered.EvidenceRefs));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)recovered.EvidenceRefs)[0] = "tampered");
        var replay = await Ledger().PublishAsync("H-1", "Investigate", ["trace:original"], Now);
        Assert.Equal(first.ContentDigest, replay.ContentDigest);
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            { await Ledger().PublishAsync("H-1", "Investigate", ["trace:original"], Now.AddMinutes(1)); });
    }

    [Fact]
    public async Task Hypothesis_GivenConcurrentConflictingPublication_PreservesOneRecord()
    {
        var first = Ledger();
        var second = Ledger();
        async Task<bool> TryPublish(DurableHypothesisLedger ledger, string statement)
        {
            try { await ledger.PublishAsync("H-race", statement, ["trace:a"], Now); return true; }
            catch (InvalidOperationException) { return false; }
        }

        var results = await Task.WhenAll(Task.Run(() => TryPublish(first, "first")),
            Task.Run(() => TryPublish(second, "second")));
        Assert.Single(results, result => result);
        var stored = await Ledger().GetAsync("H-race");
        Assert.NotNull(stored);
        Assert.Equal(results[0] ? "first" : "second", stored.Statement);
        Assert.Single(Directory.EnumerateFiles(_root, "*.json"));
    }

    [Theory]
    [InlineData("Investigate", "Rewritten")]
    [InlineData("H-original", "H-other")]
    [InlineData("2026-11-18", "2026-11-19")]
    public async Task Hypothesis_GivenChangedStoredContent_FailsClosed(string oldValue, string newValue)
    {
        await Ledger().PublishAsync("H-original", "Investigate", ["trace:a"], Now);
        var path = Assert.Single(Directory.EnumerateFiles(_root, "*.json"));
        var text = await File.ReadAllTextAsync(path);
        Assert.Contains(oldValue, text);
        await File.WriteAllTextAsync(path, text.Replace(oldValue, newValue, StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(async () => { await Ledger().GetAsync("H-original"); });
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            { await Ledger().PublishAsync("H-original", "Investigate", ["trace:a"], Now); });
    }

    [Fact]
    public async Task Hypothesis_GivenDistinctIdentitiesAndSameClaim_RetainsBoth()
    {
        var one = await Ledger().PublishAsync("H-a", "Same claim", ["trace:a"], Now);
        var two = await Ledger().PublishAsync("H-b", "Same claim", ["trace:a"], Now);
        Assert.NotEqual(one.ContentDigest, two.ContentDigest);
        Assert.Equal(one.ContentDigest, (await Ledger().GetAsync("H-a"))!.ContentDigest);
        Assert.Equal(two.ContentDigest, (await Ledger().GetAsync("H-b"))!.ContentDigest);
        Assert.Null(await Ledger().GetAsync("H-missing"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
