using System.Text;
using Wip.Abstractions.Capabilities;

namespace Wip.Factory.Agents.Core.Tools;

public sealed record PatchHunkRequest(string Path, string? UnifiedDiff)
{
    public string? OldText { get; init; }
    public string? NewText { get; init; }
    public int? StartLine { get; init; }
    public int? LineCount { get; init; }
    public string? RangeSha256 { get; init; }
    public string? RangeToken { get; init; }
    public IReadOnlyList<RangePatchEdit>? RangeEdits { get; init; }
}

public sealed record RangePatchEdit(string RangeToken, string NewText);

public sealed record PatchHunkResult(string Path, int HunkCount, int AddedLines, int RemovedLines);

/// <summary>
/// Applies a unified diff atomically (v0.3 §6.1): every hunk is matched against the current file first, and
/// if any hunk does not apply the file is left untouched. A partial patch is never committed.
/// </summary>
public sealed class ApplyPatchTool : ITool<PatchHunkRequest, PatchHunkResult>
{
    public string? ProtectedPath { get; init; }
    public const string ContextNotFoundCategory = "patch-context-not-found";
    public const string UnsupportedFormCategory = "patch-unsupported-form";
    public const string TargetMissingCategory = "patch-target-missing";

    public async ValueTask<PatchHunkResult> ExecuteAsync(
        PatchHunkRequest request,
        CapabilityContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var absolute = WorkspacePaths.Resolve(context.WorktreePath!, request.Path);
        WriteWorkspaceFileTool.EnsureWritable(absolute, ProtectedPath);
        if (!File.Exists(absolute))
        {
            throw new InvalidOperationException($"{TargetMissingCategory}: '{request.Path}' does not exist.");
        }

        var original = await File.ReadAllTextAsync(absolute, cancellationToken).ConfigureAwait(false);
        var (updated, hunks, added, removed) = request switch
        {
            { UnifiedDiff: { } diff, OldText: null, NewText: null, StartLine: null, LineCount: null, RangeSha256: null, RangeToken: null, RangeEdits: null } => Apply(original, diff),
            { UnifiedDiff: null, OldText: { Length: > 0 } before, NewText: { } after, StartLine: null, LineCount: null, RangeSha256: null, RangeToken: null, RangeEdits: null } => ReplaceUnique(original, before, after),
            { UnifiedDiff: null, OldText: null, NewText: { } after, StartLine: int startLine,
                LineCount: int lineCount, RangeSha256: { } expected, RangeToken: null, RangeEdits: null } => ReplaceRange(original,
                    WorkspacePaths.Relative(context.WorktreePath!, absolute), startLine, lineCount, expected, after),
            { UnifiedDiff: null, OldText: null, NewText: { } after, StartLine: null,
                LineCount: null, RangeSha256: null, RangeToken: { } token, RangeEdits: null } => ReplaceTokenRanges(original,
                    WorkspacePaths.Relative(context.WorktreePath!, absolute), [new RangePatchEdit(token, after)]),
            { UnifiedDiff: null, OldText: null, NewText: null, StartLine: null,
                LineCount: null, RangeSha256: null, RangeToken: null, RangeEdits: { } edits } => ReplaceTokenRanges(original,
                    WorkspacePaths.Relative(context.WorktreePath!, absolute), edits),
            _ => throw new InvalidOperationException($"{UnsupportedFormCategory}: supply one complete patch format.")
        };

        await File.WriteAllTextAsync(absolute, updated, cancellationToken).ConfigureAwait(false);

        return new PatchHunkResult(
            WorkspacePaths.Relative(context.WorktreePath!, absolute),
            hunks,
            added,
            removed);
    }

    // All tokens must describe the unchanged original file. Validate every
    // disjoint range before constructing a replacement; never apply a subset.
    private static (string, int, int, int) ReplaceTokenRanges(string original, string relativePath,
        IReadOnlyList<RangePatchEdit> edits)
    {
        if (edits.Count is < 1 or > 6)
            throw new InvalidOperationException($"{UnsupportedFormCategory}: supply one to six range edits.");
        var changes = new List<(int Start, int Length, string After)>();
        foreach (var edit in edits)
        {
            if (edit is null || edit.NewText is null)
                throw new InvalidOperationException($"{UnsupportedFormCategory}: each range edit requires token and replacement.");
            var (startLine, count, expected) = WorkspacePatchRange.ParseToken(edit.RangeToken);
            var (start, length) = WorkspacePatchRange.Locate(original, startLine, count);
            var actual = WorkspacePatchRange.Digest(relativePath, original, startLine, count);
            ValidateRangeChange(actual, expected, original.Substring(start, length), edit.NewText);
            changes.Add((start, length, edit.NewText));
        }
        if (changes.Sum(change => change.After.Length) > 32000)
            throw new InvalidOperationException($"{UnsupportedFormCategory}: total replacement exceeds bound.");
        changes.Sort((a, b) => a.Start.CompareTo(b.Start));
        for (int i = 1; i < changes.Count; i++)
            if (changes[i - 1].Start + changes[i - 1].Length > changes[i].Start)
                throw new InvalidOperationException($"{ContextNotFoundCategory}: range edits overlap.");
        static int Lines(string text) => text.Count(ch => ch == '\n') + (text.Length == 0 || text.EndsWith('\n') ? 0 : 1);
        var updated = original;
        foreach (var change in changes.AsEnumerable().Reverse())
            updated = updated.Remove(change.Start, change.Length).Insert(change.Start, change.After);
        return (updated, changes.Count, changes.Sum(change => Lines(change.After)),
            changes.Sum(change => Lines(original.Substring(change.Start, change.Length))));
    }

