using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using Wip.Abstractions.Identifiers;
using Wip.Factory.Blackboard;
using Wip.Factory.Contracts.Blackboard;
using Wip.Factory.Wip.Fanout;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal sealed class ArtifactContext(string prefix, AdaptivePolicy policy, CausalMemory memory)
{
    private readonly ConcurrentDictionary<string, string> frames = new();
    private readonly IContextCompiler compiler = new ContextCompiler();

    internal async Task<(string Body, string[] Lessons, int Reused)> CompileAsync(FactoryWorkDispatch work, JsonObject context,
        int budget, CancellationToken token)
    {
        var role = work.Stage.Value;
        var identity = new AgentExecutionIdentity(work.AgentDefinitionId, work.AgentProfileVersion, work.SessionId, role);
        var board = new FactoryBlackboard();
        var values = new Dictionary<ArtifactId, string>();
        var nodes = new List<ContextNode>();
        int reused = 0;
        string Frame(string key, Func<string> create)
        {
            if (policy.Context < ContextMode.Incremental) return create();
            if (frames.TryGetValue(role + "/" + key, out var cached))
            {
                reused++;
                return cached;
            }
            return frames.GetOrAdd(role + "/" + key, _ => create());
        }
        async Task Add(string name, string text, BlackboardView view, ArtifactId[] deps, bool required = true, int priority = 0)
        {
            var id = new ArtifactId(name);
            var hash = Hash(text);
            values.Add(id, text);
            var reference = await board.PublishAsync(new BlackboardReference(id, hash, view, "sealed-dispatch", hash,
                name == "contract" ? BlackboardSensitivity.Shared : BlackboardSensitivity.RolePrivate,
                role, Encoding.UTF8.GetByteCount(text) + (policy.Context == ContextMode.Baseline ? 0 : 2)), identity, token);
            nodes.Add(new(reference, deps, required, priority));
        }

        await Add("contract", prefix, BlackboardView.WorkAndDependencies, []);
        var parents = new List<ArtifactId> { new("contract") };
        var data = context;
        if (policy.Context >= ContextMode.Dependencies)
        {
            data = context.DeepClone().AsObject();
            // Mandatory fields move into stable layers. Never elide a writable file or review evidence.
            foreach (var field in new[] { "architecture", "approvedDesign", "design", "bindingSupersedingRules",
                "item", "gateDependencies", "changedLines", "verificationExhibits" })
            {
                if (!data.Remove(field, out var value)) continue;
                var frame = Frame(field + "/" + Digest(value), () => Encode(new JsonObject { [field] = value }));
                await Add(field, frame, BlackboardView.ProductAndArchitectureKnowledge, [new("contract")]);
                parents.Add(new(field));
            }
        }
        string Render() => FactorySourceFrames.Render(role, data, policy.Context == ContextMode.Cached);
        var rendered = policy.Context >= ContextMode.Incremental ? Frame("body/" + Digest(data), Render) : Render();
        await Add("context", rendered, BlackboardView.ProductAndArchitectureKnowledge, parents.ToArray(), true, 100);
        foreach (var (key, lesson) in memory.Resolve(role).OrderBy(x => x.Key))
            await Add("lesson-" + key, "Advisory only: " + lesson, BlackboardView.SessionsAndExperience,
                [new("context")], false, context.ContainsKey("diagnosis") && key == "edit" ? 10 : 1);
        var query = new ContextQuery(work.WorkItemId, work.AgentDefinitionId, work.AgentProfileVersion, [], budget);
        var bundle = policy.Context == ContextMode.Baseline
            ? await board.ResolveAsync(query, identity, token)
            : await compiler.CompileAsync(board, query, identity, nodes, token);
        Require(nodes.Where(n => n.Required).All(n => bundle.References.Contains(n.Reference)), "context bound exceeded");
        return (string.Join("\n\n", bundle.References.Select(x => values[x.ArtifactId])),
            bundle.References.Where(x => x.View == BlackboardView.SessionsAndExperience)
                .Select(x => x.ArtifactId.Value["lesson-".Length..]).ToArray(), reused);
    }
}
