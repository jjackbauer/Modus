using Wip.Factory.Contracts.Identifiers;

namespace Wip.Factory.Adaptation.Improvement;

/// <summary>Non-interchangeable resources, measured over the same declared observation window.</summary>
public sealed record LifecycleResources(decimal HumanMinutes, decimal ComputeCostUsd)
{
    public bool IsValid => HumanMinutes >= 0 && ComputeCostUsd >= 0;
    public static LifecycleResources operator +(LifecycleResources left, LifecycleResources right)
        => new(left.HumanMinutes + right.HumanMinutes, left.ComputeCostUsd + right.ComputeCostUsd);
}

/// <summary>All phases must be observed; a missing successor observation is not zero cost.</summary>
public sealed record LifecycleObservation(
    LifecycleResources Delivery,
    LifecycleResources Assurance,
    LifecycleResources? Successor,
    HardGateResults Gates,
    string EvidenceRef)
{
    public LifecycleResources? Total => Successor is null ? null : Delivery + Assurance + Successor;
}

public sealed record LifecyclePair(string CaseId, LifecycleObservation Incumbent, LifecycleObservation Candidate);

/// <summary>Input owned by the trusted evaluator, not an agent's self-reported verdict.</summary>
public sealed record LifecycleExperiment(
    string ExperimentId,
    AgentDefinitionId DefinitionId,
    AgentProfileVersion Incumbent,
    AgentProfileVersion Candidate,
    string IncumbentDigest,
    string CandidateDigest,
    string ProtocolRef,
    IReadOnlyList<string> ExpectedCaseIds,
    IReadOnlyList<LifecyclePair> Pairs);

/// <summary>Trusted host's immutable, pre-observation corpus and exact profile binding.
/// Registration is not proof of independent authority or of when observations actually occurred.
/// </summary>
public sealed record LifecycleProtocol(
    string ExperimentId,
    AgentDefinitionId DefinitionId,
    AgentProfileVersion Incumbent,
    AgentProfileVersion Candidate,
    string IncumbentDigest,
    string CandidateDigest,
    string ProtocolRef,
    IReadOnlyList<string> ExpectedCaseIds);

public sealed record LifecycleDecision(
    string Outcome, int SampleSize, LifecycleResources? IncumbentTotal, LifecycleResources? CandidateTotal, string Reason);

/// <summary>
/// Conservative finite-corpus rule: every expected case must be observed; all gates pass;
/// no increase in either resource per case, and a strict reduction in at least one.
/// Not an estimate of population effects or an assertion of independent evidence provenance.
/// </summary>
public sealed class LifecycleEvaluator
{
    public const string Eligible = "Eligible:bounded-corpus";
    public const string Incomplete = "Rejected:incomplete-lifecycle-evidence";
    public const string ResourceRegression = "Rejected:resource-regression";
    public const string NoGain = "Rejected:no-lifecycle-gain";

    public LifecycleDecision Evaluate(LifecycleExperiment experiment)
    {
        ArgumentNullException.ThrowIfNull(experiment);
        var pairs = experiment.Pairs.ToArray();
        var expected = experiment.ExpectedCaseIds.ToArray();
        LifecycleDecision Refuse(string reason) => new(reason, pairs.Length, null, null, reason);

        if (string.IsNullOrWhiteSpace(experiment.ExperimentId) ||
            string.IsNullOrWhiteSpace(experiment.ProtocolRef) ||
            experiment.Incumbent == experiment.Candidate ||
            string.IsNullOrWhiteSpace(experiment.IncumbentDigest) ||
            string.IsNullOrWhiteSpace(experiment.CandidateDigest) ||
            expected.Length < 3 || expected.Any(string.IsNullOrWhiteSpace) ||
            expected.Distinct(StringComparer.Ordinal).Count() != expected.Length ||
            pairs.Length != expected.Length ||
            !new HashSet<string>(expected, StringComparer.Ordinal).SetEquals(pairs.Select(pair => pair.CaseId)))
            return Refuse(Incomplete);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var baseline = new LifecycleResources(0, 0);
        var candidate = new LifecycleResources(0, 0);
        try
        {
            foreach (var pair in pairs)
            {
                if (!Valid(pair.Incumbent) || !Valid(pair.Candidate) ||
                    !seen.Add(pair.Incumbent.EvidenceRef) || !seen.Add(pair.Candidate.EvidenceRef))
                    return Refuse(Incomplete);
                if (!pair.Incumbent.Gates.AllPass || !pair.Candidate.Gates.AllPass)
                    return Refuse(AgentEvolutionEvaluator.HardGateRegression);
                var before = pair.Incumbent.Total!;
                var after = pair.Candidate.Total!;
                if (after.HumanMinutes > before.HumanMinutes || after.ComputeCostUsd > before.ComputeCostUsd)
                    return Refuse(ResourceRegression);
                baseline += before;
                candidate += after;
            }
        }
        catch (OverflowException)
        {
            return Refuse(AgentEvolutionEvaluator.InvalidMeasurement);
        }
        return baseline == candidate
            ? new LifecycleDecision(NoGain, pairs.Length, baseline, candidate, NoGain)
            : new LifecycleDecision(Eligible, pairs.Length, baseline, candidate, "strict observed resource reduction without per-case regression");
    }

    private static bool Valid(LifecycleObservation observation)
        => observation.Delivery.IsValid && observation.Assurance.IsValid &&
           observation.Successor is { IsValid: true } && !string.IsNullOrWhiteSpace(observation.EvidenceRef);
}
