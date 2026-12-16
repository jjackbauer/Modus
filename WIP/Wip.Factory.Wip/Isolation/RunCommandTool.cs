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
                throw new InvalidOperationException("cargo-manifest-required");
            arguments.AddRange(["--quiet", "--jobs", "1", "--message-format", "short"]);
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
        var standardOutput = Redact(result.StandardOutput, ref redactions);
        var standardError = Redact(result.StandardError, ref redactions);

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
                : null
        };
        // The generic runtime truncates after JSON serialization. Cargo diagnostics can exceed
        // that limit even when each raw stream is bounded: JSON escaping can expand each line.
        // Keep the real exit/isolation/timeout facts and a bounded diagnostic excerpt parseable.
        return Cargo ? CompactCargoObservation(observation) : observation;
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
            4800 - System.Text.Json.JsonSerializer.Serialize(stderr, ObservationJson).Length);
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
