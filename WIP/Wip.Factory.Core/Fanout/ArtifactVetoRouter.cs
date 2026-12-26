using Wip.Factory.Contracts.Identifiers;

namespace Wip.Factory.Core.Fanout;

/// <summary>A finding references a reviewed artifact version, never a model-selected agent.</summary>
public sealed record ArtifactVeto(WorkItemId Origin, ArtifactIdVersion Version,
    AgentDefinitionId Reviewer, ArtifactIdVersion Finding);
public sealed record ArtifactRepair(ActorJob Producer, IReadOnlyList<ArtifactVeto> Findings);

/// <summary>Producers arrive in dependency order. All descendants must reconcile their inputs
/// before the next decision. Empty findings mean that only a dependency changed.</summary>
public static class ArtifactVetoRouter
{
    public static IReadOnlyList<ArtifactRepair> Route(IReadOnlyList<ActorJob> producers,
        IReadOnlySet<AgentDefinitionId> reviewers, IReadOnlyList<ArtifactVeto> vetoes)
    {
        var known = new Dictionary<WorkItemId, ActorJob>();
        foreach (var job in producers)
        {
            if (!job.Requires.All(known.ContainsKey) || !known.TryAdd(job.Id, job) ||
                string.IsNullOrWhiteSpace(job.Input.Value))
                throw new InvalidDataException("invalid artifact ownership graph");
        }
        foreach (var veto in vetoes)
            if (!known.TryGetValue(veto.Origin, out var job) || job.Input != veto.Version ||
                !reviewers.Contains(veto.Reviewer) || string.IsNullOrWhiteSpace(veto.Finding.Value))
                throw new InvalidDataException("stale or unowned veto");

        var direct = vetoes.Distinct().ToLookup(v => v.Origin);
        var invalid = new HashSet<WorkItemId>();
        var result = new List<ArtifactRepair>();
        foreach (var producer in producers)
        {
            if (!direct.Contains(producer.Id) && !producer.Requires.Any(invalid.Contains)) continue;
            invalid.Add(producer.Id);
            result.Add(new(producer, direct[producer.Id].ToArray()));
        }
        return result;
    }
}
