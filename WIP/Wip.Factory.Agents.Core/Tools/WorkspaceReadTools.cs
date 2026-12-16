using System.Text.RegularExpressions;
using Wip.Abstractions.Capabilities;

namespace Wip.Factory.Agents.Core.Tools;

/// <summary>Shared path confinement for every workspace tool (v0.3 §6.1).</summary>
public static class WorkspacePaths
{
    public const string OutsideWorktreeCategory = "path-outside-worktree";
    public const string NoWorktreeCategory = "no-worktree";
    public const string ReparseCategory = "path-reparse-point";

    public static string Resolve(string worktreePath, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(worktreePath))
        {
            throw new InvalidOperationException($"{NoWorktreeCategory}: the session has no worktree.");
        }

        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidOperationException($"{OutsideWorktreeCategory}: a path is required.");
        }

        if (Path.IsPathRooted(relativePath))
        {
            throw new InvalidOperationException($"{OutsideWorktreeCategory}: '{relativePath}' is absolute.");
        }

        var separator = Path.DirectorySeparatorChar;
        var root = Path.GetFullPath(worktreePath).TrimEnd(separator);
        var target = Path.GetFullPath(Path.Combine(root, relativePath));

        if (!target.Equals(root, StringComparison.OrdinalIgnoreCase)
            && !target.StartsWith(root + separator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"{OutsideWorktreeCategory}: '{relativePath}' resolves outside the worktree.");
        }

        // A symlink or junction inside the worktree could still point outside it.
        var probe = new FileInfo(target);
        if (probe.Exists && probe.LinkTarget is not null)
        {
            throw new InvalidOperationException($"{ReparseCategory}: '{relativePath}' is a link.");
        }

        var directory = new DirectoryInfo(Path.GetDirectoryName(target) ?? root);
        while (directory is not null && directory.FullName.Length >= root.Length)
        {
            if (directory.Exists && directory.LinkTarget is not null)
            {
                throw new InvalidOperationException($"{ReparseCategory}: '{relativePath}' traverses a link.");
            }

            directory = directory.Parent;
        }

        return Path.GetRelativePath(root, target).Replace(separator, '/') is var relative
            ? target
            : target;
    }

    public static string Relative(string worktreePath, string absolutePath)
        => Path.GetRelativePath(Path.GetFullPath(worktreePath), absolutePath).Replace(Path.DirectorySeparatorChar, '/');
}

public sealed record ListFilesRequest(string? Path, int MaxEntries = 200);

public sealed record ListFilesResult(IReadOnlyList<string> Entries, bool Truncated);

/// <summary>Lists files under a worktree-relative directory, predictably sorted.</summary>
public sealed class ListFilesTool : ITool<ListFilesRequest, ListFilesResult>
{
    public ValueTask<ListFilesResult> ExecuteAsync(ListFilesRequest request, CapabilityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var root = Path.GetFullPath(context.WorktreePath ?? throw new InvalidOperationException(WorkspacePaths.NoWorktreeCategory));
        var target = WorkspacePaths.Resolve(context.WorktreePath!, request.Path ?? ".");
        var max = Math.Clamp(request.MaxEntries, 1, 1000);

        if (!Directory.Exists(target))
        {
            return ValueTask.FromResult(new ListFilesResult([], false));
        }

        var cargo = File.Exists(Path.Combine(root, "Cargo.toml"));
        var entries = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
            .Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                  && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(path => WorkspacePaths.Relative(root, path))
            .Where(path => !cargo || !path.StartsWith("target/", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static path => path, StringComparer.Ordinal)
            .ToArray();

        var truncated = entries.Length > max;
        return ValueTask.FromResult(new ListFilesResult(entries.Take(max).ToArray(), truncated));
    }
}

/// <summary>Digest-bound source slices. A token commits to the complete current file, path and exact range.</summary>
internal static class WorkspacePatchRange
{
    internal const int MaxLines = 80;
    internal const int MaxCharacters = 16000;

    internal static (int Start, int Length) Locate(string text, int startLine, int lineCount)
    {
        InvalidOperationException Invalid() => new($"{ApplyPatchTool.ContextNotFoundCategory}: invalid bounded line range; read a fresh range.");
        if (startLine < 1 || lineCount < 1 || lineCount > MaxLines)
            throw Invalid();

        int start = 0;
        for (int line = 1; line < startLine; line++)
        {
            int newline = text.IndexOf('\n', start);
            if (newline < 0) throw Invalid();
            start = newline + 1;
        }

        int end = start;
        for (int line = 0; line < lineCount; line++)
        {
            if (end >= text.Length) throw Invalid();
            int newline = text.IndexOf('\n', end);
            end = newline < 0 ? text.Length : newline + 1;
        }
        if (end - start > MaxCharacters) throw Invalid();
        return (start, end - start);
    }

