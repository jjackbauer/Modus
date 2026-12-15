using System.Text.Json;

namespace Wip.Factory.Adaptation.Improvement;

/// <summary>Recovery of already-published hypotheses without model credentials or dispatch.</summary>
public sealed class ReflectionAttemptRecovery
{
    private readonly DurableHypothesisLedger _hypotheses;
    private readonly DurableReflectionAttemptJournal _attempts;

    public ReflectionAttemptRecovery(DurableHypothesisLedger hypotheses, DurableReflectionAttemptJournal attempts)
    {
        _hypotheses = hypotheses ?? throw new ArgumentNullException(nameof(hypotheses));
        _attempts = attempts ?? throw new ArgumentNullException(nameof(attempts));
    }

    /// <summary>
    /// Reconcile only a publication already present in the immutable ledger. No admission,
    /// dispatch or inferred failure; without a publication a pending outcome stays unknown.
    /// The local ledgers assume trusted writers, not independent evidence provenance.
    /// </summary>
    public async ValueTask<ReflectionAttemptRecord?> ReconcileAsync(string attemptId,
        CancellationToken cancellationToken = default)
    {
        var attempt = await _attempts.GetAsync(attemptId, cancellationToken).ConfigureAwait(false);
        var hypothesis = await _hypotheses.GetAsync(attemptId, cancellationToken).ConfigureAwait(false);
        if (hypothesis is null)
        {
            if (attempt?.HypothesisDigest is not null)
                throw new InvalidDataException("Completed reflection is missing its published hypothesis.");
            return attempt;
        }

        if (attempt is null || attempt.FailureCategory is not null ||
            !MatchesRecordedEvidence(attempt, hypothesis) ||
            (attempt.HypothesisDigest is not null && attempt.HypothesisDigest != hypothesis.ContentDigest))
            throw new InvalidDataException("Published hypothesis does not match the reflection attempt.");

        if (attempt.CompletedAtUtc is not null)
            return attempt; // Preserve the recorded completion time of historical successful attempts.

        // The normal publication path uses the same deterministic timestamp. Concurrent
        // completion and recovery therefore have identical terminal records.
        await _attempts.CompleteAsync(attemptId, hypothesis.ContentDigest, null,
            hypothesis.PublishedAtUtc, cancellationToken).ConfigureAwait(false);
        return await _attempts.GetAsync(attemptId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Recover discoverable pending attempts after a restart without knowing their IDs.
    /// A pending result without publication stays unknown. Conflicts propagate to the caller;
    /// completed reconciliations are not rolled back. This does not dispatch or reserve budget.</summary>
    public async ValueTask<IReadOnlyList<ReflectionAttemptRecord>> ReconcilePendingAsync(
        CancellationToken cancellationToken = default)
    {
        var pending = await _attempts.ListPendingAsync(cancellationToken).ConfigureAwait(false);
        var results = new List<ReflectionAttemptRecord>(pending.Count);
        foreach (var attempt in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await ReconcileAsync(attempt.AttemptId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException("Reflection attempt disappeared during reconciliation.");
            results.Add(result);
        }
        return results.AsReadOnly();
    }

    /// <summary>Discover completed, evidence-bound publications for subsequent investigation.
    /// Read-only: pending publications await reconciliation. No experiment, promotion or independent
    /// acceptance is implied. Separate ledger reads are not a cross-ledger transaction.</summary>
    public async ValueTask<IReadOnlyList<HypothesisArtifact>> ListCompletedHypothesesAsync(
        CancellationToken cancellationToken = default)
    {
        var publications = await _hypotheses.ListPublishedAsync(cancellationToken).ConfigureAwait(false);
        var completed = new List<HypothesisArtifact>(publications.Count);
        foreach (var hypothesis in publications)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var attempt = await _attempts.GetAsync(hypothesis.HypothesisId, cancellationToken).ConfigureAwait(false);
            if (attempt is null || attempt.FailureCategory is not null ||
                !MatchesRecordedEvidence(attempt, hypothesis) ||
                (attempt.CompletedAtUtc is not null && attempt.HypothesisDigest != hypothesis.ContentDigest))
                throw new InvalidDataException("Published hypothesis does not match the reflection attempt.");

            if (attempt.CompletedAtUtc is not null) completed.Add(hypothesis);
        }
        return completed.AsReadOnly();
    }

    private static bool MatchesRecordedEvidence(ReflectionAttemptRecord attempt, HypothesisArtifact hypothesis)
    {
        try
        {
            using var document = JsonDocument.Parse(attempt.EvidenceScope);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("EvidenceRefs", out var refs) ||
                refs.ValueKind != JsonValueKind.Array || refs.GetArrayLength() == 0 ||
                refs.GetArrayLength() != hypothesis.EvidenceRefs.Count)
                return false;

            var unique = new HashSet<string>(StringComparer.Ordinal);
            var index = 0;
            foreach (var reference in refs.EnumerateArray())
            {
                if (reference.ValueKind != JsonValueKind.String ||
                    reference.GetString() is not { } value || string.IsNullOrWhiteSpace(value) ||
                    !unique.Add(value) || value != hypothesis.EvidenceRefs[index++])
                    return false;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

}
