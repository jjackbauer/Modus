using System.Text;
using System.Text.Json;
using Wip.Factory.Blackboard;
using Wip.Factory.Contracts.Blackboard;
using Wip.Factory.Wip.Fanout;
using Wip.Factory.Wip.Governance;

namespace Wip.Factory.Host.Factory;

internal sealed class FactoryRetrospective(FactoryControlRoot control)
{
    private readonly FactoryLessonCorpus _corpus = new(
        Environment.GetEnvironmentVariable("WIP_FACTORY_CORPUS") is { Length: > 0 } path && Path.IsPathFullyQualified(path)
            ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "wip-factory", "shared-corpus"));

    // Never write candidate data, evidence paths, private messages or secrets to the shared view.
    internal void Record(string lesson, bool passed, string evidence)
    {
        try
        {
            _corpus.Publish(new(FactoryLessonCorpus.Scope, lesson, passed ? "passed" : "failed",
                FactoryLessonCorpus.Digest(evidence)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine("Factory retrospective unavailable: " + error.GetType().Name);
        }
    }

    internal void Review(AcceptanceContract contract, string revision, IReadOnlyList<ReviewCheckExecution> checks, bool accepted)
    {
        if (contract.Desktop is null) return;
        var proof = "review|" + revision + "|" + ReviewEvidenceStore.AggregateDigest(checks);
        if (accepted) { Record("delivery", true, proof); return; }
        var detail = checks.FirstOrDefault(e => e.Kind == ReviewCheckKind.RequirementCoverage)?.Detail ?? "";
        string signal = detail.Contains(":cause=desktop-close-timeout;", StringComparison.Ordinal) ? "shutdown"
            : detail.Contains(":cause=desktop-observation-mismatch;", StringComparison.Ordinal) ? "dispatch"
            : checks.Any(e => e.Kind == ReviewCheckKind.Validation && !e.Passed) ? "build" : "delivery";
        if (signal == "dispatch" && DesktopRepair.Identify(contract, revision, checks) is { } repair)
        {
            var steps = contract.Desktop.First(s => s.Id == repair.Scenario).Steps;
            if (steps.Take(repair.Step + 1).Any(step => step == "see:Required")) signal = "validation";
        }
        Record(signal, false, proof);
    }

    internal async ValueTask<FactoryWorkDispatch> PrepareAsync(FactoryWorkDispatch job, string source,
        CancellationToken cancellationToken)
    {
        try
        {
            var reader = new AgentExecutionIdentity(job.AgentDefinitionId, job.AgentProfileVersion, job.SessionId, "implementation");
            var selected = await _corpus.ResolveAsync(new ContextQuery(job.WorkItemId, job.AgentDefinitionId,
                job.AgentProfileVersion, [BlackboardView.AgentCapabilities], 720), reader, cancellationToken);
            if (selected.Count == 0) return job;
            var guidance = new StringBuilder("\nSHARED FACTORY EXPERIENCE (advisory, verify on this revision).");
            var folder = Path.Combine(control.Root, "telemetry", "lesson-use");
            Directory.CreateDirectory(folder);
            foreach (var entry in selected)
            {
                string locations = FactoryLessonCorpus.Inspect(entry, source);
                guidance.Append($"\n{entry.Id} ({entry.Failures} negative, {entry.Successes} positive observations). ")
                    .Append(entry.Content.Skill).Append(' ').Append(entry.Content.Rule);
                if (entry.Failures >= 2) guidance.Append(" Recurrence: ").Append(entry.Content.Escalation);
                if (locations.Length > 0) guidance.Append(" Inspect src/main.rs lines: ").Append(locations);
                string session = FactoryLessonCorpus.Digest(job.SessionId.Value);
                var receipt = new { session, entry.Id, entry.Version, entry.Content.Script,
                    entry.Failures, entry.Successes, hits = locations.Length > 0 };
                await File.WriteAllTextAsync(Path.Combine(folder, session + "-" + entry.Id + ".json"),
                    JsonSerializer.Serialize(receipt), cancellationToken);
            }
            return job with { Task = job.Task + guidance.ToString() };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Console.Error.WriteLine("Factory experience unavailable: " + error.GetType().Name);
            return job;
        }
    }
}
