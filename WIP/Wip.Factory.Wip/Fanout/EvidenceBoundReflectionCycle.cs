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

    public EvidenceBoundReflectionCycle(EvidenceBoundReflectionAdmission admission,
        FactoryAgentDispatcher dispatcher, DurableHypothesisLedger hypotheses)
    {
        _admission = admission ?? throw new ArgumentNullException(nameof(admission));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _hypotheses = hypotheses ?? throw new ArgumentNullException(nameof(hypotheses));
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

        var admission = await _admission.DecideAsync(dispatch.WorkItemId, dispatch.AgentDefinitionId,
            dispatch.AgentProfileVersion, failureCategory, lookback, nowUtc, cancellationToken)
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
        var execution = await _dispatcher.ExecuteWithOutputAsync(dispatch with { Task = task, Tools = [] },
            cancellationToken).ConfigureAwait(false);
        if (!execution.Result.Completed)
            return new ReflectionCycleResult(admission, execution.Result, null, execution.Result.FailureCategory);

        if (!TryReadStatement(execution.FinalContent, refs, out var statement))
            return new ReflectionCycleResult(admission, execution.Result, null, "invalid-reflection-output");

        // The host, never the model, supplies identity, canonical evidence references and time.
        var hypothesis = await _hypotheses.PublishAsync(id, statement, refs, DateTimeOffset.UtcNow,
            cancellationToken).ConfigureAwait(false);
        return new ReflectionCycleResult(admission, execution.Result, hypothesis, null);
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
