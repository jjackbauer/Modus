using Wip.Factory.Contracts.Identifiers;

namespace Wip.Factory.Core.Fanout;

public sealed record ActorJob(WorkItemId Id, AgentDefinitionId Capability, IReadOnlyList<WorkItemId> Requires,
    ArtifactIdVersion Input, int Weight, int Budget, IReadOnlyList<ArtifactIdVersion> Writes);
public readonly record struct ArtifactIdVersion(string Value);
public sealed record ActorReceipt(WorkItemId Id, ArtifactIdVersion Input, AgentDefinitionId Capability,
    IReadOnlyList<WorkItemId> Requires, ArtifactIdVersion Output,
    IReadOnlyList<ArtifactIdVersion> Dependencies, IReadOnlyList<ArtifactIdVersion> Writes);

/// <summary>Only independently verified receipts supplied by the caller may be reused.
/// A changed node invalidates all its dependents. A plan is immutable while running.</summary>
public sealed class ActorScheduler
{
    public async Task<IReadOnlyDictionary<WorkItemId, ActorReceipt>> RunAsync(IReadOnlyList<ActorJob> plan,
        IReadOnlySet<AgentDefinitionId> admitted, int parallelism, int budget,
        Func<ActorJob, CancellationToken, Task<ArtifactIdVersion>> execute,
        IReadOnlyDictionary<WorkItemId, ActorReceipt>? verified = null,
        Action<ActorReceipt>? checkpoint = null, CancellationToken token = default, bool drainOnFailure = false)
    {
        token.ThrowIfCancellationRequested();
        var jobs = plan.ToDictionary(n => n.Id);
        var edges = plan.SelectMany(n => n.Requires.Select(p => new WorkDependencyEdge(n.Id, p))).ToArray();
        if (parallelism < 1 || budget < 0 || plan.Any(n => !admitted.Contains(n.Capability) ||
            string.IsNullOrWhiteSpace(n.Input.Value) || n.Weight < 1 || n.Budget < 1 || n.Requires.Distinct().Count() != n.Requires.Count) ||
            edges.Any(e => !jobs.ContainsKey(e.Prerequisite)) || !DependencyReadiness.ValidateAcyclic(edges).IsAcyclic)
            throw new InvalidDataException("invalid actor graph");

        var costs = new Dictionary<WorkItemId, long>();
        var children = edges.ToLookup(e => e.Prerequisite, e => e.Dependent);
        long Path(WorkItemId id) => costs.TryGetValue(id, out var weight) ? weight :
            costs[id] = jobs[id].Weight + children[id].Select(Path).DefaultIfEmpty().Max();
        var ordered = plan.OrderByDescending(n => Path(n.Id)).ThenBy(n => n.Id.Value, StringComparer.Ordinal).ToArray();
        var done = new Dictionary<WorkItemId, ActorReceipt>();
        foreach (var job in ordered)
            if (verified != null && verified.TryGetValue(job.Id, out var receipt) &&
                receipt.Id == job.Id && receipt.Input == job.Input && receipt.Capability == job.Capability &&
                job.Requires.SequenceEqual(receipt.Requires) && job.Requires.All(done.ContainsKey) &&
                receipt.Writes.SequenceEqual(job.Writes) && !string.IsNullOrWhiteSpace(receipt.Output.Value) &&
                receipt.Dependencies.SequenceEqual(job.Requires.Select(r => done[r].Output)))
                done.Add(job.Id, receipt);

        if (ordered.Where(n => !done.ContainsKey(n.Id)).Sum(n => (long)n.Budget) > budget)
            throw new InvalidDataException("actor budget exceeded");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var running = new Dictionary<WorkItemId, Task<ArtifactIdVersion>>();
        try
        {
            while (done.Count < jobs.Count)
            {
                token.ThrowIfCancellationRequested();
                foreach (var job in ordered)
                {
                    if (running.Count >= parallelism) break;
                    if (done.ContainsKey(job.Id) || running.ContainsKey(job.Id) || !job.Requires.All(done.ContainsKey) ||
                        running.Keys.Any(id => jobs[id].Writes.Intersect(job.Writes).Any())) continue;
                    running.Add(job.Id, execute(job, stop.Token));
                }
                if (running.Count == 0) throw new InvalidDataException("blocked actor graph");
                var finished = await Task.WhenAny(running.Values);
                var id = running.First(x => x.Value == finished).Key;
                var owner = jobs[id];
                var result = new ActorReceipt(id, owner.Input, owner.Capability, owner.Requires, await finished,
                    owner.Requires.Select(r => done[r].Output).ToArray(), owner.Writes);
                if (string.IsNullOrWhiteSpace(result.Output.Value)) throw new InvalidDataException("missing actor output");
                token.ThrowIfCancellationRequested();
                checkpoint?.Invoke(result);
                done.Add(id, result);
                running.Remove(id);
            }
            return done;
        }
        catch
        {
            // Already issued paid reviews must be allowed to settle their usage.
            // The linked caller token still cancels the whole group on timeout.
            if (!drainOnFailure) stop.Cancel();
            try { await Task.WhenAll(running.Values); } catch { /* preserve original failure */ }
            throw;
        }
    }
}
