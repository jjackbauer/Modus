using System.Text.Json;
using System.Text.RegularExpressions;
using Wip.Abstractions.Capabilities;

namespace Wip.Factory.Wip.Isolation;

public sealed record RunCommandRequest(string Subcommand, IReadOnlyList<string> Arguments);

public sealed record RunCommandResult(
    string Subcommand,
    int? ExitCode,
    string StandardOutput,
    string StandardError,
    bool TerminatedByWallTime,
    bool IsolationApplied,
    int Redactions = 0)
{
    /// <summary>Independent of the raw process exit; zero executed tests is not a verified test run.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CargoTestOutcome { get; init; }

    /// <summary>Explicit precondition observation; no process was launched.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? CommandState { get; init; }

    /// <summary>A narrow negative observation of conventional src/main.rs, not proof of the actual binary target.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DesktopEntryPointObservation { get; init; }

    /// <summary>Fixed rustc diagnostic codes from machine messages, never compiler source text or paths.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? CargoCompilerErrorCodes { get; init; }
}

/// <summary>
/// Runs a bounded <c>dotnet</c> or host-selected <c>cargo</c> subcommand inside the session worktree (v0.3 §6.1). There is no shell: the
/// subcommand and its arguments are passed as an argument vector, so metacharacters are literal. The
/// subcommand allowlist and the fail-closed isolation requirement are both enforced here rather than trusted
/// to the caller.
/// </summary>
public sealed class RunCommandTool : ITool<RunCommandRequest, RunCommandResult>
{
    public const string SubcommandNotAllowedCategory = "subcommand-not-allowed";
    public const string IsolationUnavailableCategory = "isolation-unavailable";

    private static readonly HashSet<string> AllowedSubcommands = new(StringComparer.Ordinal)
    {
        "new", "restore", "build", "test", "run", "publish"
    };

    private static readonly HashSet<string> CargoSubcommands = new(StringComparer.Ordinal) { "build", "test" };
    private bool Cargo { get; init; }
    public static RunCommandTool ForCargo() => new() { Cargo = true };
    public static IReadOnlyCollection<string> CargoSubcommandsForPolicy => CargoSubcommands.ToArray();

    /// <summary>The closed interface allowlist, exposed so the security policy can verify what actually enforces it.</summary>
    public static IReadOnlyCollection<string> AllowedSubcommandsForPolicy => AllowedSubcommands.ToArray();

    /// <summary>The redaction policy applied to child-process output before it becomes an observation.</summary>
    public static string RedactionPolicyVersion => SecretRedactor.PolicyVersion;

    private readonly IProcessRunner _runner;
    private readonly ISecretRedactor _redactor;
    private readonly string _dotnetPath;

    public RunCommandTool(IProcessRunner? runner = null, string? dotnetPath = null, ISecretRedactor? redactor = null)
    {
        _runner = runner ?? new BoundedProcessRunner();
        _dotnetPath = dotnetPath ?? "dotnet";
        _redactor = redactor ?? new SecretRedactor();
    }

