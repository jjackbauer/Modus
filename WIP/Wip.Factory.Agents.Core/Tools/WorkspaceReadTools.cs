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

/// <summary>Non-recursive, confined source discovery. Prune build and Git trees before walking.</summary>
internal static class WorkspaceDiscovery
{
    internal const int WireObservationLimit = 7600;
    internal static readonly System.Text.Json.JsonSerializerOptions WireJson =
        new(System.Text.Json.JsonSerializerDefaults.Web);

    internal static int ItemCharacters(string item, int count) =>
        System.Text.Json.JsonSerializer.Serialize(item, WireJson).Length + (count == 0 ? 0 : 1);

    internal static bool ExcludedDirectory(string root, string directory, bool cargo)
    {
        var parts = WorkspacePaths.Relative(root, directory).Split('/');
        return parts.Any(static part => part is "bin" or "obj" or ".git") ||
               cargo && parts[0].Equals("target", StringComparison.OrdinalIgnoreCase);
    }

    internal static IEnumerable<string> Files(string root, string target, bool cargo, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(target)) yield break;
        if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException($"{WorkspacePaths.ReparseCategory}: directory is a reparse point.");
        if (ExcludedDirectory(root, target, cargo)) yield break;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false, AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false, ReturnSpecialDirectories = false
        };
        var pending = new Stack<string>();
        pending.Push(target);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = pending.Pop();
            if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) continue;
            foreach (var entry in Directory.EnumerateFileSystemEntries(directory, "*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (!ExcludedDirectory(root, entry, cargo)) pending.Push(entry);
                }
                else yield return entry;
            }
        }
    }
}

/// <summary>Lists files under a worktree-relative directory, predictably sorted.</summary>
public sealed class ListFilesTool : ITool<ListFilesRequest, ListFilesResult>
{
    public ValueTask<ListFilesResult> ExecuteAsync(ListFilesRequest request, CapabilityContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var root = Path.GetFullPath(context.WorktreePath ?? throw new InvalidOperationException(WorkspacePaths.NoWorktreeCategory));
        var target = WorkspacePaths.Resolve(context.WorktreePath!, request.Path ?? ".");
        var max = Math.Clamp(request.MaxEntries, 1, 1000);
        bool cargo = File.Exists(Path.Combine(root, "Cargo.toml"));

        var entries = new List<string>();
        bool truncated = false;
        int remaining = WorkspaceDiscovery.WireObservationLimit -
            System.Text.Json.JsonSerializer.Serialize(new ListFilesResult([], false), WorkspaceDiscovery.WireJson).Length;
        foreach (var path in WorkspaceDiscovery.Files(root, target, cargo, cancellationToken)
                     .Select(path => WorkspacePaths.Relative(root, path))
                     .OrderBy(static path => path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            int characters = WorkspaceDiscovery.ItemCharacters(path, entries.Count);
            if (entries.Count >= max || characters > remaining)
            {
                truncated = true;
                break;
            }
            entries.Add(path);
            remaining -= characters;
        }
        return ValueTask.FromResult(new ListFilesResult(entries, truncated));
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

        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(request.Pattern) || request.Pattern.Length > 4096 || request.Glob is { Length: > 512 })
        {
            throw new InvalidOperationException("search-invalid-pattern: use a nonempty bounded pattern and glob.");
        }

        Regex? searchRegex = null;
        if (request.Regex)
        {
            // Reject malformed model arguments before discovery and don't expose pattern
            // text or parser details in either the tool error or recovery telemetry.
            try { searchRegex = new Regex(request.Pattern, RegexOptions.None, TimeSpan.FromMilliseconds(250)); }
            catch (ArgumentException)
            {
                throw new InvalidOperationException("search-invalid-pattern: invalid regex; use a shorter valid expression or literal search.");
            }
        }

        var root = Path.GetFullPath(context.WorktreePath ?? throw new InvalidOperationException(WorkspacePaths.NoWorktreeCategory));
        var cargo = File.Exists(Path.Combine(root, "Cargo.toml"));
        var glob = string.IsNullOrWhiteSpace(request.Glob) ? (cargo ? "*.rs" : "*.cs") : request.Glob!;
        var max = Math.Clamp(request.MaxMatches, 1, 500);

        var matches = new List<string>();
        var truncated = false;
        int remaining = WorkspaceDiscovery.WireObservationLimit -
            System.Text.Json.JsonSerializer.Serialize(new SearchTextResult([], false), WorkspaceDiscovery.WireJson).Length;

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
        foreach (var file in WorkspaceDiscovery.Files(root, root, cargo, cancellationToken)
                     .Where(path => matcher.IsMatch(relativeGlob ? WorkspacePaths.Relative(root, path) : Path.GetFileName(path)))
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
                cancellationToken.ThrowIfCancellationRequested();
                bool hit;
                try
                {
                    hit = searchRegex?.IsMatch(lines[i]) ?? lines[i].Contains(request.Pattern, StringComparison.Ordinal);
                }
                catch (RegexMatchTimeoutException)
                {
                    throw new InvalidOperationException("search-regex-timeout: use a simpler expression or literal search.");
                }

                if (!hit)
                {
                    continue;
                }

                if (matches.Count >= max)
                {
                    truncated = true;
                    break;
                }

                string location = $"{WorkspacePaths.Relative(root, file)}:{i + 1}: ";
                string line = lines[i].Trim();
                string item = location + line;
                int characters = WorkspaceDiscovery.ItemCharacters(item, matches.Count);
                if (characters > remaining)
                {
                    // Preserve the source location even if a first matching line alone
                    // exceeds the serialized tool observation. A later read can recover it.
                    if (matches.Count == 0 && WorkspaceDiscovery.ItemCharacters(location, 0) <= remaining)
                    {
                        int low = 0, high = line.Length;
                        while (low < high)
                        {
                            int middle = low + (high - low + 1) / 2;
                            if (WorkspaceDiscovery.ItemCharacters(location + line[..middle], 0) <= remaining)
                                low = middle;
                            else high = middle - 1;
                        }
                        if (low > 0 && low < line.Length && char.IsHighSurrogate(line[low - 1]) && char.IsLowSurrogate(line[low])) low--;
                        matches.Add(location + line[..low]);
                    }
                    truncated = true;
                    break;
                }
                matches.Add(item);
                remaining -= characters;
            }

            if (truncated)
            {
                break;
            }
        }

        return ValueTask.FromResult(new SearchTextResult(matches, truncated));
    }
}
