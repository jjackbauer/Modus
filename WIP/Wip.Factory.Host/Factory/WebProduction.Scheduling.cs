using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Core.Fanout;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal sealed partial class WebProduction
{
    private sealed record ReviewJob(string Key, string Role, string Task, JsonObject Context, int Limit);

    private async Task<IReadOnlyDictionary<string, JsonObject>> ReviewsAsync(List<ReviewJob> batch,
        Action<string, JsonObject>? onVote = null, bool designPanel = false)
    {
        var results = new ConcurrentDictionary<string, JsonObject>();
        var policy = actors.Policy;
        if (policy.Schedule == ScheduleMode.Fixed)
        {
            foreach (var job in batch)
            {
                results[job.Key] = await Ask(job.Role, job.Task, job.Context, job.Limit, designVote: designPanel);
                onVote?.Invoke(job.Key, results[job.Key]);
            }
            return results;
        }

        var inputs = batch.ToDictionary(j => new WorkItemId(j.Key));
        var plan = inputs.Select(p => new ActorJob(p.Key, Profile(p.Value.Role).DefinitionId, [],
            new(Digest(Obj(new { Contract, revision, p.Value.Role, p.Value.Task, view = p.Value.Context, p.Value.Limit,
                policy.Routing, policy.Context, policy.ContextBudget, policy.Memory, policy.EvidencePin }))),
            policy.Schedule == ScheduleMode.Adaptive ? Encode(p.Value.Context).Length : 1, 1, [])).ToArray();
        var admitted = Reviewers.Append("delivery-review").Select(r => Profile(r).DefinitionId).ToHashSet();
        int workers = policy.Schedule == ScheduleMode.Graph ? 1 : policy.Workers;
        Event("schedule", new { workers, jobs = plan.Length, mode = policy.Schedule.ToString() });
        var verified = new Dictionary<WorkItemId, ActorReceipt>();
        if (policy.ReviewPin != null)
        {
            // Only an independently pinned bundle can restore reviews. All votes are validated again by the caller.
            var bundle = Read(File.ReadAllText(Path.Combine(policy.Store!, "reviews.json")));
            Require(Digest(bundle) == policy.ReviewPin && (int)bundle["version"]! == 1, "review pin mismatch");
            foreach (var entry in bundle.A("reviews"))
            {
                var receipt = entry!["receipt"].Deserialize<ActorReceipt>()!;
                var job = plan.SingleOrDefault(j => j.Id == receipt.Id && j.Input == receipt.Input &&
                    j.Capability == receipt.Capability);
                if (job == null) continue;
                var vote = entry.O("vote");
                Require(receipt.Output.Value == Digest(vote) && receipt.Requires.Count == 0 &&
                    receipt.Dependencies.Count == 0 && receipt.Writes.Count == 0 && verified.TryAdd(job.Id, receipt),
                    "invalid review receipt");
                results[job.Id.Value] = vote.DeepClone().AsObject();
                Event("restored-review", receipt);
            }
        }
        await new ActorScheduler().RunAsync(plan, admitted, workers, actors.Meter.MaxCalls - actors.Meter.Count, async (job, ct) =>
        {
            var input = inputs[job.Id];
            var vote = await Ask(input.Role, input.Task, input.Context, input.Limit, ct, designVote: designPanel);
            results[input.Key] = vote;
            onVote?.Invoke(input.Key, vote);
            return new ArtifactIdVersion(Digest(vote));
        }, verified, checkpoint: receipt =>
        {
            Event("checkpoint", receipt);
            actors.Checkpoint(receipt);
        }, token: token, drainOnFailure: true);
        return results;
    }
}
