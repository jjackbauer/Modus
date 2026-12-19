using System.Text;
using System.Text.Json;
using Wip.Factory.Agents.Core.Tools;
using Wip.Factory.Wip.Isolation;
using Wip.Factory.Blackboard;
using Wip.Factory.Contracts.Blackboard;
using Wip.Factory.Wip.Fanout;
using Wip.Factory.Wip.Governance;

namespace Wip.Factory.Host.Factory;

internal sealed class FactoryRetrospective(FactoryControlRoot control, FactoryLessonCorpus corpus, bool retrieve)
{
    // Disable only historical retrieval. Recording outcomes and all acceptance checks stay active.
    public FactoryRetrospective(FactoryControlRoot control) : this(control,
        new FactoryLessonCorpus(
            Environment.GetEnvironmentVariable("WIP_FACTORY_CORPUS") is { Length: > 0 } path && Path.IsPathFullyQualified(path)
                ? path : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "wip-factory", "shared-corpus")),
        Environment.GetEnvironmentVariable("WIP_FACTORY_RETRIEVAL") switch
        {
            null or "" or "enabled" => true,
            "disabled" => false,
            _ => throw new InvalidDataException("Invalid retrieval arm")
        }) { }

    private readonly FactoryLessonCorpus _corpus = corpus;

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
        string signal = detail.Contains(";cause=windows-startup-stack-overflow;", StringComparison.Ordinal)
            || detail.Contains(";cause=windows-access-violation;", StringComparison.Ordinal) ? "startup"
            : detail.Contains(":cause=desktop-close-timeout;", StringComparison.Ordinal) ? "shutdown"
            : detail.Contains(":cause=desktop-observation-mismatch;", StringComparison.Ordinal) ? "dispatch"
            : checks.Any(e => e.Kind == ReviewCheckKind.Validation && !e.Passed) ? "build" : "delivery";
        if ((signal is "dispatch" or "shutdown") && DesktopRepair.Identify(contract, revision, checks) is { } repair)
        {
            var steps = contract.Desktop.First(s => s.Id == repair.Scenario).Steps;
            if (signal == "dispatch" && steps[repair.Step] == "see:Required") signal = "validation";
            else if (signal == "dispatch" && repair.Transition.Contains("title was recognized BEFORE Enter", StringComparison.Ordinal))
                signal = "layout";
            else if (signal == "dispatch" && repair.Transition.Contains("previously matched unchanged fields", StringComparison.Ordinal))
                signal = "edit";
            try
            {
                _corpus.PublishCase(new CaseReplay(contract.Digest[7..], signal, repair.Scenario, repair.Step,
                    signal == "shutdown" ? "close-timeout" : "observation-mismatch",
                    FactoryLessonCorpus.Digest(proof), "unresolved"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Console.Error.WriteLine("Case publication unavailable: " + ex.GetType().Name);
            }
        }
        Record(signal, false, proof);
    }

    // Resolve script coordinates only against the current frozen contract. No imported
    // instruction, input value or previous customer's OCR is included in the prompt.
    internal static string? Replay(CaseReplay item, AcceptanceContract contract)
    {
        if (contract.Digest != "sha256:" + item.Contract) return null;
        var steps = contract.Desktop?.FirstOrDefault(s => s.Id == item.Scenario)?.Steps;
        static bool IsCheck(string s) => s.StartsWith("see:", StringComparison.Ordinal) ||
            s.StartsWith("absent:", StringComparison.Ordinal);
        if (steps is null || item.Step < 0 || item.Step >= steps.Count || !IsCheck(steps[item.Step]) ||
            item.Step + 1 < steps.Count && IsCheck(steps[item.Step + 1])) return null;
        if (item.Cause == "close-timeout")
        {
            int next = Array.FindIndex(contract.Desktop!.ToArray(), s => s.Id == item.Scenario) + 1;
            if (item.Step != steps.Count - 1) return null;
            if (next == contract.Desktop!.Count) return "verify normal window close and clean process termination";
            return contract.Desktop[next].Steps[0] == "restart"
                ? "close the window normally and restart using the same store" : null;
        }
        int i = item.Step;
        while (i >= 0 && IsCheck(steps[i])) i--;
        int end = i;
        while (i >= 0 && !IsCheck(steps[i])) i--;
        string sequence = string.Join(" -> ", steps.Skip(i + 1).Take(end - i).TakeLast(16)
            .Select(s => s.StartsWith("type:", StringComparison.Ordinal) ? "type" : s));
        return sequence.Length > 0 ? sequence : "initial window visibility";
    }

    internal async ValueTask<FactoryWorkDispatch> PrepareAsync(FactoryWorkDispatch job, string source,
        AcceptanceContract? contract, string worktree, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!retrieve) return job;
            var reader = new AgentExecutionIdentity(job.AgentDefinitionId, job.AgentProfileVersion, job.SessionId, "implementation");
            var cases = contract?.Desktop is not null
                ? _corpus.Cases(contract.Digest["sha256:".Length..]).ToArray() : Array.Empty<CaseReplay>();
            var selected = await _corpus.ResolveAsync(new ContextQuery(job.WorkItemId, job.AgentDefinitionId,
                job.AgentProfileVersion, [BlackboardView.AgentCapabilities], 720), reader, cancellationToken,
                cases.Select(c => c.Lesson).ToHashSet(StringComparer.Ordinal));
            if (selected.Count == 0) return job;
            string? moduleSource = null;
            if (System.Text.RegularExpressions.Regex.IsMatch(source, @"(?m)^\s*(pub\s+)?mod\s+ui\s*;"))
            {
                string file = WorkspacePaths.Resolve(worktree, "src/ui.rs");
                if (File.Exists(file) && new FileInfo(file).Length <= 180_000)
                    moduleSource = await File.ReadAllTextAsync(file, cancellationToken);
            }
            var guidance = new StringBuilder("\nSHARED FACTORY EXPERIENCE (advisory, verify on this revision).");
            var folder = Path.Combine(control.Root, "telemetry", "lesson-use");
            Directory.CreateDirectory(folder);
            foreach (var entry in selected.OrderByDescending(e => cases.Any(c => c.Lesson == e.Id)))
            {
                string locations = FactoryLessonCorpus.Inspect(entry, source);
                guidance.Append($"\n{entry.Id} ({entry.Failures} negative, {entry.Successes} positive observations). ")
                    .Append(entry.Content.Skill).Append(' ').Append(entry.Content.Rule);
                if (entry.Failures >= 2) guidance.Append(" Recurrence: ").Append(entry.Content.Escalation);
                if (locations.Length > 0) guidance.Append(" Inspect src/main.rs lines: ").Append(locations);
                string moduleLocations = moduleSource is null ? "" : FactoryLessonCorpus.Inspect(entry, moduleSource);
                if (moduleLocations.Length > 0) guidance.Append(" Inspect src/ui.rs lines: ").Append(moduleLocations);
                if (entry.Id == "layout")
                {
                    foreach (var (name, text) in new[] { ("src/main.rs", source), ("src/ui.rs", moduleSource ?? "") })
                    {
                        string hint = RealModelImplementationRunner.NarrowButtonHint(text);
                        if (hint.Length > 0) guidance.Append(' ').Append(name).Append(hint);
                    }
                }
                var scripts = new List<string>();
                foreach (var group in cases.Where(c => c.Lesson == entry.Id)
                    .GroupBy(c => (c.Scenario, c.Step, c.Cause))
                    .OrderByDescending(g => g.Count(c => c.Result == "failed")).ThenByDescending(g => g.Count())
                    .ThenBy(g => g.Key.Scenario, StringComparer.Ordinal).ThenBy(g => g.Key.Step).Take(2))
                {
                    var script = group.OrderByDescending(c => c.Result == "failed")
                        .ThenByDescending(c => c.Result == "recovered").ThenBy(c => c.Id, StringComparer.Ordinal).First();
                    var sequence = Replay(script, contract!);
                    if (sequence is null) continue;
                    scripts.Add(script.Id);
                    guidance.Append($" Add a production-path regression for [{sequence}]. ")
                        .Append(group.Any(c => c.Result == "failed")
                            ? "This transition was unresolved in a prior failed run. Test the input route before changing the reducer."
                            : "Check the transition against the original contract, including after later edits.");
                }
                string session = FactoryLessonCorpus.Digest(job.SessionId.Value);
                var receipt = new { session, entry.Id, entry.Version, entry.Content.Script,
                    entry.Failures, entry.Successes, scripts, hits = locations.Length > 0 || moduleLocations.Length > 0,
                    method = FactoryLessonCorpus.Digest(JsonSerializer.Serialize(entry.Content)) };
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
