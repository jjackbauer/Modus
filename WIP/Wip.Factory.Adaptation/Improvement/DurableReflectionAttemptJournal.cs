using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wip.Factory.Core.Io;

namespace Wip.Factory.Adaptation.Improvement;

/// <summary>An observed dispatch attempt, not a delivery, verified conjecture or acceptance record.
/// No completion means the execution outcome is unknown; it must not be automatically replayed.</summary>
public sealed record ReflectionAttemptRecord(string AttemptId, string EvidenceScope,
    DateTimeOffset AdmittedAtUtc, DateTimeOffset? CompletedAtUtc,
    string? HypothesisDigest, string? FailureCategory);

/// <summary>Local journal of admitted reflection dispatches. One identity can be started only once.
/// A separate budget reservation precedes the journal; this is not a transaction with the model
/// runtime or hypothesis ledger.</summary>
public sealed class DurableReflectionAttemptJournal
{
    private readonly string _root;
    private readonly string _lockPath;

    public DurableReflectionAttemptJournal(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _root = Path.GetFullPath(directory);
        Directory.CreateDirectory(_root);
        _lockPath = Path.Combine(_root, "reflection-attempts.lock");
    }

    public async ValueTask<bool> TryBeginAsync(string attemptId, string evidenceScope,
        DateTimeOffset admittedAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attemptId);
        ArgumentException.ThrowIfNullOrWhiteSpace(evidenceScope);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(evidenceScope.Length, 32_768);
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var path = PathFor(attemptId);
        if (await ReadAsync(path, attemptId, cancellationToken).ConfigureAwait(false) is not null)
            return false;
        await WriteAsync(path, new ReflectionAttemptRecord(attemptId, evidenceScope,
            admittedAtUtc.ToUniversalTime(), null, null, null), false, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async ValueTask CompleteAsync(string attemptId, string? hypothesisDigest, string? failureCategory,
        DateTimeOffset completedAtUtc, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attemptId);
        if (!ValidOutcome(hypothesisDigest, failureCategory))
            throw new ArgumentException("Exactly one nonblank outcome is required.");
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var path = PathFor(attemptId);
        var existing = await ReadAsync(path, attemptId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Reflection attempt was not started.");
        var next = existing with { CompletedAtUtc = completedAtUtc.ToUniversalTime(),
            HypothesisDigest = hypothesisDigest, FailureCategory = failureCategory };
        if (existing.CompletedAtUtc is not null)
        {
            if (existing == next) return;
            throw new InvalidOperationException("Reflection attempt is already completed and immutable.");
        }
        await WriteAsync(path, next, true, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<ReflectionAttemptRecord?> GetAsync(string attemptId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attemptId);
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        return await ReadAsync(PathFor(attemptId), attemptId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Discover pending attempts from a verified journal snapshot, without holding
    /// the lease while a caller reconciles other ledgers. Temporary writes are not records.</summary>
    public async ValueTask<IReadOnlyList<ReflectionAttemptRecord>> ListPendingAsync(
        CancellationToken cancellationToken = default)
    {
        using var lease = await CrossProcessFileLock.AcquireAsync(_lockPath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var pending = new List<ReflectionAttemptRecord>();
        foreach (var path in Directory.EnumerateFiles(_root, "*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = await ReadAsync(path, null, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("Reflection attempt disappeared during enumeration.");
            if (record.CompletedAtUtc is null) pending.Add(record);
        }
        return pending.AsReadOnly();
    }

    private string PathFor(string id) => Path.Combine(_root,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))).ToLowerInvariant() + ".json");

    private static bool ValidOutcome(string? digest, string? failure) =>
        (digest is null && !string.IsNullOrWhiteSpace(failure)) ||
        (failure is null && !string.IsNullOrWhiteSpace(digest));

    private async ValueTask<ReflectionAttemptRecord?> ReadAsync(string path, string? expectedId,
        CancellationToken cancellationToken)
    {
        byte[] bytes;
        try { bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false); }
        catch (FileNotFoundException) { return null; }
        try
        {
            var envelope = JsonSerializer.Deserialize<Envelope>(bytes);
            var record = envelope?.Record;
            if (record is null || string.IsNullOrWhiteSpace(record.AttemptId) ||
                (expectedId is not null && record.AttemptId != expectedId) ||
                !string.Equals(path, PathFor(record.AttemptId), StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(record.EvidenceScope) || record.EvidenceScope.Length > 32_768 ||
                (record.CompletedAtUtc is null
                    ? record.HypothesisDigest is not null || record.FailureCategory is not null
                    : !ValidOutcome(record.HypothesisDigest, record.FailureCategory)) ||
                envelope!.Digest != Digest(record))
                throw new InvalidDataException("Stored reflection attempt is inconsistent.");
            return record;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Stored reflection attempt is malformed.", exception);
        }
    }

    private static async ValueTask WriteAsync(string path, ReflectionAttemptRecord record, bool overwrite,
        CancellationToken cancellationToken)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, new Envelope(record, Digest(record)),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string Digest(ReflectionAttemptRecord record) =>
        "sha256:" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(record))).ToLowerInvariant();

    private sealed record Envelope(ReflectionAttemptRecord Record, string Digest);
}
