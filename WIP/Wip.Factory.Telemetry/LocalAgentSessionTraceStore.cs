using Wip.Abstractions.Identifiers;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Contracts.Telemetry;
using Wip.Runtime.Runtime;

namespace Wip.Factory.Telemetry;

/// <summary>Local cross-session evidence with free-text fields redacted before persistence.</summary>
public sealed class LocalAgentSessionTraceStore : IAgentSessionTraceStore, IAgentExperienceIndex
{
    private readonly LocalEvidenceLedger<AgentSessionTrace> _ledger;
    private readonly SecretRedactor _redactor;

    public LocalAgentSessionTraceStore(string directory, SecretRedactor? redactor = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        _ledger = new(Path.Combine(directory, "session-traces.jsonl"));
        _redactor = redactor ?? SecretRedactor.Default;
    }

    public ValueTask AppendAsync(AgentSessionTrace trace, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trace);
        var sanitized = trace with
        {
            Summary = Sanitize(trace.Summary),
            Outcome = Sanitize(trace.Outcome),
            FailureCategory = trace.FailureCategory is null ? null : Sanitize(trace.FailureCategory),
            ToolNames = trace.ToolNames.Select(Sanitize).ToArray()
        };
        // Multiple observations of one session are valid; SessionId is not a record identity.
        return _ledger.AppendAsync(sanitized, null, cancellationToken);
    }

    public async ValueTask<IReadOnlyList<AgentSessionTrace>> QueryAsync(
        WorkItemId workItemId, CancellationToken cancellationToken = default)
        => (await _ledger.ReadAsync(cancellationToken).ConfigureAwait(false))
            .Where(trace => trace.WorkItemId.Equals(workItemId)).ToArray();

    public async ValueTask<IReadOnlyList<FailureCluster>> FailureClustersAsync(CancellationToken cancellationToken = default)
        => (await _ledger.ReadAsync(cancellationToken).ConfigureAwait(false))
            .Where(static trace => trace.FailureCategory is not null)
            .GroupBy(static trace => trace.FailureCategory!, StringComparer.Ordinal)
            .Select(group => new FailureCluster(group.Key, group.Count(),
                group.Select(static trace => trace.SessionId).Distinct().ToArray()))
            .OrderByDescending(static cluster => cluster.Occurrences).ToArray();

    public async ValueTask<IReadOnlyList<AgentSessionTrace>> RecentAsync(
        int count, CancellationToken cancellationToken = default)
        => (await _ledger.ReadAsync(cancellationToken).ConfigureAwait(false))
            .OrderByDescending(static trace => trace.RecordedAtUtc)
            .Take(Math.Max(count, 0)).ToArray();

    private string Sanitize(string value) => _redactor.Redact(value).Value;
}
