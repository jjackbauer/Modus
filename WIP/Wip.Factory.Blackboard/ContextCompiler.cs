using Wip.Abstractions.Identifiers;
using Wip.Factory.Contracts.Blackboard;

namespace Wip.Factory.Blackboard;

public sealed record ContextNode(BlackboardReference Reference, IReadOnlyList<ArtifactId> Requires,
    bool Required, int Priority = 0);

public interface IContextCompiler
{
    ValueTask<ContextBundle> CompileAsync(IFactoryBlackboard board, ContextQuery query,
        AgentExecutionIdentity principal, IReadOnlyList<ContextNode> graph, CancellationToken token = default);
}

/// <summary>Resolve permissions first. A root and all its dependencies fit together or are omitted together.</summary>
public sealed class ContextCompiler : IContextCompiler
{
    public async ValueTask<ContextBundle> CompileAsync(IFactoryBlackboard board, ContextQuery query,
        AgentExecutionIdentity principal, IReadOnlyList<ContextNode> graph, CancellationToken token = default)
    {
        if (query.AgentDefinitionId != principal.AgentDefinitionId ||
            query.AgentProfileVersion != principal.AgentProfileVersion || query.TokenBudget <= 0)
            throw new InvalidDataException("invalid context principal or budget");
        var scoped = await board.ResolveAsync(query with { TokenBudget = int.MaxValue }, principal, token);
        var allowed = scoped.References.ToDictionary(x => x.ArtifactId);
        var nodes = graph.ToDictionary(x => x.Reference.ArtifactId);
        var included = new HashSet<ArtifactId>();
        var ordered = new List<BlackboardReference>();
        int used = 0;
        foreach (var root in graph.Where(x => x.Required || x.Priority > 0)
            .OrderByDescending(x => x.Required).ThenByDescending(x => x.Priority)
            .ThenBy(x => x.Reference.ArtifactId.Value, StringComparer.Ordinal))
        {
            var visiting = new HashSet<ArtifactId>();
            var pending = new Dictionary<ArtifactId, BlackboardReference>();
            bool Collect(ArtifactId id)
            {
                token.ThrowIfCancellationRequested();
                if (included.Contains(id) || pending.ContainsKey(id)) return true;
                if (!nodes.TryGetValue(id, out var node) || !allowed.TryGetValue(id, out var fact) ||
                    fact != node.Reference || fact.EstimatedTokens < 0 || fact.Sensitivity == BlackboardSensitivity.Holdout)
                    return false;
                if (!visiting.Add(id)) throw new InvalidDataException("context cycle");
                if (!node.Requires.All(Collect)) return false;
                visiting.Remove(id);
                pending.Add(id, fact);
                return true;
            }

            if (!Collect(root.Reference.ArtifactId) ||
                pending.Values.Sum(x => (long)x.EstimatedTokens) > query.TokenBudget - used)
            {
                if (root.Required) throw new InvalidDataException("mandatory context unavailable");
                continue;
            }
            foreach (var fact in pending.Values)
            {
                included.Add(fact.ArtifactId);
                ordered.Add(fact);
                used += fact.EstimatedTokens;
            }
        }
        var omitted = graph.Where(n => n.Priority > 0 && !included.Contains(n.Reference.ArtifactId)
            && allowed.ContainsKey(n.Reference.ArtifactId)).Select(n => n.Reference.ArtifactId.Value).ToArray();
        return new ContextBundle(ordered, scoped.Withheld, omitted, omitted.Length > 0, used);
    }
}
