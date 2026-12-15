using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wip.Factory.Core.Io;

namespace Wip.Factory.Adaptation.Improvement;

/// <summary>
/// Local cross-session hypothesis ledger. One immutable record per identity; a successful publication
/// survives reopening the ledger. The caller remains responsible for the provenance of evidence refs.
/// </summary>
public sealed class DurableHypothesisLedger
{
    private readonly string _root;
    private readonly string _lockPath;

    public DurableHypothesisLedger(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _root = Path.GetFullPath(directory);
        Directory.CreateDirectory(_root);
        _lockPath = Path.Combine(_root, "hypotheses.lock");
    }

    public async ValueTask<HypothesisArtifact> PublishAsync(
        string hypothesisId, string statement, IReadOnlyList<string> evidenceRefs,
        DateTimeOffset publishedAtUtc, CancellationToken cancellationToken = default)
    {
        var artifact = HypothesisLedger.CreateArtifact(hypothesisId, statement, evidenceRefs, publishedAtUtc);
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var path = PathFor(hypothesisId);
        var existing = await ReadAsync(path, hypothesisId, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (existing.ContentDigest == artifact.ContentDigest) return existing;
            throw new InvalidOperationException($"Hypothesis '{hypothesisId}' is already published and immutable.");
        }

        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, artifact, cancellationToken: cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
        return artifact;
    }

    public async ValueTask<HypothesisArtifact?> GetAsync(string hypothesisId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hypothesisId);
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return await ReadAsync(PathFor(hypothesisId), hypothesisId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Return a verified immutable snapshot of publications, including historical records.
    /// A publication alone does not establish a completed reflection or a verified conjecture.</summary>
    public async ValueTask<IReadOnlyList<HypothesisArtifact>> ListPublishedAsync(
        CancellationToken cancellationToken = default)
    {
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var publications = new List<HypothesisArtifact>();
        foreach (var path in Directory.EnumerateFiles(_root, "*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var artifact = await ReadAsync(path, null, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("Hypothesis disappeared during enumeration.");
            publications.Add(artifact);
        }
        return publications.AsReadOnly();
    }

    private string PathFor(string id)
        => Path.Combine(_root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant() + ".json");

    private async ValueTask<HypothesisArtifact?> ReadAsync(
        string path, string? expectedId, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<HypothesisArtifact>(bytes);
            if (stored is null || string.IsNullOrWhiteSpace(stored.HypothesisId) ||
                (expectedId is not null && !string.Equals(stored.HypothesisId, expectedId, StringComparison.Ordinal)) ||
                !string.Equals(path, PathFor(stored.HypothesisId), StringComparison.Ordinal))
                throw new InvalidDataException("Stored hypothesis identity does not match its ledger key.");
            var verified = HypothesisLedger.CreateArtifact(stored.HypothesisId, stored.Statement,
                stored.EvidenceRefs, stored.PublishedAtUtc);
            if (!string.Equals(stored.ContentDigest, verified.ContentDigest, StringComparison.Ordinal))
                throw new InvalidDataException("Stored hypothesis does not match its content digest.");
            return verified; // Reconstitute the read-only evidence snapshot, not the deserialized mutable list.
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException("Stored hypothesis is malformed.", exception);
        }
    }
}