    public async ValueTask<RunCommandResult> ExecuteAsync(
        RunCommandRequest request,
        CapabilityContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (Cargo ? !CargoSubcommands.Contains(request.Subcommand) || request.Arguments is not { Count: 0 }
                  : !AllowedSubcommands.Contains(request.Subcommand))
        {
            throw new InvalidOperationException($"{SubcommandNotAllowedCategory}: '{request.Subcommand}'.");
        }

        if (string.IsNullOrWhiteSpace(context.WorktreePath))
        {
            throw new InvalidOperationException($"{WorkspacePathsBridge.NoWorktreeCategory}: the session has no worktree.");
        }

        var arguments = new List<string> { request.Subcommand };
        if (Cargo)
        {
            if (!File.Exists(Path.Combine(context.WorktreePath, "Cargo.toml")))
                return new RunCommandResult(request.Subcommand, null, "",
                    "cargo-manifest-required: no process started. Create the root Cargo.toml and actual source before retrying.",
                    false, false)
                {
                    CommandState = "not-started:manifest-missing",
                    CargoTestOutcome = request.Subcommand == "test" ? "not-run" : null
                };
            arguments.AddRange(["--quiet", "--jobs", "1", "--message-format", "json"]);
        }
        else
            arguments.AddRange(request.Arguments);

        var result = await _runner
            .RunAsync(
                Cargo ? "cargo" : _dotnetPath,
                arguments,
                context.WorktreePath,
                new ProcessBounds(TimeSpan.FromMinutes(5), 2L * 1024 * 1024 * 1024),
                cancellationToken)
            .ConfigureAwait(false);

        // Fail closed: a run without OS resource controls is not a bounded run (v0.3 §6.3).
        if (!result.IsolationApplied)
        {
            throw new InvalidOperationException($"{IsolationUnavailableCategory}: resource controls were not applied.");
        }

        // Child-process output can contain credentials. Redact before it reaches a model observation or evidence;
        // an unredactable result is a named refusal, never raw output (v0.4 FAC-P1-06.5).
        var redactions = 0;
        var (output, error, codes) = Cargo
            ? CompactCompilerStreams(result.StandardOutput, result.StandardError)
            : (result.StandardOutput, result.StandardError, Array.Empty<string>());
        var standardOutput = Redact(output, ref redactions);
        var standardError = Redact(error, ref redactions);

        var observation = new RunCommandResult(
            request.Subcommand,
            result.ExitCode,
            Trim(standardOutput),
            Trim(standardError),
            result.TerminatedByWallTime,
            result.IsolationApplied,
            redactions)
        {
            CargoTestOutcome = Cargo && request.Subcommand == "test"
                ? result.TerminatedByWallTime ? "wall-limit"
                    : result.ExitCode != 0 ? "failed"
                    : System.Text.RegularExpressions.Regex.IsMatch(standardOutput, @"(?m)^test result: ok\. [1-9]\d* passed;")
                        ? "passed" : "no-tests"
                : null,
            CargoCompilerErrorCodes = Cargo && codes.Length > 0 ? codes : null,
            DesktopEntryPointObservation = Cargo && result.ExitCode == 0 && !result.TerminatedByWallTime
                ? await ObserveConventionalDesktopEntryPointAsync(context.WorktreePath, cancellationToken).ConfigureAwait(false)
                : null
        };
        // The generic runtime truncates after JSON serialization. Cargo diagnostics can exceed
        // that limit even when each raw stream is bounded: JSON escaping can expand each line.
        // Keep the real exit/isolation/timeout facts and a bounded diagnostic excerpt parseable.
        return Cargo ? CompactCargoObservation(observation) : observation;
    }

    // Deliberately narrow: never infer GUI readiness from the absence of these patterns,
    // and never claim that a conventional source file is the resolved Cargo binary target.
    public static string? ClassifyConventionalDesktopEntryPoint(string text)
    {
        var bounded = text.Length > 1800 ? text[..1800] : text;
        if (Regex.IsMatch(bounded, @"\A\s*fn\s+main\s*\(\s*\)\s*\{\s*\}", RegexOptions.CultureInvariant))
            return "empty";
        if (Regex.IsMatch(bounded, """\A\s*fn\s+main\s*\(\s*\)\s*\{\s*(?:e?println|e?print)!\s*\(\s*"(?:[^"\\]|\\.)*"\s*\)\s*;\s*\}""", RegexOptions.CultureInvariant))
            return "console-only";
        return null;
    }

