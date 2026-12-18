using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Wip.Abstractions.Identifiers;
using Wip.Factory.Contracts.Blackboard;
using Wip.Factory.Contracts.Identifiers;

namespace Wip.Factory.Blackboard;

/// <summary>
/// Durable owner for the shared experience and capability views. A receipt can select
/// a reviewed lesson, never supply instructions, a program, a path or an acceptance result.
/// </summary>
public sealed class FactoryLessonCorpus(string root)
{
    public sealed record Receipt(string Scope, string Lesson, string Outcome, string Evidence);
    public sealed record Lesson(string Skill, string Rule, string Script, string Escalation);
    public sealed record Selection(string Id, string Version, int Failures, int Successes, Lesson Content);
    public const string Scope = "rust-desktop-v1";
    private static readonly Dictionary<string, Lesson> Library = new(StringComparer.Ordinal)
    {
        ["shutdown"] = new(
            "Follow OS close from the focused widget to the last window and loop termination. In a passing single-window FLTK run, Event::Close called app::quit() and only KeyDown entered keyboard dispatch. Verify applicability and restart.",
            "Return unhandled events before accessing state. Never hold a RefCell guard across focus, show, hide or redraw.",
            "trace-close",
            "Replace reentrant callback mutation with a single event owner and queued commands. Verify normal shutdown, not process kill."),
        ["validation"] = new(
            "Follow rejected input through validation, message placement, redraw, cancellation and reopen.",
            "Reserve a visible high-contrast error region. Clear stale text and leave persisted records unchanged.",
            "trace-validation",
            "Audit clipping and overlapping details. Verify that the error is visible while the invalid editor still owns focus."),
        ["dispatch"] = new(
            "Trace one keyboard action through actual widget focus, dispatch, mutation and visible selection after redraw.",
            "Exercise keyboard and pointer paths against the same reducer. A visible field value does not prove persistence.",
            "trace-input",
            "Inspect the previous transition and the next filter together. Test a failed save and a successful save from an empty view."),
        ["build"] = new(
            "Resolve the first compiler diagnostic against the locked package and compiled entry point.",
            "Keep a runnable vertical slice, then run real tests after the smallest coherent edit.",
            "trace-entry",
            "Check for a stale target or duplicated type before repeating a patch. Use a fresh source range."),
        ["delivery"] = new(
            "Preserve an independently verified path from a clean launch through mutation, close, fresh launch and invalid input.",
            "Exercise the same production state transitions on both platforms. A local build or one successful platform is insufficient.",
            "trace-store",
            "Isolate persistence from rendering. Verify the same commit, data directory and locked dependencies after a clean restart.")
    };

    public static string Digest(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static string Key(Receipt row) =>
        Digest(string.Join('|', row.Scope, row.Lesson, row.Outcome, row.Evidence));

    private static bool Valid(Receipt row) =>
        row.Scope == Scope && row.Lesson is not null && Library.ContainsKey(row.Lesson)
        && row.Outcome is "failed" or "passed" && row.Evidence is { Length: 64 }
        && Regex.IsMatch(row.Evidence, @"\A[a-f0-9]{64}\z");

    private string Entries => Path.Combine(root, Scope, "experience");

    public void Publish(Receipt row)
    {
        if (!Valid(row)) throw new ArgumentException("Unknown lesson or evidence", nameof(row));
        Directory.CreateDirectory(Entries);
        string target = Path.Combine(Entries, Key(row) + ".json");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(row);
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target))
            {
                if (!File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
                    throw new InvalidDataException("Conflicting experience receipt");
            }
        }
        finally { File.Delete(temp); }
    }

    public IReadOnlyList<Receipt> Read()
    {
        if (!Directory.Exists(Entries)) return [];
        var rows = new List<Receipt>();
        foreach (var file in new DirectoryInfo(Entries).EnumerateFiles("*.json"))
        {
            if (file.Length is < 1 or > 512 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            try
            {
                var row = JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(file.FullName));
                if (row is not null && Valid(row) && file.Name == Key(row) + ".json") rows.Add(row);
            }
            catch (JsonException) { /* Untrusted imported data has no authority. */ }
        }
        return rows;
    }

    public async ValueTask<IReadOnlyList<Selection>> ResolveAsync(ContextQuery query,
        AgentExecutionIdentity reader, CancellationToken cancellationToken = default)
    {
        var board = new FactoryBlackboard();
        var choices = new Dictionary<string, Selection>(StringComparer.Ordinal);
        var producer = new AgentExecutionIdentity(new AgentDefinitionId("factory.retrospective"),
            new AgentProfileVersion(1), new("shared-corpus-v1"), "retrospective", true);
        var groups = Read().GroupBy(row => row.Lesson)
            .OrderByDescending(g => g.Count(row => row.Outcome == "failed") > 0)
            .ThenByDescending(g => g.Count(row => row.Outcome == "failed"))
            .ThenBy(g => g.Key, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var lesson = Library[group.Key];
            string id = $"lesson-{choices.Count:D2}-{group.Key}";
            int failed = group.Count(r => r.Outcome == "failed");
            string snapshot = string.Join('|', group.Select(Key).Order(StringComparer.Ordinal));
            string version = Digest(JsonSerializer.Serialize(lesson) + "|" + snapshot);
            choices[id] = new Selection(group.Key, version, failed, group.Count() - failed, lesson);
            await board.PublishAsync(new BlackboardReference(new ArtifactId(id), "1",
                BlackboardView.AgentCapabilities, Scope, "sha256:" + version, BlackboardSensitivity.Shared,
                producer.Role, 180), producer, cancellationToken);
            await board.PublishAsync(new BlackboardReference(new ArtifactId("experience-" + group.Key), "1",
                BlackboardView.SessionsAndExperience, Scope, "sha256:" + Digest(snapshot),
                BlackboardSensitivity.Shared, producer.Role, 48), producer, cancellationToken);
        }
        var bundle = await board.ResolveAsync(query, reader, cancellationToken);
        return bundle.References.Where(r => r.View == BlackboardView.AgentCapabilities)
            .Select(r => choices[r.ArtifactId.Value]).ToArray();
    }

    // A bounded read-only script over source already confined by the host. Only
    // line numbers and a closed vocabulary leave the scanner, never matched text.
    public static string Inspect(Selection selection, string source)
    {
        string[] needles = selection.Content.Script switch
        {
            "trace-close" => ["borrow_mut(", ".borrow(", "take_focus(", ".hide(", "Close", "quit("],
            "trace-validation" => ["validate", "error", "redraw(", "set_label("],
            "trace-input" => ["KeyDown", "Shortcut", "take_focus(", ".handle(", ".set_callback("],
            "trace-entry" => ["fn main(", "mod ", "cfg(test)"],
            "trace-store" => ["persist", "save(", "load(", "rename("],
            _ => []
        };
        var lines = source.Split('\n');
        return string.Join(" ", needles.Select(n => (n, hits: lines.Select((s,i) => (s,i))
            .Where(p => p.s.Contains(n, StringComparison.Ordinal)).Take(3).Select(p => p.i + 1).ToArray()))
            .Where(t => t.hits.Length > 0).Select(t => t.n + "@" + string.Join(",", t.hits)));
    }
}
