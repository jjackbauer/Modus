using System.Security.Cryptography;
using System.Text.Json;
using Wip.Abstractions.Identifiers;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Contracts.Telemetry;

namespace Wip.Factory.Adaptation.Improvement;

/// <summary>A decision backed by distinct persisted session identities, not a caller-supplied sample count.</summary>
public sealed record ReflectionEvidenceDecision(ReflectionDecision Decision, IReadOnlyList<SessionId> Sessions)
{
    public IReadOnlyList<ReflectionObservation> Observations { get; init; } = [];
}

/// <summary>Descriptive counters from one observed row, not a complete session or causal diagnosis.</summary>
public sealed record ReflectionObservation(SessionId Session, DateTimeOffset RecordedAtUtc,
    int InputTokens, int OutputTokens);

/// <summary>
/// Converts a bounded, explicitly scoped cluster of observed failures into a durable admission.
/// A failure observation is not a diagnosis or a completed reflection; the caller still owns dispatch.
/// </summary>
public sealed class EvidenceBoundReflectionAdmission
{
    private readonly IAgentSessionTraceStore _traces;
    private readonly DurableAgentReflectionPolicy _policy;

    public EvidenceBoundReflectionAdmission(IAgentSessionTraceStore traces, DurableAgentReflectionPolicy policy)
    {
        _traces = traces ?? throw new ArgumentNullException(nameof(traces));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
    }

    public ValueTask<ReflectionEvidenceDecision> DecideAsync(
        WorkItemId workItemId, AgentDefinitionId definitionId, AgentProfileVersion version,
        string failureCategory, TimeSpan lookback, DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
        => DecideCoreAsync(workItemId, definitionId, version, failureCategory, lookback, nowUtc, null, cancellationToken);

    public ValueTask<ReflectionEvidenceDecision> DecideForAttemptAsync(
        WorkItemId workItemId, AgentDefinitionId definitionId, AgentProfileVersion version,
        string failureCategory, TimeSpan lookback, DateTimeOffset nowUtc, string attemptId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(attemptId);
        return DecideCoreAsync(workItemId, definitionId, version, failureCategory, lookback, nowUtc,
            attemptId, cancellationToken);
    }

    private async ValueTask<ReflectionEvidenceDecision> DecideCoreAsync(
        WorkItemId workItemId, AgentDefinitionId definitionId, AgentProfileVersion version,
        string failureCategory, TimeSpan lookback, DateTimeOffset nowUtc, string? attemptId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureCategory);
        if (lookback <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lookback));
        nowUtc = nowUtc.ToUniversalTime();
        var from = nowUtc - lookback;
        var traces = await _traces.QueryAsync(workItemId, cancellationToken).ConfigureAwait(false);

        // Repeated observations of one session are valid ledger entries but not independent samples.
        // Use the first matching observation per session so another report of the same failure
        // cannot by itself advance the observed time of an unchanged cohort.
        var cohort = traces.Where(trace =>
                trace.WorkItemId.Equals(workItemId) && trace.AgentDefinitionId.Equals(definitionId) &&
                trace.AgentProfileVersion.Equals(version) &&
                // A category alone is not evidence of a failed outcome. Preserve legacy or
                // inconsistent telemetry in the ledger, but never spend reflection budget on it.
                string.Equals(trace.Outcome, "Failed", StringComparison.Ordinal) &&
                string.Equals(trace.FailureCategory, failureCategory, StringComparison.Ordinal) &&
                trace.InputTokens >= 0 && trace.OutputTokens >= 0 &&
                trace.RecordedAtUtc >= from && trace.RecordedAtUtc <= nowUtc)
            .GroupBy(trace => trace.SessionId.Value, StringComparer.Ordinal)
            .Select(group => group.OrderBy(trace => trace.RecordedAtUtc).First())
            .Select(trace => new ReflectionObservation(trace.SessionId, trace.RecordedAtUtc.ToUniversalTime(),
                trace.InputTokens, trace.OutputTokens))
            .OrderBy(entry => entry.Session.Value, StringComparer.Ordinal)
            .ToArray();

        var sessions = Array.AsReadOnly(cohort.Select(entry => entry.Session).ToArray());
        var identity = JsonSerializer.SerializeToUtf8Bytes(new
        {
            WorkItem = workItemId.Value,
            Definition = definitionId.Value,
            Version = version.Value,
            Category = failureCategory,
            Sessions = sessions.Select(session => session.Value).ToArray()
        });
        var reason = "observed-failure-cohort:" + Convert.ToHexString(SHA256.HashData(identity)).ToLowerInvariant();
        var observed = cohort.Length == 0 ? nowUtc : cohort.Max(entry => entry.RecordedAtUtc);
        var signal = new ReflectionSignal(reason, observed, sessions.Count);
        var decision = attemptId is null
            ? await _policy.DecideAsync(signal, nowUtc, cancellationToken).ConfigureAwait(false)
            : await _policy.DecideForAttemptAsync(signal, nowUtc, attemptId, cancellationToken).ConfigureAwait(false);
        return new ReflectionEvidenceDecision(decision, sessions) { Observations = Array.AsReadOnly(cohort) };
    }
}