    private static async ValueTask<string?> ObserveConventionalDesktopEntryPointAsync(string worktree, CancellationToken cancellationToken)
    {
        try
        {
            var src = new DirectoryInfo(Path.Combine(worktree, "src"));
            var entry = new FileInfo(Path.Combine(src.FullName, "main.rs"));
            if (!src.Exists || (src.Attributes & FileAttributes.ReparsePoint) != 0
                || !entry.Exists || (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                return null;
            using var reader = new StreamReader(entry.FullName);
            var buffer = new char[1800];
            int length = await reader.ReadBlockAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            return ClassifyConventionalDesktopEntryPoint(new string(buffer, 0, length));
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    // Cargo's short format drops expected/found types and related declarations.
    // JSON allows us to keep those diagnostic facts without returning raw crate
    // artifact metadata, rendered source comments, or arbitrary dependency logs.
    private static (string Output, string Error, string[] Codes) CompactCompilerStreams(string stdout, string stderr)
    {
        var testOutput = new System.Text.StringBuilder();
        var diagnostics = new List<string>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in stdout.Split('\n'))
        {
            if (line.StartsWith('{'))
            {
                try
                {
                    using var json = JsonDocument.Parse(line);
                    var root = json.RootElement;
                    if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("reason", out var reason))
                    {
                        if (reason.GetString() == "compiler-message" && diagnostics.Count < 20 &&
                            root.TryGetProperty("message", out var error) && error.GetProperty("level").GetString() == "error")
                        {
                            var code = error.GetProperty("code");
                            var id = code.ValueKind == JsonValueKind.Object ? code.GetProperty("code").GetString() : "error";
                            if (codes.Count < 8)
                                codes.Add(id is not null && Regex.IsMatch(id, @"\AE\d{4}\z") ? id : "uncoded");
                            var message = BoundedCompilerText(error.GetProperty("message").GetString(), 180);
                            var primary = error.GetProperty("spans").EnumerateArray()
                                .FirstOrDefault(span => span.GetProperty("is_primary").GetBoolean());
                            var site = primary.ValueKind == JsonValueKind.Object
                                ? LocalSpanSite(primary) : "";
                            var label = primary.ValueKind == JsonValueKind.Object &&
                                primary.TryGetProperty("label", out var spanLabel)
                                ? BoundedCompilerText(spanLabel.GetString(), 120) : "";
                            diagnostics.Add(($"{site} {id}: {message} {label} " + RelatedCompilerContext(error)).Trim());
                        }
                        continue;
                    }
                }
                catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
                {
                    // A malformed machine record is not a trustworthy diagnostic.
                    continue;
                }
            }
            testOutput.AppendLine(line.TrimEnd('\r'));
        }
        return (testOutput.ToString(), diagnostics.Count == 0 ? stderr
            : string.Join("\n", diagnostics) + "\n" + stderr, codes.OrderBy(static code => code, StringComparer.Ordinal).ToArray());
    }

    private static string BoundedCompilerText(string? value, int limit)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var text = string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= limit ? text : text[..limit];
    }

    private static string LocalSpanSite(JsonElement span)
    {
        if (!span.TryGetProperty("file_name", out var name) || name.ValueKind != JsonValueKind.String)
            return "";
        var file = name.GetString()!.Replace('\\', '/');
        if (!Regex.IsMatch(file, @"\A(?:[\w-]+/)*[\w.-]+\.rs\z")) return "";
        return $"{file}:{span.GetProperty("line_start")}:{span.GetProperty("column_start")}";
    }

    /// <summary>Bounded rustc type notes and confined local declaration excerpts, never rendered raw output.</summary>
    public static string RelatedCompilerContext(JsonElement error)
    {
        var result = new List<string>();
        // rustc reports the opening delimiter or previous definition as a sibling
        // of the primary span. Only showing the final brace invites an unrelated edit.
        if (error.TryGetProperty("spans", out var related) && related.ValueKind == JsonValueKind.Array)
        {
            foreach (var span in related.EnumerateArray().Take(12))
            {
                if (result.Count >= 3) break;
                if (!span.TryGetProperty("is_primary", out var primary) || primary.ValueKind != JsonValueKind.False ||
                    !span.TryGetProperty("label", out var label) || label.ValueKind != JsonValueKind.String) continue;
                var description = label.GetString()!;
                if (!Regex.IsMatch(description, "delimiter|previous definition|other definition|duplicate definition|conflicting implementation",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) continue;
                var site = LocalSpanSite(span);
                if (!site.StartsWith("src/", StringComparison.Ordinal) && !site.StartsWith("tests/", StringComparison.Ordinal)) continue;
                result.Add("Related source location " + site + " " + BoundedCompilerText(description, 140));
            }
        }
        if (!error.TryGetProperty("children", out var children) || children.ValueKind != JsonValueKind.Array)
            return string.Join("; ", result);
        foreach (var child in children.EnumerateArray().Take(8))
        {
            if (result.Count >= 4) break;
            if (!child.TryGetProperty("level", out var level) || level.GetString() != "note") continue;
            var message = child.GetProperty("message").GetString() ?? "";
            if (message.StartsWith("expected ", StringComparison.Ordinal) && message.Contains("found ", StringComparison.Ordinal) ||
                message.StartsWith("multiple `impl`s satisfying `", StringComparison.Ordinal) &&
                    message.Contains("found in the following crates:", StringComparison.Ordinal) ||
                message.StartsWith("required for `", StringComparison.Ordinal) &&
                    message.Contains(" to implement `", StringComparison.Ordinal))
                result.Add(BoundedCompilerText(message, 240));
            if (message != "function defined here" && message != "method defined here" && message != "arguments to this function are incorrect")
                continue;
            if (!child.TryGetProperty("spans", out var spans) || spans.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var span in spans.EnumerateArray().Take(2))
            {
                if (result.Count >= 4) break;
                var site = LocalSpanSite(span);
                bool registry = site.Length == 0 && span.TryGetProperty("file_name", out var name)
                    && name.ValueKind == JsonValueKind.String
                    && Regex.IsMatch(name.GetString()!.Replace('\\', '/'),
                        @"(?:^|/)registry/src/[\w.-]{1,100}/[\w.-]+-\d+\.\d+\.\d+[\w.+-]*/src/(?:[\w.-]+/)*[\w.-]+\.rs\z",
                        RegexOptions.CultureInvariant);
                if ((site.Length == 0 && !registry) || !span.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.Array)
                    continue;
                var snippet = string.Join(" ", text.EnumerateArray().Take(2)
                    .Select(line => (line.GetProperty("text").GetString() ?? "").Split("//", 2)[0].Trim()));
                // The compiler already reported these declaration lines; no external file is opened.
                // Never expose the dependency's installation path or unrelated external spans.
                if (registry && !Regex.IsMatch(snippet, @"\bfn\s+[a-zA-Z_]\w*\s*(?:<|\()"))
                    continue;
                result.Add(message + " " + (registry ? "registry dependency declaration" : site)
                    + " " + BoundedCompilerText(snippet, 180));
            }
        }
        return string.Join("; ", result.Distinct(StringComparer.Ordinal));
    }

    private static readonly System.Text.Json.JsonSerializerOptions ObservationJson =
        System.Text.Json.JsonSerializerOptions.Web;

    private static RunCommandResult CompactCargoObservation(RunCommandResult observation)
    {
        const int maxJson = 5200;
        if (System.Text.Json.JsonSerializer.Serialize(observation, ObservationJson).Length <= maxJson)
            return observation;

        // Prioritize compiler diagnostics; use the space remaining for actual test output.
        var stderr = TrimEncoded(observation.StandardError, 3500);
        var stdout = TrimEncoded(observation.StandardOutput,
            4650 - System.Text.Json.JsonSerializer.Serialize(stderr, ObservationJson).Length);
        var compact = observation with { StandardOutput = stdout, StandardError = stderr };
        if (System.Text.Json.JsonSerializer.Serialize(compact, ObservationJson).Length > maxJson)
            throw new InvalidOperationException("cargo-observation-bound-exceeded");
        return compact;
    }

    private static string TrimEncoded(string text, int budget)
    {
        if (System.Text.Json.JsonSerializer.Serialize(text, ObservationJson).Length <= budget)
            return text;

        const string marker = "\n[truncated]";
        int low = 0, high = text.Length;
        while (low < high)
        {
            int mid = low + (high - low + 1) / 2;
            if (System.Text.Json.JsonSerializer.Serialize(text[..mid] + marker, ObservationJson).Length <= budget)
                low = mid;
            else
                high = mid - 1;
        }
        // Prefer complete compiler diagnostic lines without discarding most of the excerpt.
        int end = low == 0 ? -1 : text.LastIndexOf('\n', low - 1);
        if (end > low / 2) low = end;
        if (low > 0 && char.IsHighSurrogate(text[low - 1])) --low;
        return text[..low] + marker;
    }

    private string Redact(string value, ref int redactions)
    {
        try
        {
            var redacted = _redactor.Redact(value, out var count);
            redactions += count;
            return redacted;
        }
        catch (SecretRedactionException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw new SecretRedactionException(exception.GetType().Name);
        }
    }

    private static string Trim(string text)
        => text.Length <= 8000 ? text : text[..8000] + "\n[truncated]";
}

/// <summary>Keeps the no-worktree category in one place across assembly boundaries.</summary>
public static class WorkspacePathsBridge
{
    public const string NoWorktreeCategory = "no-worktree";
}
