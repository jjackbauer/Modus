using System.Text.Json;
using Wip.Factory.Adaptation.Improvement;

namespace Wip.Factory.Wip.Fanout;

/// <summary>One bounded reflection attempt, not a delivery or acceptance decision.</summary>
public sealed record ReflectionCycleResult(
    ReflectionEvidenceDecision Admission, FactoryAgentResult? Execution,
    HypothesisArtifact? Hypothesis, string? FailureCategory);

/// <summary>
/// Explicit trusted-host entry point for one reflection over the dispatch's own work item and
/// pinned profile. Reuses the existing execution port and durable ledgers; does not schedule
/// sessions or authorize promotion. A hypothesis is a conjecture, not a verified finding.
/// </summary>
public sealed class EvidenceBoundReflectionCycle
{
    private readonly EvidenceBoundReflectionAdmission _admission;
    private readonly FactoryAgentDispatcher _dispatcher;
    private readonly DurableHypothesisLedger _hypotheses;
    private readonly DurableReflectionAttemptJournal _attempts;

    public EvidenceBoundReflectionCycle(EvidenceBoundReflectionAdmission admission,
        FactoryAgentDispatcher dispatcher, DurableHypothesisLedger hypotheses, DurableReflectionAttemptJournal attempts)
    {
        _admission = admission ?? throw new ArgumentNullException(nameof(admission));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _hypotheses = hypotheses ?? throw new ArgumentNullException(nameof(hypotheses));
        _attempts = attempts ?? throw new ArgumentNullException(nameof(attempts));
    }

    public async ValueTask<ReflectionCycleResult> RunAsync(
        FactoryWorkDispatch dispatch, string failureCategory, TimeSpan lookback,
        DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        // Reflection is an analytical invocation, not an implementation or tool-execution stage.
        if (dispatch.Tools is { Count: > 0 })
            throw new ArgumentException("Reflection must not supply tools.", nameof(dispatch));

        var id = "reflection:" + dispatch.SessionId.Value;
        if (await _hypotheses.GetAsync(id, cancellationToken).ConfigureAwait(false) is not null)
            throw new InvalidOperationException("A hypothesis already exists for this reflection session.");

        // Historical journal entries may predate keyed reservations. Refuse before touching the budget.
        if (await _attempts.GetAsync(id, cancellationToken).ConfigureAwait(false) is not null)
        {
            const string reason = "reflection-attempt-already-recorded";
            return new ReflectionCycleResult(new ReflectionEvidenceDecision(ReflectionDecision.Skip(reason), []),
                null, null, reason);
        }

        // The budget's durable identity claim also covers concurrent calls and interruptions before
        // journal creation. A reservation is never a grant to replay the same attempt.
        var admission = await _admission.DecideForAttemptAsync(dispatch.WorkItemId, dispatch.AgentDefinitionId,
            dispatch.AgentProfileVersion, failureCategory, lookback, nowUtc, id, cancellationToken)
            .ConfigureAwait(false);
        if (!admission.Decision.ShouldReflect)
            return new ReflectionCycleResult(admission, null, null, admission.Decision.Reason);

        // A reflection must have its own session rather than reuse a source observation.
        if (admission.Sessions.Any(session => session.Equals(dispatch.SessionId)))
            return new ReflectionCycleResult(admission, null, null, "reflection-session-is-source");

        var refs = admission.Sessions.Select(session => "trace:" + session.Value).ToArray();
        // The exact rows selected at admission supply the observations. Do not query again
        // or expose free-text summaries, tool names or outcomes to the reflection invocation.
        var scope = JsonSerializer.Serialize(new
        {
            WorkItem = dispatch.WorkItemId.Value,
            Definition = dispatch.AgentDefinitionId.Value,
            Version = dispatch.AgentProfileVersion.Value,
            FailureCategory = failureCategory,
            EvidenceRefs = refs,
            Observations = admission.Observations.Select(row => new
            {
                EvidenceRef = "trace:" + row.Session.Value,
                row.RecordedAtUtc,
                row.InputTokens,
                row.OutputTokens
            })
        });
        if (scope.Length > 32_768)
            return new ReflectionCycleResult(admission, null, null, "reflection-evidence-too-large");
        var task = dispatch.Task + "\n\nReflect on this observed failure cohort (first matching observations, not complete session totals or established causes): " + scope +
            "\nReturn only a JSON object with a nonblank statement and evidenceRefs containing exactly all supplied references. " +
            "State a testable conjecture, not a verified finding or acceptance decision. Do not include secrets or invent evidence.";
        // Commit the exact bounded evidence before crossing the execution boundary. An interrupted
        // attempt remains unknown, never permission to execute the same session again.
        if (!await _attempts.TryBeginAsync(id, scope, nowUtc, cancellationToken).ConfigureAwait(false))
            return new ReflectionCycleResult(admission, null, null, "reflection-attempt-already-recorded");

        var execution = await _dispatcher.ExecuteWithOutputAsync(dispatch with { Task = task, Tools = [] },
            cancellationToken).ConfigureAwait(false);
        if (!execution.Result.Completed)
        {
            var failure = execution.Result.FailureCategory ?? "reflection-dispatch-failed";
            await _attempts.CompleteAsync(id, null, failure, DateTimeOffset.UtcNow, cancellationToken)
                .ConfigureAwait(false);
            return new ReflectionCycleResult(admission, execution.Result, null, failure);
        }

        if (!TryReadStatement(execution.FinalContent, refs, out var statement))
        {
            await _attempts.CompleteAsync(id, null, "invalid-reflection-output", DateTimeOffset.UtcNow, cancellationToken)
                .ConfigureAwait(false);
            return new ReflectionCycleResult(admission, execution.Result, null, "invalid-reflection-output");
        }

        // The host, never the model, supplies identity, canonical evidence references and time.
        var hypothesis = await _hypotheses.PublishAsync(id, statement, refs, DateTimeOffset.UtcNow,
            cancellationToken).ConfigureAwait(false);
        await _attempts.CompleteAsync(id, hypothesis.ContentDigest, null, hypothesis.PublishedAtUtc, cancellationToken)
            .ConfigureAwait(false);
        return new ReflectionCycleResult(admission, execution.Result, hypothesis, null);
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

    private static bool TryReadStatement(string? content, IReadOnlyList<string> expected, out string statement)
    {
        statement = string.Empty;
        if (string.IsNullOrWhiteSpace(content) || content.Length > 32_768) return false;
        try
        {
            using var document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 4 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 2 ||
                !root.TryGetProperty("statement", out var text) || text.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("evidenceRefs", out var references) || references.ValueKind != JsonValueKind.Array)
                return false;
            var candidate = text.GetString();
            if (string.IsNullOrWhiteSpace(candidate) || candidate.Length > 4096 ||
                references.GetArrayLength() != expected.Count) return false;
            var remaining = expected.ToHashSet(StringComparer.Ordinal);
            foreach (var reference in references.EnumerateArray())
                if (reference.ValueKind != JsonValueKind.String || !remaining.Remove(reference.GetString()!))
                    return false;
            if (remaining.Count != 0) return false;
            statement = candidate;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