    internal static string Token(int startLine, int lineCount, string digest) =>
        FormattableString.Invariant($"r1:{startLine}:{lineCount}:{digest}");

    internal static (int StartLine, int LineCount, string Digest) ParseToken(string? token)
    {
        var parts = token?.Split(':', 5);
        if (parts is not { Length: 5 } || parts[0] != "r1" || parts[3] != "sha256"
            || !int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int start)
            || !int.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int count)
            || start < 1 || count < 1 || count > MaxLines || !Regex.IsMatch(parts[4], @"\A[0-9a-f]{64}\z")
            || token != Token(start, count, "sha256:" + parts[4]))
            throw new InvalidOperationException($"{ApplyPatchTool.ContextNotFoundCategory}: invalid range token; read a fresh range.");
        return (start, count, "sha256:" + parts[4]);
    }

    internal static string Digest(string relativePath, string text, int startLine, int lineCount)
    {
        var payload = System.Text.Json.JsonSerializer.Serialize(new
        {
            Version = "workspace-patch-range@1", RelativePath = relativePath, StartLine = startLine,
            LineCount = lineCount, Text = text
        });
        return "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }
}

public sealed record ReadFileRequest(string Path, int MaxCharacters = 20000, int StartLine = 1, int? LineCount = null);

public sealed record ReadFileResult(string Path, string Content, bool Truncated, int TotalCharacters)
{
    /// <summary>A confined path can be absent; that is an observation, not an empty existing file or an edit authorization.</summary>
    public bool Exists { get; init; } = true;

    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RangeSha256 { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? RangeToken { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? StartLine { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? LineCount { get; init; }
}

/// <summary>Reads a worktree file with a hard output bound.</summary>
public sealed class ReadFileTool : ITool<ReadFileRequest, ReadFileResult>
{
    // RuntimeToolInvoker's default hard observation limit is 8000 serialized characters.
    // Account for JSON escapes, path, range token and metadata before returning an observation.
    private const int WireObservationLimit = 7600;
    private static readonly System.Text.Json.JsonSerializerOptions WireJson =
        new(System.Text.Json.JsonSerializerDefaults.Web);
    private static readonly string DigestShape = "sha256:" + new string('0', 64);

    private static bool FitsWire(ReadFileResult result) =>
        System.Text.Json.JsonSerializer.Serialize(result, WireJson).Length <= WireObservationLimit;

    private static ReadFileResult EnsureWire(ReadFileResult result) => FitsWire(result)
        ? result
        : throw new InvalidOperationException("read-observation-path-too-long: metadata alone exceeds the wire bound.");

    private static ReadFileResult BoundFragment(string relative, string text, int start, int length)
    {
        ReadFileResult Make(int size) => new(relative, text.Substring(start, size),
            start + size < text.Length, text.Length);
        var requested = Make(length);
        if (FitsWire(requested)) return requested;
        int low = 0, high = length;
        while (low < high)
        {
            int middle = low + (high - low + 1) / 2;
            if (FitsWire(Make(middle))) low = middle;
            else high = middle - 1;
        }
        // Do not cut a surrogate pair in a diagnostic fragment.
        if (low > 0 && start + low < text.Length && char.IsHighSurrogate(text[start + low - 1])
            && char.IsLowSurrogate(text[start + low])) low--;
        return EnsureWire(Make(low));
    }

    public async ValueTask<ReadFileResult> ExecuteAsync(ReadFileRequest request, CapabilityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var absolute = WorkspacePaths.Resolve(context.WorktreePath!, request.Path);
        ArgumentOutOfRangeException.ThrowIfLessThan(request.StartLine, 1);
        string text;
        try
        {
            text = await File.ReadAllTextAsync(absolute, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Path confinement and reparse checks already ran. No file was read, created,
            // or authorized for editing; permission/path/IO failures still remain errors.
            return EnsureWire(new ReadFileResult(WorkspacePaths.Relative(context.WorktreePath!, absolute), "", false, 0)
            {
                Exists = false
            });
        }
        var limit = Math.Clamp(request.MaxCharacters, 1, 200_000);
        // Reading is an observation, not an edit. Return the available complete prefix
        // near EOF or within the character budget. Only a whole-line range gets an edit token;
        // a partial first line or empty read is ordinary diagnostic output, not a tool failure.
        if (request.LineCount is int requestedLines)
        {
            var relative = WorkspacePaths.Relative(context.WorktreePath!, absolute);
            int rangeStart = 0;
            for (int line = 1; line < request.StartLine; line++)
            {
                int newline = text.IndexOf('\n', rangeStart);
                if (newline < 0)
                    return EnsureWire(new ReadFileResult(relative, string.Empty, false, text.Length));
                rangeStart = newline + 1;
            }
            int end = rangeStart, actualLines = 0;
            int lineLimit = Math.Clamp(requestedLines, 1, WorkspacePatchRange.MaxLines);
            int characterLimit = Math.Min(limit, WorkspacePatchRange.MaxCharacters);
            while (end < text.Length && actualLines < lineLimit)
            {
                int newline = text.IndexOf('\n', end);
                int candidate = newline < 0 ? text.Length : newline + 1;
                if (candidate - rangeStart > characterLimit) break;
                // DigestShape reserves the exact serialized token length before selecting the whole-line range.
                var candidateResult = new ReadFileResult(relative, text.Substring(rangeStart, candidate - rangeStart),
                    candidate < text.Length, text.Length)
                {
                    RangeSha256 = DigestShape,
                    RangeToken = WorkspacePatchRange.Token(request.StartLine, actualLines + 1, DigestShape),
                    StartLine = request.StartLine,
                    LineCount = actualLines + 1
                };
                if (!FitsWire(candidateResult)) break;
                end = candidate;
                actualLines++;
            }
            if (actualLines == 0)
            {
                int fragmentLength = Math.Min(text.Length - rangeStart, characterLimit);
                return BoundFragment(relative, text, rangeStart, fragmentLength);
            }
            var digest = WorkspacePatchRange.Digest(relative, text, request.StartLine, actualLines);
            return EnsureWire(new ReadFileResult(relative, text.Substring(rangeStart, end - rangeStart),
                end < text.Length, text.Length)
            {
                RangeSha256 = digest,
                RangeToken = WorkspacePatchRange.Token(request.StartLine, actualLines, digest),
                StartLine = request.StartLine,
                LineCount = actualLines
            });
        }

        var start = 0;
        for (var line = 1; line < request.StartLine; line++)
        {
            var newline = text.IndexOf('\n', start);
            if (newline < 0)
            {
                start = text.Length;
                break;
            }
            start = newline + 1;
        }
        var length = Math.Min(text.Length - start, limit);
        return BoundFragment(WorkspacePaths.Relative(context.WorktreePath!, absolute), text, start, length);
    }
}

public sealed record SearchTextRequest(string Pattern, string? Glob = null, int MaxMatches = 50, bool Regex = false);

public sealed record SearchTextResult(IReadOnlyList<string> Matches, bool Truncated);

/// <summary>Bounded literal or regex search across the worktree, reporting path:line.</summary>
public sealed class SearchTextTool : ITool<SearchTextRequest, SearchTextResult>
{
    public ValueTask<SearchTextResult> ExecuteAsync(SearchTextRequest request, CapabilityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrEmpty(request.Pattern))
        {
            throw new ArgumentException("A search pattern is required.", nameof(request));
        }

        var root = Path.GetFullPath(context.WorktreePath ?? throw new InvalidOperationException(WorkspacePaths.NoWorktreeCategory));
        var cargo = File.Exists(Path.Combine(root, "Cargo.toml"));
        var glob = string.IsNullOrWhiteSpace(request.Glob) ? (cargo ? "*.rs" : "*.cs") : request.Glob!;
        var max = Math.Clamp(request.MaxMatches, 1, 500);

        var matches = new List<string>();
        var truncated = false;

        // Match against relative names. Directory.EnumerateFiles interprets "src/**" as a
        // literal directory on Windows, and a supplied directory must never change the search root.
        var pattern = glob.Replace('\\', '/');
        var relativeGlob = pattern.Contains('/');
        var matcher = new Regex(@"\A" + Regex.Escape(pattern)
            .Replace(@"\*\*/", "(?:.*/)?", StringComparison.Ordinal)
            .Replace(@"\*", "[^/]*", StringComparison.Ordinal)
            .Replace(@"\?", "[^/]", StringComparison.Ordinal) + @"\z",
            RegexOptions.NonBacktracking | RegexOptions.CultureInvariant |
                (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None),
            TimeSpan.FromMilliseconds(250));
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        };
        foreach (var file in Directory.EnumerateFiles(root, "*", options)
                     .Where(path => matcher.IsMatch(relativeGlob ? WorkspacePaths.Relative(root, path) : Path.GetFileName(path)))
                     .Where(path => !cargo || !WorkspacePaths.Relative(root, path).StartsWith("target/", StringComparison.OrdinalIgnoreCase))
                     .Where(static path => !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                                           && !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                     .OrderBy(static path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
            }
            catch (IOException)
            {
                continue;
            }

            for (var i = 0; i < lines.Length; i++)
            {
                var hit = request.Regex
                    ? Regex.IsMatch(lines[i], request.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(250))
                    : lines[i].Contains(request.Pattern, StringComparison.Ordinal);

                if (!hit)
                {
                    continue;
                }

                if (matches.Count >= max)
                {
                    truncated = true;
                    break;
                }

                matches.Add($"{WorkspacePaths.Relative(root, file)}:{i + 1}: {lines[i].Trim()}");
            }

            if (truncated)
            {
                break;
            }
        }

        return ValueTask.FromResult(new SearchTextResult(matches, truncated));
    }
}
