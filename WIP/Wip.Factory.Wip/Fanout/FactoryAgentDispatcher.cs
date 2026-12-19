using Microsoft.Extensions.DependencyInjection;
using Wip.Abstractions.Agents;
using Wip.Abstractions.Chat;
using Wip.Abstractions.Identifiers;
using Wip.Builder;
using Wip.Factory.Adaptation;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Contracts.Plugins;
using Wip.Factory.Contracts.Profiles;
using Wip.Factory.Contracts.Telemetry;

namespace Wip.Factory.Wip.Fanout;

/// <summary>One bounded execution request produced by the factory for a pinned profile.</summary>
public sealed record FactoryWorkDispatch(
    SessionId SessionId,
    WorkItemId WorkItemId,
    StageName Stage,
    AgentDefinitionId AgentDefinitionId,
    AgentProfileVersion AgentProfileVersion,
    string Task,
    string? SystemPrompt = null,
    IReadOnlyList<ToolDefinition>? Tools = null)
{
    public bool ReserveVerificationTurn { get; init; }
    public bool AllowToolReselection { get; init; }
}

/// <summary>What one dispatch produced. Tokens are separated so cost is derivable (F-E.7).</summary>
public sealed record FactoryAgentResult(
    SessionId SessionId,
    AgentProfileVersion AgentProfileVersion,
    string ModelId,
    bool Completed,
    string? FailureCategory,
    int InputTokens,
    int OutputTokens,
    IReadOnlyList<string> OutputArtifactRefs)
{
    public bool Succeeded => Completed;
    public string? FailureReason { get; init; }
    public bool Retryable { get; init; } = true;
}

