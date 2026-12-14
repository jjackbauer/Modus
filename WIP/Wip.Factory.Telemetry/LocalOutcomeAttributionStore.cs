using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Contracts.Telemetry;

namespace Wip.Factory.Telemetry;

/// <summary>Append-only outcome attribution; the first committed observation for an id wins.</summary>
public sealed class LocalOutcomeAttributionStore : IOutcomeAttributionStore
{
    private readonly LocalEvidenceLedger<DownstreamOutcome> _ledger;

    public LocalOutcomeAttributionStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        _ledger = new(Path.Combine(directory, "downstream-outcomes.jsonl"));
    }

    public ValueTask LinkAsync(DownstreamOutcome outcome, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        if (string.IsNullOrWhiteSpace(outcome.AttributionUncertainty))
            throw new ArgumentException("An attribution link must state its uncertainty; an implicit certainty claim is not allowed.", nameof(outcome));
        if (!double.IsFinite(outcome.Value))
            throw new ArgumentException("An attribution link must contain a finite observation.", nameof(outcome));

        return _ledger.AppendAsync(outcome,
            existing => string.Equals(existing.OutcomeId.Value, outcome.OutcomeId.Value, StringComparison.Ordinal),
            cancellationToken);
    }

    public async ValueTask<IReadOnlyList<DownstreamOutcome>> LinksForAsync(
        WorkItemId workItemId, CancellationToken cancellationToken = default)
        => (await _ledger.ReadAsync(cancellationToken).ConfigureAwait(false))
            .Where(outcome => outcome.WorkItemId.Equals(workItemId)).ToArray();
}