    private static void ValidateRangeChange(string actual, string expected, string before, string after)
    {
        if (!StringComparer.Ordinal.Equals(actual, expected))
            throw new InvalidOperationException($"{ContextNotFoundCategory}: range-stale. Read the exact current range; any edit invalidates earlier tokens for that file.");
        if (before == after)
            throw new InvalidOperationException($"{ContextNotFoundCategory}: range-unchanged. Supply a replacement that actually changes the selected range.");
        if (after.Length > WorkspacePatchRange.MaxCharacters)
            throw new InvalidOperationException($"{ContextNotFoundCategory}: range-oversized. Split the replacement into smaller non-overlapping ranges.");
    }

    private static (string, int, int, int) ReplaceRange(string original, string relativePath,
        int startLine, int lineCount, string expected, string after)
    {
        var (start, length) = WorkspacePatchRange.Locate(original, startLine, lineCount);
        var actual = WorkspacePatchRange.Digest(relativePath, original, startLine, lineCount);
        var before = original.Substring(start, length);
        ValidateRangeChange(actual, expected, before, after);
        static int Lines(string text) => text.Count(ch => ch == '\n') + (text.Length == 0 || text.EndsWith('\n') ? 0 : 1);
        return (original.Remove(start, length).Insert(start, after), 1, Lines(after), Lines(before));
    }

    private static (string, int, int, int) ReplaceUnique(string original, string before, string after)
    {
        var index = original.IndexOf(before, StringComparison.Ordinal);
        if (index < 0)
            throw new InvalidOperationException($"{ContextNotFoundCategory}: old-text-not-found. Read the exact current range and copy its rangeToken instead of reconstructing oldText.");
        if (before == after)
            throw new InvalidOperationException($"{ContextNotFoundCategory}: old-text-unchanged. Supply a replacement that actually changes the selected text.");
        if (original.IndexOf(before, index + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException($"{ContextNotFoundCategory}: old-text-ambiguous. Read the specific line range and use its rangeToken.");

        static int Lines(string text) => text.Count(ch => ch == '\n') + (text.Length == 0 || text.EndsWith('\n') ? 0 : 1);
        return (original.Remove(index, before.Length).Insert(index, after), 1, Lines(after), Lines(before));
    }

    /// <summary>Pure patch application; separated so it can be tested without a filesystem.</summary>
    public static (string Updated, int Hunks, int Added, int Removed) Apply(string original, string unifiedDiff)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(unifiedDiff);

        var source = original.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var lines = unifiedDiff.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

        var output = new List<string>();
        var cursor = 0;
        var hunks = 0;
        var added = 0;
        var removed = 0;

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];

            if (!line.StartsWith("@@", StringComparison.Ordinal))
            {
                continue; // file headers and diff noise are ignored
            }

            var header = ParseHeader(line);
            if (header is null)
            {
                throw new InvalidOperationException($"{UnsupportedFormCategory}: '{line}'.");
            }

            var (oldStart, oldCount) = header.Value;
            var target = Math.Max(0, oldStart - 1);

            if (target < cursor || target > source.Length)
            {
                throw new InvalidOperationException($"{ContextNotFoundCategory}: hunk at line {oldStart} is out of order.");
            }

            while (cursor < target)
            {
                output.Add(source[cursor++]);
            }

            var consumed = 0;
            var body = new List<string>();

            for (i++; i < lines.Length; i++)
            {
                var bodyLine = lines[i];
                if (bodyLine.StartsWith("@@", StringComparison.Ordinal))
                {
                    i--;
                    break;
                }

                if (bodyLine.Length == 0)
                {
                    continue;
                }

                var marker = bodyLine[0];
                var text = bodyLine.Length > 1 ? bodyLine[1..] : string.Empty;

                switch (marker)
                {
                    case ' ':
                        // Retain the context marker until comparison and emission strip it exactly once.
                        body.Add(bodyLine);
                        consumed++;
                        break;
                    case '-':
                        body.Add("-" + text);
                        consumed++;
                        removed++;
                        break;
                    case '+':
                        body.Add("+" + text);
                        added++;
                        break;
                    case '\\':
                        break;
                    default:
                        throw new InvalidOperationException($"{UnsupportedFormCategory}: '{bodyLine}'.");
                }
            }

            if (consumed != oldCount)
            {
                throw new InvalidOperationException(
                    $"{UnsupportedFormCategory}: hunk at line {oldStart} declares {oldCount} source lines but carries {consumed}.");
            }

            // Match the removed/context lines against the source before emitting anything.
            var sourceSlice = source.Skip(cursor).Take(consumed).ToArray();
            var expected = body.Where(static b => b[0] != '+').Select(static b => b[1..]).ToArray();

            if (!sourceSlice.SequenceEqual(expected, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    $"{ContextNotFoundCategory}: source does not match the hunk at line {oldStart}.");
            }

            foreach (var bodyLine in body)
            {
                if (bodyLine[0] != '-')
                {
                    output.Add(bodyLine[1..]);
                }
            }

            cursor += consumed;
            hunks++;
        }

        while (cursor < source.Length)
        {
            output.Add(source[cursor++]);
        }

        return (string.Join('\n', output), hunks, added, removed);
    }

    private static (int Start, int Count)? ParseHeader(string line)
    {
        var match = System.Text.RegularExpressions.Regex.Match(line, @"^@@\s+-(\d+)(?:,(\d+))?\s+\+\d+(?:,\d+)?\s+@@");
        if (!match.Success)
        {
            return null;
        }

        var start = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var count = match.Groups[2].Success
            ? int.Parse(match.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture)
            : 1;

        return (start, count);
    }
}
