using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal sealed partial class WebProduction
{
    private static void Files(JsonObject files)
    {
        Require(files.Count is > 0 and <= 160);
        var names = files.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Require(names.Count == files.Count);
        foreach (var (path, value) in files)
        {
            Require(Regex.IsMatch(path, @"\A[a-zA-Z0-9_./+\-]{1,180}\z"));
            var parts = path.ToLowerInvariant().Split('/');
            for (int i = 0; i < parts.Length; i++)
            {
                Require(parts[i] is not ("" or "." or ".." or ".git" or ".github" or ".ssh" or ".env"
                    or ".gitmodules" or ".gitattributes" or "target" or "study"));
                if (i > 0) Require(!names.Contains(string.Join('/', parts[..i])));
            }
            var text = value!.GetValue<string>();
            Require(!text.Contains('\0') && Encoding.UTF8.GetByteCount(text) <= 100_000);
        }
    }

    private static JsonObject Overlay(JsonObject files, JsonObject changes)
    {
        Files(changes);
        var candidate = files.DeepClone().AsObject();
        foreach (var (path, value) in changes) candidate[path] = value!.DeepClone();
        Files(candidate);
        return candidate;
    }

    internal static string Expand(string? original, string body)
    {
        if (body.StartsWith("@@CREATE\n", StringComparison.Ordinal))
        {
            Require(original == null && !string.IsNullOrWhiteSpace(body[9..]) &&
                !body[9..].Split('\n').Any(x => x.StartsWith("@@", StringComparison.Ordinal)));
            return body[9..];
        }
        Require(original != null && body.StartsWith("@@SEARCH\n", StringComparison.Ordinal));
        string source = original!;
        if (body.Contains("\n@@UNTIL\n"))
        {
            var lines = body.Split('\n');
            Require(lines is ["@@SEARCH", _, "@@UNTIL", _, "@@REPLACE", ""]);
            int Anchor(string line)
            {
                Require(line.Trim().Length >= 16 && !line.TrimStart().StartsWith("@@", StringComparison.Ordinal));
                string anchor = "\n" + line + "\n";
                var index = ("\n" + source).IndexOf(anchor, StringComparison.Ordinal);
                Require(index >= 0 && index == ("\n" + source).LastIndexOf(anchor, StringComparison.Ordinal));
                return index;
            }
            int start = Anchor(lines[1]), stop = Anchor(lines[3]);
            Require(stop > start && Encoding.UTF8.GetByteCount(source[start..stop]) <= 32768);
            return source.Remove(start, stop - start);
        }
        var edits = new List<(int Start, int End, string Text)>();
        foreach (string block in body.Split("@@SEARCH\n").Skip(1))
        {
            var pair = block.Split("@@REPLACE\n");
            Require(pair.Length == 2 && pair[0] != pair[1] && pair[0].EndsWith('\n') &&
                !string.IsNullOrWhiteSpace(pair[0]) && edits.Count < 48);
            var index = source.IndexOf(pair[0], StringComparison.Ordinal);
            Require(index >= 0 && index == source.LastIndexOf(pair[0], StringComparison.Ordinal), "ambiguous or stale edit");
            edits.Add((index, index + pair[0].Length, pair[1]));
        }
        int right = source.Length;
        foreach (var edit in edits.OrderByDescending(x => x.Start))
        {
            Require(edit.End <= right, "overlapping edits");
            source = source[..edit.Start] + edit.Text + source[edit.End..];
            right = edit.Start;
        }
        return source;
    }

    private JsonObject Project(string role, JsonObject context)
    {
        if (role != "implementation" || context["scope"]?["owned"] is not JsonArray paths) return context;
        string[] owned = paths.Strings();
        if (owned.Length == 0 || owned.Any(p => p.EndsWith('/') || p is "Cargo.toml" or "Cargo.lock")) return context;
        var files = context.O("files");
        if (files.Sum(p => Encoding.UTF8.GetByteCount(p.Value!.GetValue<string>())) < 750000) return context;
        bool manifest = owned.Any(p => p.EndsWith("/Cargo.toml", StringComparison.Ordinal));
        bool tests = owned.Any(p => p.Contains("/tests/"));
        if (manifest && (tests || !files.ContainsKey("Cargo.lock") || !files.ContainsKey("Cargo.toml"))) return context;
        var view = context.DeepClone().AsObject();
        var omitted = new JsonObject();
        foreach (var (p, v) in files)
        {
            if (owned.Contains(p) || !((p == "Cargo.lock" && !manifest) ||
                (!tests && p.StartsWith("crates/", StringComparison.Ordinal) && p.Contains("/tests/") && p.EndsWith(".rs", StringComparison.Ordinal)))) continue;
            string body = v!.GetValue<string>();
            omitted[p] = Obj(new { sha256 = Hash(body), bytes = Encoding.UTF8.GetByteCount(body) });
            view.O("files").Remove(p);
        }
        view["omittedReadOnlyFiles"] = omitted;
        Event("implementation-projection", new { source = Digest(context), projected = Digest(view), omitted });
        return view;
    }

    private static string[] Lines(string text) => Regex.Matches(text, @"[^\n]*\n|[^\n]+$").Select(x => x.Value).ToArray();

    // Bound quadratic work, retain exact changed coordinates on either side of unchanged runs.
    private static JsonObject Spans(string before, string after)
    {
        var a = Lines(before);
        var b = Lines(after);
        int begin = 0, endA = a.Length, endB = b.Length;
        while (begin < endA && begin < endB && a[begin] == b[begin]) begin++;
        while (endA > begin && endB > begin && a[endA - 1] == b[endB - 1]) { endA--; endB--; }
        int m = endA - begin, n = endB - begin;
        if ((long)m * n > 4_000_000 || a.Length == 0 || b.Length == 0)
            return Obj(new { wholeFile = true, lines = b.Length });
        var table = new int[m + 1, n + 1];
        for (int x = m - 1; x >= 0; x--)
            for (int y = n - 1; y >= 0; y--)
                table[x, y] = a[begin + x] == b[begin + y] ? table[x + 1, y + 1] + 1 : Math.Max(table[x + 1, y], table[x, y + 1]);
        var spans = new JsonArray();
        int i = 0, j = 0;
        while (i < m || j < n)
        {
            if (i < m && j < n && a[begin + i] == b[begin + j]) { i++; j++; continue; }
            var x = i;
            var y = j;
            while ((i < m || j < n) && !(i < m && j < n && a[begin + i] == b[begin + j]))
            {
                if (i < m && (j == n || table[i + 1, j] >= table[i, j + 1])) i++;
                else j++;
            }
            spans.Add(Obj(new { start = begin + y + 1, count = j - y, removed = i - x }));
        }
        return Obj(new { spans });
    }

    private static JsonObject Coordinates(JsonObject files, JsonObject changes)
    {
        var map = new JsonObject();
        foreach (var (path, body) in changes)
            if (!JsonNode.DeepEquals(files[path], body))
                map[path] = Spans(files[path]?.GetValue<string>() ?? "", body!.GetValue<string>());
        Require(map.Count > 0);
        return map;
    }

    private static bool Covers(JsonArray evidence, string path, JsonNode? info) =>
        evidence.OfType<JsonObject>().Any(row =>
        {
            if (row["path"]?.ToString() != path || row["line"] is not JsonValue v || !v.TryGetValue<int>(out int line)
                || string.IsNullOrWhiteSpace(row.S("trace")) || string.IsNullOrWhiteSpace(row.S("negative"))) return false;
            if (info!["wholeFile"] != null) return line >= 1 && line <= Math.Max(1, (int)info["lines"]!);
            return info.A("spans").Any(s => line >= (int)s!["start"]! && line < (int)s["start"]! + Math.Max(1, (int)s["count"]!));
        });

    private async Task<JsonObject> Trace(JsonObject files, JsonObject changes)
    {
        var map = Coordinates(files, changes);
        Require(map.Count <= 12);
        var patches = new JsonObject();
        foreach (var path in map.Select(p => p.Key))
        {
            var info = map.O(path);
            string old = files[path]?.GetValue<string>() ?? "", next = changes.S(path);
            if (info["wholeFile"] != null) patches[path] = Obj(new { before = old, after = next });
            else
            {
                var a = Lines(old);
                var b = Lines(next);
                int delta = 0;
                var parts = new JsonArray();
                foreach (var span in info.A("spans"))
                {
                    int index = (int)span!["start"]! - 1, added = (int)span["count"]!, removed = (int)span["removed"]!;
                    parts.Add(Obj(new
                    {
                        line = index + 1,
                        before = string.Concat(a.Skip(index + delta).Take(removed)),
                        after = string.Concat(b.Skip(index).Take(added)),
                        leading = string.Concat(b.Take(index).TakeLast(4)),
                        trailing = string.Concat(b.Skip(index + added).Take(4))
                    }));
                    delta += removed - added;
                }
                patches[path] = parts;
            }
        }
        var ctx = Obj(new { patches, changedLines = map });
        Event("trace-input", new { @base = Digest(files), candidate = Digest(Overlay(files, changes)), projection = Digest(ctx) });
        var trace = await Ask("change-trace", "Only inspect the changes. Return {evidence:[{path,line,trace,negative}]} once per path using a changed line and a discriminating counterexample. No verdict.", ctx, 3200);
        Require(trace.Count == 1 && trace.A("evidence").Count == map.Count &&
            map.All(x => Covers(trace.A("evidence"), x.Key, x.Value)));
        return trace;
    }

    private async Task TraceAsync()
    {
        var files = request.O("files");
        var changes = request.O("changes");
        Require(Digest(files) == request.S("base") && Digest(Overlay(files, changes)) == request.S("candidate"));
        artifacts["trace"] = await Trace(files, changes);
        state = "trace-only";
        Event(state, new { candidate = request["candidate"] });
    }
}