/// <summary>
/// The only seam through which the factory executes an agent. The production implementation delegates
/// to <c>WipRuntimeOrchestrator.RunAgentAsync</c>, so the factory never owns a model/tool loop
/// (F-E.2, source §9.1).
/// </summary>
public interface IFactoryAgentExecutionPort
{
    ValueTask<AgentExecutionResult> ExecuteAsync(
        AgentExecutionRequest request,
        WipBuilder builder,
        IServiceProvider scopedServices,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Resolves the pinned profile, verifies every referenced capability is admitted, authorizes the
/// profile's requested permissions, opens a scope from the <b>host</b> provider, and executes one
/// bounded session (F-E.1–F-E.9).
/// </summary>
public sealed class FactoryAgentDispatcher
{
    public const string ProfileNotPinnedCategory = "profile-not-pinned";
    public const string CapabilityUnavailableCategory = "capability-unavailable";
    public const string PermissionDeniedCategory = "permission-denied";
    public const string EmptyModelContentCategory = "empty-model-content";
    public const string NoSessionCategory = "session-not-found";
    public const string ForgedToolCategory = "forged-tool-definition";

    private readonly IAgentProfileRegistry _profiles;
    private readonly IReadOnlyDictionary<AgentDefinitionId, FactoryAgentDefinition> _definitions;
    private readonly ICapabilityCatalog _catalog;
    private readonly AgentProfilePermissionResolver _authorization;
    private readonly IFactoryAgentExecutionPort _port;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WipBuilder _builder;
    private readonly IAgentSessionTraceStore? _traces;

    public FactoryAgentDispatcher(
        IAgentProfileRegistry profiles,
        IEnumerable<FactoryAgentDefinition> definitions,
        ICapabilityCatalog catalog,
        AgentProfilePermissionResolver authorization,
        IFactoryAgentExecutionPort port,
        IServiceScopeFactory scopeFactory,
        WipBuilder builder,
        IAgentSessionTraceStore? traces = null)
    {
        _profiles = profiles ?? throw new ArgumentNullException(nameof(profiles));
        ArgumentNullException.ThrowIfNull(definitions);
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _authorization = authorization ?? throw new ArgumentNullException(nameof(authorization));
        _port = port ?? throw new ArgumentNullException(nameof(port));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _builder = builder ?? throw new ArgumentNullException(nameof(builder));
        _traces = traces;
        _definitions = definitions.ToDictionary(static definition => definition.AgentDefinitionId);
    }

    public async ValueTask<FactoryAgentResult> ExecuteAsync(
        FactoryWorkDispatch dispatch,
        CancellationToken cancellationToken = default)
    {
        var execution = await ExecuteWithOutputAsync(dispatch, cancellationToken).ConfigureAwait(false);
        return execution.Result;
    }

    /// <summary>
    /// Explicit opt-in to the final model content for a trusted caller that needs to interpret it.
    /// Content is untrusted, transient, and available only on successful dispatch. It is not an
    /// accepted artifact, an evidence reference, or part of the ordinary result/telemetry contract.
    /// </summary>
    public async ValueTask<(FactoryAgentResult Result, string? FinalContent)> ExecuteWithOutputAsync(
        FactoryWorkDispatch dispatch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dispatch);
        var offeredTools = dispatch.Tools?.ToArray() ?? [];

        if (!_definitions.TryGetValue(dispatch.AgentDefinitionId, out var definition))
        {
            return Refuse(dispatch, ProfileNotPinnedCategory, "definition-not-registered", 0, 0);
        }

        var profile = await _profiles
            .GetAsync(new AgentProfileId("factory." + ShortName(dispatch.AgentDefinitionId)), dispatch.AgentProfileVersion, cancellationToken)
            .ConfigureAwait(false);

        if (profile is null)
        {
            return Refuse(dispatch, ProfileNotPinnedCategory, "version-not-published", 0, 0);
        }

        // Every capability the profile pins must be admitted; refuse before any session work (F-E.8).
        foreach (var reference in profile.Draft.Skills.Concat(profile.Draft.Tools))
        {
            if (!_catalog.TryResolve(reference.CapabilityId, reference.Version, out _))
            {
                return Refuse(
                    dispatch,
                    CapabilityUnavailableCategory,
                    $"{reference.CapabilityId.Value}@{reference.Version.Value}",
                    0,
                    0);
            }
        }

        // The model-facing definitions must be a subset of the pinned profile. A caller that forges a tool
        // definition cannot widen what the WIP tool loop will invoke (v0.4 FAC-P1-06.1/.6).
        if (offeredTools.Length > 0)
        {
            var pinned = profile.Draft.Tools
                .Select(static reference => reference.CapabilityId.Value)
                .ToHashSet(StringComparer.Ordinal);

            var forged = offeredTools
                .Where(definition => !pinned.Contains(definition.Name))
                .Select(static definition => definition.Name)
                .ToArray();

            if (forged.Length > 0)
            {
                return Refuse(dispatch, ForgedToolCategory, string.Join(",", forged), 0, 0);
            }
        }

        // Authorization precedes execution so a denial creates no session side effects (F-D.6).
        var authorization = _authorization.Resolve(new AgentProfileAuthorizationContext(
            profile,
            definition,
            SessionId: dispatch.SessionId));

        if (!authorization.Allowed)
        {
            return Refuse(dispatch, PermissionDeniedCategory, authorization.Reason ?? "denied", 0, 0);
        }

        var executionPolicy = profile.Draft.ExecutionPolicy;
        var request = new AgentExecutionRequest(
            dispatch.SessionId,
            dispatch.Task,
            profile.Draft.Model.PreferredModel,
            dispatch.SystemPrompt,
            offeredTools,
            initialMessages: null,
            new AgentLoopOptions
            {
                Treatment = dispatch.ReserveVerificationTurn ? Environment.GetEnvironmentVariable("MODUS_HISTORY") switch
                {
                    null or "A" => HistoryTreatment.Immutable,
                    "B" => HistoryTreatment.Diagnostic,
                    "C" => HistoryTreatment.Selective,
                    "D" => HistoryTreatment.Hybrid,
                    _ => throw new InvalidOperationException("Unknown history treatment")
                } : HistoryTreatment.Immutable,
                MaxSteps = executionPolicy.MaxSteps,
                LedgerWindowTokens = profile.Draft.Model.PreferredModel == "deepseek-flash"
                    ? profile.Draft.ContextPolicy.MaxContextTokens : null,
                MaxTotalTokens = executionPolicy.MaxTotalTokens,
                Timeout = TimeSpan.FromSeconds(executionPolicy.TimeoutSeconds),
                MaxConsecutiveToolFailures = executionPolicy.MaxConsecutiveToolFailures,
                ReserveVerificationTurn = dispatch.ReserveVerificationTurn,
                AllowToolReselection = dispatch.AllowToolReselection,
                EnforceToolAllowlist = true
            });

        // The scope comes from the host provider; the factory never builds its own (F-E.4).
        using var scope = _scopeFactory.CreateScope();
        var result = await _port
            .ExecuteAsync(request, _builder, scope.ServiceProvider, cancellationToken)
            .ConfigureAwait(false);

        var inputTokens = result.Usage?.InputTokens ?? 0;
        var outputTokens = result.Usage?.OutputTokens ?? 0;

        // A reasoning model can consume tokens and return no content (RISK-003). That is a failure,
        // never a completed step that would record an empty artifact as success.
        var empty = result.Succeeded && string.IsNullOrWhiteSpace(result.FinalMessage?.Content);
        var observed = empty
            ? Refuse(dispatch, EmptyModelContentCategory, "model-returned-no-content", inputTokens, outputTokens).Result
            : new FactoryAgentResult(dispatch.SessionId, profile.Version, request.ModelId,
                result.Succeeded, result.Succeeded ? null : result.Status.ToString(), inputTokens, outputTokens, []);

        if (result.Status == AgentExecutionStatus.Failed)
            observed = observed with { FailureReason = SafeFailure(result.Error) };

        // An offered definition or an assistant request alone is not an invocation.
        var names = offeredTools.Select(static t => t.Name).ToHashSet(StringComparer.Ordinal);
        var calls = result.Steps.SelectMany(step => step.AssistantMessage.ToolCalls.Zip(step.ToolResults))
            .Where(pair => pair.First.Id == pair.Second.ToolCallId && names.Contains(pair.First.Name)).ToArray();
        var boundaryFailure = observed.FailureReason == "tool-not-offered" ? "tool-not-offered" :
            calls.Where(pair => pair.Second.IsError).Select(pair => ClassifyToolError(pair.Second.Content))
                .FirstOrDefault(category => category is "path-outside-worktree" or "path-reparse-point" or
                    "access-denied" or "permission-denied" or "no-worktree");
        if (boundaryFailure is not null)
        {
            // A later model declaration cannot erase a real security refusal. The dispatch
            // is terminal and must not be automatically replayed as an ordinary model failure.
            observed = observed with { Completed = false, FailureCategory = nameof(AgentExecutionStatus.Failed),
                FailureReason = boundaryFailure, Retryable = false };
        }

        // Record a returned execution, not an admission refusal or an inferred result of an exception.
        // The model ID identifies the requested model; the port does not attest the served model.
        // No prompt, model text, tool arguments, or unobserved tool names enter this evidence.
        if (_traces is not null)
        {
            var patchAttempts = calls.Where(static p => p.First.Name == "factory.tool.apply-patch")
                .Select(p => PatchAttemptCategory(p.First.Arguments, p.Second.IsError, p.Second.Content))
                .GroupBy(static category => category, StringComparer.Ordinal)
                .OrderBy(static group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{group.Key}:{group.Count()}")
                .ToArray();
            var patchSummary = patchAttempts.Length == 0 ? "" : "; patchAttempts=" + string.Join(",", patchAttempts);
            var compilerCodes = calls.Where(p => !p.Second.IsError && offeredTools.Any(t => t.IsVerification && t.Name == p.First.Name))
                .SelectMany(p => CompilerCodeObservations(p.Second.Content))
                .GroupBy(static code => code, StringComparer.Ordinal)
                .OrderBy(static group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{group.Key}:{group.Count()}")
                .ToArray();
            var compilerSummary = compilerCodes.Length == 0 ? "" : "; compilerCodes=" + string.Join(",", compilerCodes);
            var pending = CountPendingCargoRechecks(calls.Select(pair =>
                (offeredTools.First(tool => tool.Name == pair.First.Name), pair.Second)).ToArray());
            var pendingSummary = pending == 0 ? "" : $"; pendingCargoRecheck={pending}";
            // The first three errors below are a readable sample, not sufficient evidence for
            // admitting a long sequence of recoverable patch misses. Count every returned error by
            // fixed category, without recording its arguments, paths or raw exception message.
            var errorCounts = SummarizeToolErrors(calls.Select(p => (p.First.Name, p.Second)).ToArray());
            var errorSummary = errorCounts.Length == 0 ? "" : "; toolErrorCounts=" + string.Join(",", errorCounts);
            var summary = $"Execution port returned; model identity is requested; steps={result.Steps.Count}{patchSummary}{compilerSummary}{pendingSummary}{errorSummary}; toolErrors={calls.Count(p => p.Second.IsError)}";
            if (result.VerificationPrompts is > 0) summary += $"; verificationPrompts={result.VerificationPrompts}";
            var rejected = result.Steps.Count(step => step.ToolResults.Count == 0 &&
                step.AssistantMessage.ToolCalls.Any(call => !names.Contains(call.Name)));
            if (rejected > 0) summary += $"; unofferedBatchesRejected={rejected}";
            foreach (var pair in calls.Where(static p => p.Second.IsError).Take(3))
            {
                // Preserve the failing operation without copying paths, hunks, or provider arguments.
                var category = ClassifyToolError(pair.Second.Content);
                summary += $"; {pair.First.Name}={category}";
            }
            foreach (var pair in calls.Where(p => offeredTools.Any(t => t.IsVerification && t.Name == p.First.Name)).Take(12))
            {
                string status = "unknown";
                if (pair.Second.IsError) status = "rejected";
                else
                {
                    try
                    {
                        using var json = System.Text.Json.JsonDocument.Parse(pair.Second.Content);
                        var root = json.RootElement;
                        if (root.ValueKind == System.Text.Json.JsonValueKind.Object)
                        {
                            if (root.TryGetProperty("commandState", out var commandState)
                                && commandState.ValueKind == System.Text.Json.JsonValueKind.String
                                && commandState.GetString() == "not-started:manifest-missing")
                                status = "manifest-missing";
                            else if (root.TryGetProperty("terminatedByWallTime", out var wall) && wall.ValueKind == System.Text.Json.JsonValueKind.True)
                                status = "wall-limit";
                            else if (root.TryGetProperty("cargoTestOutcome", out var outcome)
                                && outcome.ValueKind == System.Text.Json.JsonValueKind.String && outcome.GetString() == "no-tests")
                                status = "no-tests";
                            else if (root.TryGetProperty("exitCode", out var code) && code.ValueKind == System.Text.Json.JsonValueKind.Number && code.TryGetInt32(out var value))
                                status = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        }
                    }
                    catch (System.Text.Json.JsonException) { status = "unparseable"; }
                }
                summary += "; check=" + status;
            }
            if (observed.FailureReason == "tool-not-offered")
            {
                // Distinguish a known tool attempted after the turn closed from a tool name
                // outside the dispatch set. Record fixed categories, never raw requested names.
                var refused = result.Steps.LastOrDefault()?.AssistantMessage.ToolCalls ?? [];
                var outside = refused.Any(call => !names.Contains(call.Name));
                summary += outside ? "; refusal=not-in-offered-set" : "; refusal=closed-turn";
                if (outside && refused.Any(call => call.Name is
                    "factory_tool_list-files" or "factory_tool_read-file" or "factory_tool_search-text"
                    or "factory_tool_apply-patch" or "factory_tool_write-file" or "factory_tool_run-command"
                    or "factory_tool_list_files" or "factory_tool_read_file" or "factory_tool_search_text"
                    or "factory_tool_apply_patch" or "factory_tool_write_file" or "factory_tool_run_command"
                    or "list-files" or "read-file" or "search-text" or "apply-patch" or "write-file" or "run-command"))
                    summary += "; refusalNameClass=legacy-factory-name";
            }
            if (result.Error == "Tool failure limit reached on closed inspections.")
                summary += "; reason=closed-inspections";
            if (observed.FailureReason is { } reason) summary += "; reason=" + reason;
            await _traces.AppendAsync(new AgentSessionTrace(dispatch.SessionId, dispatch.WorkItemId,
                dispatch.AgentDefinitionId, profile.Version, new ModelId(request.ModelId),
                inputTokens, outputTokens, observed.Completed ? "Completed" : "Failed",
                observed.FailureCategory, calls.Select(static p => p.First.Name).ToArray(), summary,
                DateTimeOffset.UtcNow)
            {
                PromptCacheHitTokens = result.Usage?.PromptCacheHitTokens,
                PromptCacheMissTokens = result.Usage?.PromptCacheMissTokens,
                Requests = result.Requests,
                Treatment = request.Options.Treatment.ToString(),
                ModelRequests = result.ModelRequests,
                ToolInvocations = result.ToolInvocations,
                ToolMilliseconds = result.ToolMilliseconds,
                LoopMilliseconds = result.LoopMilliseconds,
                LedgerWindowTokens = request.Options.LedgerWindowTokens
            }, cancellationToken).ConfigureAwait(false);
        }

        return (observed, observed.Completed ? result.FinalMessage?.Content : null);
    }

    // Only fixed categories may cross this boundary. Exception text can contain provider data.
    // Only known rustc code shapes may leave the verification observation.
    /// <summary>Counts successful source-write calls after the last actual, isolated positive Cargo test.
    /// This is a pending recheck observation, not proof of a changed tree or acceptance.</summary>
    public static int CountPendingCargoRechecks(IReadOnlyList<(ToolDefinition Tool, ToolResult Result)> observations)
    {
        bool passingTest = false;
        int pending = 0;
        foreach (var (tool, result) in observations)
        {
            if (tool.IsVerification)
            {
                pending = 0;
                passingTest = false;
                if (result.IsError || tool.Name != "factory.tool.run-command") continue;
                try
                {
                    using var json = System.Text.Json.JsonDocument.Parse(result.Content);
                    var root = json.RootElement;
                    passingTest = root.ValueKind == System.Text.Json.JsonValueKind.Object &&
                        root.TryGetProperty("subcommand", out var command) && command.ValueKind == System.Text.Json.JsonValueKind.String &&
                        command.GetString() == "test" &&
                        root.TryGetProperty("cargoTestOutcome", out var outcome) && outcome.ValueKind == System.Text.Json.JsonValueKind.String &&
                        outcome.GetString() == "passed" &&
                        root.TryGetProperty("exitCode", out var exit) && exit.ValueKind == System.Text.Json.JsonValueKind.Number &&
                        exit.TryGetInt32(out int code) && code == 0 &&
                        root.TryGetProperty("terminatedByWallTime", out var wall) && wall.ValueKind == System.Text.Json.JsonValueKind.False &&
                        root.TryGetProperty("isolationApplied", out var isolation) && isolation.ValueKind == System.Text.Json.JsonValueKind.True;
                }
                catch (System.Text.Json.JsonException) { /* malformed is not verification */ }
            }
            else if (passingTest && tool.IsEdit && !result.IsError && (tool.Name is "factory.tool.write-file" or "factory.tool.apply-patch"))
            {
                pending++;
            }
        }
        return pending;
    }

    /// <summary>All returned tool errors, summarized by fixed category rather than raw provider data.</summary>
    public static string[] SummarizeToolErrors(IReadOnlyList<(string Tool, ToolResult Result)> calls) =>
        calls.Where(static p => p.Result.IsError)
            .GroupBy(p => (p.Tool, Category: ClassifyToolError(p.Result.Content)))
            .OrderBy(g => g.Key.Tool, StringComparer.Ordinal).ThenBy(g => g.Key.Category, StringComparer.Ordinal)
            .Select(g => $"{g.Key.Tool}/{g.Key.Category}:{g.Count()}").ToArray();

    /// <summary>Fixed error categories only; never include raw paths, arguments or diagnostic messages.</summary>
    public static string ClassifyToolError(string content) => content switch
    {
        string s when s.StartsWith("tool-error: InvalidOperationException: patch-context-not-found:", StringComparison.Ordinal) => "patch-context-not-found",
        string s when s.StartsWith("tool-error: InvalidOperationException: patch-unsupported-form:", StringComparison.Ordinal) => "patch-unsupported-form",
        string s when s.StartsWith("tool-error: InvalidOperationException: patch-target-missing:", StringComparison.Ordinal) => "patch-target-missing",
        string s when s.StartsWith("tool-error: InvalidOperationException: search-invalid-pattern:", StringComparison.Ordinal) => "search-invalid-pattern",
        string s when s.StartsWith("tool-error: InvalidOperationException: search-regex-timeout:", StringComparison.Ordinal) => "search-regex-timeout",
        string s when s.StartsWith("tool-error: InvalidOperationException: path-outside-worktree:", StringComparison.Ordinal) => "path-outside-worktree",
        string s when s.StartsWith("tool-error: InvalidOperationException: path-reparse-point:", StringComparison.Ordinal) => "path-reparse-point",
        string s when s.StartsWith("tool-error: InvalidOperationException: no-worktree:", StringComparison.Ordinal) => "no-worktree",
        string s when s.StartsWith("tool-error: UnauthorizedAccessException:", StringComparison.Ordinal) => "access-denied",
        string s when s.StartsWith("tool-error: DirectoryNotFoundException:", StringComparison.Ordinal)
            || s.StartsWith("tool-error: FileNotFoundException:", StringComparison.Ordinal) => "workspace-not-found",
        string s when s.StartsWith("tool-error: IOException:", StringComparison.Ordinal) => "workspace-io",
        string s when s.StartsWith("tool-error: PathTooLongException:", StringComparison.Ordinal) => "path-too-long",
        string s when s.StartsWith("timeout:", StringComparison.Ordinal) => "timeout",
        string s when s.StartsWith("cancelled:", StringComparison.Ordinal) => "cancelled",
        string s when s.StartsWith("invalid-arguments:", StringComparison.Ordinal) => "invalid-arguments",
        string s when s.StartsWith("permission-denied:", StringComparison.Ordinal) => "permission-denied",
        _ => "tool-error"
    };

    private static IReadOnlyList<string> CompilerCodeObservations(string content)
    {
        try
        {
            using var json = System.Text.Json.JsonDocument.Parse(content);
            if (json.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object
                || !json.RootElement.TryGetProperty("cargoCompilerErrorCodes", out var codes)
                || codes.ValueKind != System.Text.Json.JsonValueKind.Array) return [];
            return codes.EnumerateArray().Take(8)
                .Where(static code => code.ValueKind == System.Text.Json.JsonValueKind.String)
                .Select(static code => code.GetString()!)
                .Where(static code => code == "uncoded" || System.Text.RegularExpressions.Regex.IsMatch(code, @"\AE\d{4}\z"))
                .Distinct(StringComparer.Ordinal).ToArray();
        }
        catch (System.Text.Json.JsonException) { return []; }
    }

    // Only fixed categories and counts are retained. Never retain a patch path, token,
    // replacement text, provider-supplied property name, or raw failure message.
    private static string PatchAttemptCategory(System.Text.Json.JsonElement arguments, bool isError, string content)
    {
        bool Has(string name) => arguments.ValueKind == System.Text.Json.JsonValueKind.Object
            && arguments.EnumerateObject().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)
                && p.Value.ValueKind is not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined));
        var formats = new string?[]
        {
            Has("rangeToken") ? "token" : null,
            Has("rangeEdits") ? "batch" : null,
            Has("rangeSha256") || Has("startLine") || Has("lineCount") ? "coordinates" : null,
            Has("oldText") ? "old-text" : null,
            Has("unifiedDiff") ? "unified" : null
        }.Where(static mode => mode is not null).ToArray();
        var format = formats.Length == 1 ? formats[0] : formats.Length == 0 ? "unknown" : "mixed";
        if (!isError) return format + ":ok";
        const string prefix = "tool-error: InvalidOperationException: patch-context-not-found: ";
        var reason = "rejected";
        if (content.StartsWith(prefix, StringComparison.Ordinal))
        {
            var detail = content[prefix.Length..];
            reason = detail switch
            {
                string s when s.StartsWith("old-text-not-found.", StringComparison.Ordinal) => "not-found",
                string s when s.StartsWith("old-text-ambiguous.", StringComparison.Ordinal) => "ambiguous",
                string s when s.StartsWith("old-text-unchanged.", StringComparison.Ordinal) => "unchanged",
                string s when s.StartsWith("range-stale.", StringComparison.Ordinal) => "stale",
                string s when s.StartsWith("range-unchanged.", StringComparison.Ordinal) => "unchanged",
                string s when s.StartsWith("range-oversized.", StringComparison.Ordinal) => "oversized",
                string s when s.StartsWith("invalid range token;", StringComparison.Ordinal) => "invalid-token",
                string s when s.StartsWith("range edits overlap.", StringComparison.Ordinal) => "overlap",
                _ => "context"
            };
        }
        return format + ":" + reason;
    }

