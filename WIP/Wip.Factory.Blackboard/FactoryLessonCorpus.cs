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
    private static readonly Dictionary<string, Lesson> Library = LoadLibrary();

    private static Dictionary<string, Lesson> LoadLibrary()
    {
        // Only the reviewed, assembly-pinned bundle can supply behavior. CI copies of
        // the catalog are for inspection. Data from previous trials never replaces it.
        using var stream = typeof(FactoryLessonCorpus).Assembly.GetManifestResourceStream("factory.rust-desktop.lessons")
            ?? throw new InvalidDataException("Missing factory lesson pack");
        return JsonSerializer.Deserialize<Dictionary<string, Lesson>>(stream)
            ?? throw new InvalidDataException("Invalid factory lesson pack");
    }

    public static string Digest(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static string Key(Receipt row) =>
        Digest(string.Join('|', row.Scope, row.Lesson, row.Outcome, row.Evidence));

    private static bool Valid(Receipt row) =>
        row.Scope == Scope && row.Lesson is not null && Library.ContainsKey(row.Lesson)
        && row.Outcome is "failed" or "passed" && row.Evidence is { Length: 64 }
        && Regex.IsMatch(row.Evidence, @"\A[a-f0-9]{64}\z");

    public IEnumerable<CaseReplay> Cases(string contract) =>
        CaseReplay.Load(Path.Combine(root, Scope, "scripts"), contract);

    private string Entries => Path.Combine(root, Scope, "experience");

    public void Publish(Receipt row)
    {
        if (!Valid(row)) throw new ArgumentException("Unknown lesson or evidence", nameof(row));
        PublishBytes(Entries, Key(row), JsonSerializer.SerializeToUtf8Bytes(row));
    }

    public void PublishCase(CaseReplay script)
    {
        if (!script.Valid) throw new ArgumentException("Invalid replay", nameof(script));
        PublishBytes(Path.Combine(root, Scope, "scripts"), script.Id, JsonSerializer.SerializeToUtf8Bytes(script));
    }

    private static void PublishBytes(string directory, string id, byte[] bytes)
    {
        Directory.CreateDirectory(directory);
        string target = Path.Combine(directory, id + ".json");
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
        AgentExecutionIdentity reader, CancellationToken cancellationToken = default, IReadOnlySet<string>? activeCases = null)
    {
        var board = new FactoryBlackboard();
        var choices = new Dictionary<string, Selection>(StringComparer.Ordinal);
        var producer = new AgentExecutionIdentity(new AgentDefinitionId("factory.retrospective"),
            new AgentProfileVersion(1), new("shared-corpus-v1"), "retrospective", true);
        var groups = Read().GroupBy(row => row.Lesson)
            .OrderByDescending(g => activeCases?.Contains(g.Key) == true)
            .ThenByDescending(g => g.Key == "delivery" && g.Any(row => row.Outcome == "passed"))
            .ThenByDescending(g => g.Any(row => row.Outcome == "failed"))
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
            "trace-edit" => ["open_edit(", ".set_value(", "set_input", ".value()", "save_draft("],
            "trace-layout" => ["Button::new(", "CheckButton::new(", "set_label(", "set_align("],
            "trace-startup" => [".handle(", "sync_mode(", "as_widget_ptr(", "redraw(", "show(", "hide("],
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