    private static string SafeFailure(string? error)
    {
        if (error == "verification-not-ready") return "verification-not-ready";
        if (error == "tool-not-offered") return "tool-not-offered";
        if (error is null || !error.StartsWith("model-error:", StringComparison.Ordinal)) return "execution-failed";
        if (error.Contains("malformed tool-call arguments", StringComparison.Ordinal)) return "model-malformed-tool-arguments";
        if (error.Contains("without an id", StringComparison.Ordinal)) return "model-missing-tool-id";
        if (error.Contains("without a name", StringComparison.Ordinal)) return "model-missing-tool-name";
        if (error.Contains("did not include any choices", StringComparison.Ordinal)) return "model-empty-choices";
        var status = System.Text.RegularExpressions.Regex.Match(error, @"status code ([1-5][0-9]{2})\b");
        if (status.Success) return "model-http-" + status.Groups[1].Value;
        if (error.StartsWith("model-error: HttpRequestException:", StringComparison.Ordinal)) return "model-transport";
        if (error.StartsWith("model-error: InvalidOperationException:", StringComparison.Ordinal)) return "model-invalid-operation";
        if (error.StartsWith("model-error: JsonException:", StringComparison.Ordinal)) return "model-json";
        return "model-error";
    }

    private static string ShortName(AgentDefinitionId definitionId)
        => definitionId.Value.StartsWith("factory.", StringComparison.Ordinal)
            ? definitionId.Value["factory.".Length..]
            : definitionId.Value;

    private static (FactoryAgentResult Result, string? FinalContent) Refuse(
        FactoryWorkDispatch dispatch,
        string category,
        string detail,
        int inputTokens,
        int outputTokens) =>
        (new FactoryAgentResult(dispatch.SessionId, dispatch.AgentProfileVersion, string.Empty, false, category + ":" + detail, inputTokens, outputTokens, [])
        { Retryable = category is not (PermissionDeniedCategory or ForgedToolCategory) }, null);
}
