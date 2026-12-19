using Wip.Abstractions.Agents;
using Wip.Abstractions.Capabilities;
using Wip.Abstractions.Chat;
using Wip.Abstractions.Tools;

namespace Wip.Runtime.Runtime;

/// <summary>
/// Deterministic agent loop over <see cref="IChatModel"/> and <see cref="IToolInvoker"/> (WP-3.3).
/// The loop appends tool observations as tool messages and stops on a final answer, step budget,
/// token budget, repeated tool failures, timeout or caller cancellation.
/// </summary>
public sealed class AgentExecutor : IAgentExecutor, IStreamingAgentExecutor
{
    private readonly IChatModel _chatModel;
    private readonly IToolInvoker _toolInvoker;

    public AgentExecutor(IChatModel chatModel, IToolInvoker toolInvoker)
    {
        _chatModel = chatModel ?? throw new ArgumentNullException(nameof(chatModel));
        _toolInvoker = toolInvoker ?? throw new ArgumentNullException(nameof(toolInvoker));
    }

    public async ValueTask<AgentExecutionResult> ExecuteAsync(
        AgentExecutionRequest request,
        CapabilityContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var options = request.Options;
        var offeredTools = request.Tools.ToArray();
        var allowedTools = options.EnforceToolAllowlist
            ? offeredTools.Select(static tool => tool.Name).ToHashSet(StringComparer.Ordinal)
            : null;
        var messages = new List<ChatMessage>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(ChatMessage.System(request.SystemPrompt));
        }

        messages.AddRange(request.InitialMessages);
        messages.Add(ChatMessage.User(request.Task));

        var steps = new List<AgentStep>();
        var totalInputTokens = 0;
        var totalOutputTokens = 0;
        var consecutiveFailures = 0;
        var ledger = options.LedgerWindowTokens is > 0;
        bool reselectionUsed = false, awaitingSelection = false;
        ToolDefinition[]? previousTools = null;
        int? hits = 0, misses = 0;
        long lastContext = 0;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        int requests = 0, invocations = 0;
        int editAttempts = 0, failedEdits = 0, prompts = 0;
        bool prompted = false;
        double toolMs = 0;

        var observations = new List<RequestObservation>();
        long sent = 0;
        int activeCount = 0, activeResults = 0;
        void Observe(ModelProviderUsage? usage)
        {
            // Missing counters invalidate the aggregate. Never infer a hit from a matching prefix.
            observations.Add(new RequestObservation(requests, messages.Count, activeCount, usage?.InputTokens,
                usage?.OutputTokens, usage?.PromptCacheHitTokens, usage?.PromptCacheMissTokens,
                System.Diagnostics.Stopwatch.GetElapsedTime(sent).TotalMilliseconds, activeResults));
            hits += usage?.PromptCacheHitTokens;
            misses += usage?.PromptCacheMissTokens;
            lastContext = (long)(usage?.InputTokens ?? 0) + (usage?.OutputTokens ?? 0);
        }

        AgentExecutionResult Result(AgentExecutionStatus status, ChatMessage? finalMessage,
            IReadOnlyList<AgentStep> history, int input, int output, string? error)
        {
            var result = AgentExecutor.Result(status, finalMessage, history, input, output, error);
            result = result with
            {
                Requests = observations.ToArray(),
                VerificationPrompts = prompts,
                ModelRequests = requests, ToolInvocations = invocations, ToolMilliseconds = toolMs,
                LoopMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds
            };
            return result.Usage is { } usage
                ? result with { Usage = usage with { PromptCacheHitTokens = hits, PromptCacheMissTokens = misses } }
                : result;
        }

        using var loopTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (options.Timeout > TimeSpan.Zero)
        {
            loopTimeout.CancelAfter(options.Timeout);
        }

        try
        {
            for (var stepIndex = 0; stepIndex < Math.Max(1, options.MaxSteps); stepIndex++)
            {
                ChatResponse response;
                bool verificationTurn = false;
                var turnTools = offeredTools;
                try
                {
                    IReadOnlyList<ChatMessage> outbound = messages;
                    if (options.EnforceToolAllowlist && options.MaxTotalTokens is int limit && limit > 0)
                    {
                        outbound = ProjectToolHistory(messages, steps, offeredTools, out var repeatedInspection, out var verified, ledger);
                        long remaining = limit - (long)totalInputTokens - totalOutputTokens;
                        verificationTurn = options.ReserveVerificationTurn && offeredTools.Length > 0 && (remaining * 4 <= limit
                            || (ledger && (stepIndex + 1 == options.MaxSteps
                                || lastContext + 8192 >= options.LedgerWindowTokens.GetValueOrDefault())));
                        if (verificationTurn)
                        {
                            outbound = [.. outbound, ChatMessage.User(
                                "This is the final answer turn. Tools are closed. If the entire requested behavior, including every "
                                + "acceptance scenario, is implemented and automated tests are written and ready for independent "
                                + "build and verification, reply exactly READY_FOR_VERIFICATION. A compiling partial slice or "
                                + "placeholder is incomplete, even if its tests pass. This does not claim checks passed. "
                                + "If work is missing, reply INCOMPLETE and describe the gap.")];
                        }
                        else if (options.ReserveVerificationTurn && repeatedInspection && offeredTools.Any(t => t.IsEdit))
                        {
                            // A repeated inspection batch requires a decision. Reading another range
                            // is progress, and a correction restores the original tool set.
                            turnTools = offeredTools.Where(t => t.IsEdit || (!verified && t.IsVerification)).ToArray();
                            outbound = [.. outbound, ChatMessage.User(verified
                                ? "Inspection limit reached for this revision. Apply the needed fixes using exact edits now. "
                                  + "If verification passed and ALL requested behavior is complete, report that result without tools. "
                                  + "A green intermediate check is not completion; if any requirement remains, make the necessary edit. "
                                  + "If blocked, explain what remains."
                                : "Inspection limit reached. Write the necessary changes or run verification now. "
                                  + "Inspect again after new evidence.")];
                        }
                        else if (remaining * 3 <= limit && offeredTools.Length > 0)
                        {
                            // Transient feedback only. Replaying this on later turns would report stale usage.
                            outbound = [.. outbound, ChatMessage.User(
                                $"Runtime budget: {remaining} of {limit} tokens remaining, including repeated input. "
                                + "Do not repeat inspections. If edits are complete, send your final answer now without tools. "
                                + "Report unresolved work and unverified checks honestly. Otherwise perform only necessary corrections.")];
                        }
                    }
                    if (ledger)
                    {
                        // Commit policy feedback and tool-set transitions once, before sending.
                        // ChatRequest snapshots the list. No adapter-only suffix may move between turns.
                        var current = verificationTurn ? Array.Empty<ToolDefinition>() : turnTools;
                        if (current.Length > 0 && current.All(t => t.Name.StartsWith("factory.tool.", StringComparison.Ordinal))
                            && (previousTools is null || !current.SequenceEqual(previousTools)))
                        {
                            var names = current.Select(t => t.Name["factory.tool.".Length..].Replace('-', '_'));
                            messages.Add(ChatMessage.User("Current tools (exact function names): " + string.Join(", ", names)
                                + ". Use only currently offered functions. Historical names are not permissions."));
                        }
                        previousTools = current;
                        if (!ReferenceEquals(outbound, messages)) messages.Add(outbound[^1]);
                        outbound = messages;
                    }
                    // Change only the active request. All permission, budget and verification decisions above
                    // use the immutable session ledger. Never split a tool batch.
                    var projected = ledger && options.Treatment != HistoryTreatment.Immutable;
                    if (projected)
                        outbound = ProjectToolHistory(messages, steps, offeredTools, out _, out _, false, options.Treatment);
                    activeCount = outbound.Count;
                    activeResults = outbound.Count(m => m.Role == ChatRole.Tool);
                    sent = System.Diagnostics.Stopwatch.GetTimestamp();
                    requests++;
                    response = await _chatModel.CompleteAsync(
                        new ChatRequest(request.ModelId, outbound, verificationTurn ? [] : turnTools) { AppendOnlyHistory = ledger && !projected },
                        context,
                        loopTimeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return Result(AgentExecutionStatus.TimedOut, null, steps, totalInputTokens, totalOutputTokens,
                        $"Agent loop exceeded {options.Timeout.TotalSeconds:0.###}s.");
                }
                catch (MalformedToolBatchException ex) when (allowedTools is { Count: > 0 })
                {
                    // Parsing rejected the entire turn before invocation. Never repair or replay
                    // partial arguments. A replacement consumes the normal loop and usage budgets.
                    Observe(ex.Usage);
                    totalInputTokens += ex.Usage.InputTokens;
                    totalOutputTokens += ex.Usage.OutputTokens;
                    if (options.MaxTotalTokens is > 0 && (long)totalInputTokens + totalOutputTokens >= options.MaxTotalTokens.Value)
                        return Result(AgentExecutionStatus.TokenBudgetExhausted, null, steps, totalInputTokens, totalOutputTokens,
                            "Token budget exhausted on malformed tool batch.");
                    if (++consecutiveFailures >= Math.Max(1, options.MaxConsecutiveToolFailures))
                        return Result(AgentExecutionStatus.ToolFailureLimitReached, null, steps, totalInputTokens, totalOutputTokens,
                            "Tool failure limit reached on malformed tool batch.");

                    messages.Add(ChatMessage.User("The last tool batch had invalid JSON arguments. No calls in that batch ran. "
                        + "Resend smaller calls, one at a time, with complete JSON and escaped strings. Do not repeat prior successful operations."));
                    continue;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    return Result(AgentExecutionStatus.Failed, null, steps, totalInputTokens, totalOutputTokens,
                        $"model-error: {ex.GetType().Name}: {ex.Message}");
                }

                Observe(response.Usage);
                totalInputTokens += response.Usage?.InputTokens ?? 0;
                totalOutputTokens += response.Usage?.OutputTokens ?? 0;
                if (ledger && lastContext > options.LedgerWindowTokens.GetValueOrDefault())
                    return Result(AgentExecutionStatus.TokenBudgetExhausted, null, steps, totalInputTokens, totalOutputTokens,
                        "Provider context window exceeded.");

                if (options.EnforceToolAllowlist && options.MaxTotalTokens is > 0
                    && (long)totalInputTokens + totalOutputTokens >= options.MaxTotalTokens.Value)
                {
                    steps.Add(new AgentStep(stepIndex, response.Message, Array.Empty<ToolResult>()));
                    return Result(AgentExecutionStatus.TokenBudgetExhausted, null, steps, totalInputTokens, totalOutputTokens,
                        $"Token budget ({options.MaxTotalTokens.Value}) exhausted.");
                }

                var toolCalls = response.Message.ToolCalls;
                // A declaration alone cannot turn a rejected tool batch into success.
                if (awaitingSelection && (verificationTurn || toolCalls.Count == 0 ||
                    toolCalls.Any(call => !Array.Exists(turnTools, t => t.Name == call.Name))))
                {
                    steps.Add(new AgentStep(stepIndex, response.Message, Array.Empty<ToolResult>()));
                    return Result(AgentExecutionStatus.Failed, null, steps, totalInputTokens, totalOutputTokens,
                        "tool-not-offered");
                }
                awaitingSelection = false;
                if (verificationTurn && (toolCalls.Count != 0 ||
                    !string.Equals(response.Message.Content.Trim(), "READY_FOR_VERIFICATION", StringComparison.Ordinal)))
                {
                    steps.Add(new AgentStep(stepIndex, response.Message, Array.Empty<ToolResult>()));
                    return Result(AgentExecutionStatus.Failed, null, steps, totalInputTokens, totalOutputTokens,
                        toolCalls.Count == 0 ? "verification-not-ready" : "tool-not-offered");
                }
                if (toolCalls.Count == 0)
                {
                    steps.Add(new AgentStep(stepIndex, response.Message, Array.Empty<ToolResult>()));
                    return Result(AgentExecutionStatus.Completed, response.Message, steps, totalInputTokens, totalOutputTokens, error: null);
                }

                // Validate the entire turn before any tool side effect, including mixed batches.
                if (allowedTools is not null && toolCalls.Any(call => !allowedTools.Contains(call.Name)))
                {
                    steps.Add(new AgentStep(stepIndex, response.Message, Array.Empty<ToolResult>()));
                    // Reject atomically, including mixed batches. Only a fresh, fully valid tool
                    // turn can resume. The rejected names, arguments and call IDs stay off the wire.
                    if (options.AllowToolReselection && !reselectionUsed && options.MaxTotalTokens is > 0
                        && turnTools.Any(t => t.IsEdit)
                        && stepIndex + (options.ReserveVerificationTurn ? 2 : 1) < options.MaxSteps
                        && ++consecutiveFailures < options.MaxConsecutiveToolFailures)
                    {
                        reselectionUsed = awaitingSelection = true;
                        previousTools = null;
                        messages.Add(ChatMessage.User("The entire batch was rejected because a function was unavailable. "
                            + "Nothing in that batch ran. Choose a fresh action using only a function offered on this turn. "
                            + "Do not repeat earlier successful actions. Do not use aliases, shell commands or external tools."));
                        continue;
                    }
                    return Result(AgentExecutionStatus.Failed, null, steps, totalInputTokens, totalOutputTokens,
                        "tool-not-offered");
                }

                if (turnTools != offeredTools && toolCalls.Any(call => !Array.Exists(turnTools, t => t.Name == call.Name)))
                {
                    // All calls were in the original profile, but this turn is restricted.
                    // Reject the whole batch without side effects. Keep usage and attempted calls
                    // as evidence, never replay unmatched tool calls in the provider transcript.
                    steps.Add(new AgentStep(stepIndex, response.Message, Array.Empty<ToolResult>()));
                    if (++consecutiveFailures >= Math.Max(1, options.MaxConsecutiveToolFailures))
                        return Result(AgentExecutionStatus.ToolFailureLimitReached, null, steps, totalInputTokens, totalOutputTokens,
                            "Tool failure limit reached on closed inspections.");
                    messages.Add(ChatMessage.User("Rejected the entire batch: no calls ran. Inspection is closed. "
                        + "Only the currently listed tools are available. Send a correction using those tools alone."));
                    continue;
                }

                messages.Add(response.Message);
                var toolResults = new List<ToolResult>(toolCalls.Count);
                foreach (var call in toolCalls)
                {
                    invocations++;
                    var toolStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    var toolResult = await _toolInvoker.InvokeAsync(call, context, loopTimeout.Token);
                    toolMs += System.Diagnostics.Stopwatch.GetElapsedTime(toolStart).TotalMilliseconds;
                    var definition = Array.Find(offeredTools, t => t.Name == call.Name);
                    if (definition?.IsVerification == true && !toolResult.IsError)
                    {
                        editAttempts = failedEdits = 0;
                        prompted = false;
                    }
                    else if (definition?.IsEdit == true)
                    {
                        editAttempts++;
                        if (toolResult.IsError) failedEdits++;
                    }
                    toolResults.Add(toolResult);
                    messages.Add(ChatMessage.Tool(call.Id, toolResult.Content, toolResult.IsError));

                    if (toolResult.IsError)
                    {
                        consecutiveFailures++;
                    }
                    else
                    {
                        consecutiveFailures = 0;
                    }

                    if (consecutiveFailures >= Math.Max(1, options.MaxConsecutiveToolFailures))
                    {
                        steps.Add(new AgentStep(stepIndex, response.Message, toolResults));
                        return Result(
                            AgentExecutionStatus.ToolFailureLimitReached,
                            null,
                            steps,
                            totalInputTokens, totalOutputTokens,
                            $"Tool failure limit ({options.MaxConsecutiveToolFailures}) reached.");
                    }
                }

                steps.Add(new AgentStep(stepIndex, response.Message, toolResults));
                // Append once per unchecked stretch. Never close a tool or end a session
                // merely because an exploratory change touched several files.
                if (ledger && options.ReserveVerificationTurn && options.EnforceToolAllowlist
                    && !prompted && editAttempts >= 8 && stepIndex + 2 < options.MaxSteps
                    && offeredTools.Any(t => t.IsVerification))
                {
                    messages.Add(ChatMessage.User(failedEdits >= 2
                        ? "Several edits failed in this batch. Refresh the exact target, check one interface assumption and verify before expanding the patch."
                        : "Eight or more edit attempts since the last check. Verify the smallest working change now and compare remaining failures before continuing."));
                    prompted = true;
                    prompts++;
                }

                if (options.MaxTotalTokens is > 0 && (totalInputTokens + totalOutputTokens) >= options.MaxTotalTokens.Value)
                {
                    return Result(AgentExecutionStatus.TokenBudgetExhausted, null, steps, totalInputTokens, totalOutputTokens,
                        $"Token budget ({options.MaxTotalTokens.Value}) exhausted.");
                }
            }

            return Result(AgentExecutionStatus.MaxStepsReached, null, steps, totalInputTokens, totalOutputTokens,
                $"Max steps ({options.MaxSteps}) reached without a final answer.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
    }

    // Only project the outbound context. Original messages, execution evidence and usage
    // accounting stay intact. Never split a provider call batch from its matching results.
    private static IReadOnlyList<ChatMessage> ProjectToolHistory(List<ChatMessage> messages, List<AgentStep> steps, ToolDefinition[] tools,
        out bool repeatedInspection, out bool verified, bool ledger,
        HistoryTreatment treatment = HistoryTreatment.Immutable)
    {
        repeatedInspection = false;
        var inspected = new HashSet<(string Tool, string Arguments)>();
        var inspectionCount = 0;
        verified = false;
        int replayCharacters = treatment switch
        {
            HistoryTreatment.Diagnostic => 0,
            HistoryTreatment.Hybrid => 24000,
            _ => 6000
        };
        const int maxInspectionsWithoutAction = 12;
        var batches = new List<(int Start, int Count, long Size)>();
        int lastVerification = -1;
        for (int i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var calls = message.ToolCalls;
            if (message.Role != ChatRole.Assistant || calls.Count == 0 || i + calls.Count >= messages.Count)
                continue;
            long size = message.Content.Length;
            int index = 0;
            for (; index < calls.Count; index++)
            {
                var reply = messages[i + 1 + index];
                if (reply.Role != ChatRole.Tool || reply.ToolCallId != calls[index].Id) break;
                size += (long)reply.Content.Length + calls[index].Arguments.GetRawText().Length;
            }
            if (index != calls.Count) continue;
            // The original invocation step (not model text or the projected tool message) carries
            // the actual tool error bit. A rejected patch must not erase the last compiler evidence.
            var observedStep = steps.Find(s => ReferenceEquals(s.AssistantMessage, message));
            for (int callIndex = 0; callIndex < calls.Count; callIndex++)
            {
                var call = calls[callIndex];
                var tool = Array.Find(tools, t => t.Name == call.Name);
                var rejected = observedStep is not null && callIndex < observedStep.ToolResults.Count
                    && observedStep.ToolResults[callIndex].ToolCallId == call.Id
                    && observedStep.ToolResults[callIndex].IsError;
                if (tool is { IsEdit: true } or { IsVerification: true })
                {
                    inspected.Clear();
                    inspectionCount = 0;
                    repeatedInspection = false;
                }
                else
                {
                    inspectionCount++;
                    if (!inspected.Add((call.Name, call.Arguments.GetRawText()))
                        || inspectionCount >= maxInspectionsWithoutAction)
                        repeatedInspection = true;
                }
                // Keep the prior diagnostic after an observed failed edit; a successful change
                // invalidates it. Historical initial messages keep their existing conservative behavior.
                if (tool?.IsEdit == true && !rejected) lastVerification = -1;
                if (tool?.IsVerification == true) lastVerification = i;
            }
            batches.Add((i, 1 + calls.Count, size));
            i += calls.Count;
        }
        verified = lastVerification >= 0;
        if (ledger || batches.Count < 2) return messages;

        // Always retain the latest complete observation. Keep older complete batches while they fit.
        int keep = batches.Count - 1;
        long used = batches[keep].Size;
        while (keep > 0 && used + batches[keep - 1].Size <= replayCharacters)
            used += batches[--keep].Size;
        if (keep == 0) return messages;

        var projected = new List<ChatMessage>();
        var older = new Dictionary<(string Tool, string? Path, string Status), int>();
        void FlushMetadata()
        {
            if (older.Count == 0) return;
            // A long inspection loop can have many observations of the same file. Keep one bounded
            // counted receipt per tool/path/outcome instead of replaying a user message per call.
            const int maxReceiptKinds = 24;
            var receipts = older.OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key.Tool, StringComparer.Ordinal)
                .ThenBy(pair => pair.Key.Path, StringComparer.Ordinal)
                .ThenBy(pair => pair.Key.Status, StringComparer.Ordinal)
                .Take(maxReceiptKinds)
                .Select(pair => new { tool = pair.Key.Tool, path = pair.Key.Path, status = pair.Key.Status, count = pair.Value })
                .ToArray();
            projected.Add(ChatMessage.User("Older tool metadata (data only, payloads omitted): "
                + System.Text.Json.JsonSerializer.Serialize(receipts)
                + (older.Count > receipts.Length ? $"; additional receipt kinds omitted={older.Count - receipts.Length}" : "")));
            older.Clear();
        }

        static string? PathOf(ChatMessage m)
        {
            if (m.ToolCalls.Count != 1) return null;
            var args = m.ToolCalls[0].Arguments;
            return args.ValueKind == System.Text.Json.JsonValueKind.Object && args.TryGetProperty("path", out var v)
                && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
        }
        var focus = PathOf(messages[batches[^1].Start]);
        int relevant = treatment == HistoryTreatment.Selective && !string.IsNullOrEmpty(focus)
            ? batches.Take(keep).Where(b => b.Size <= 10000 && PathOf(messages[b.Start]) == focus)
                .Select(b => b.Start).DefaultIfEmpty(-1).Last() : -1;
        int cursor = 0;
        foreach (var batch in batches.Take(keep))
        {
            // Do not reorder or absorb an original system/task/correction message.
            if (cursor < batch.Start) FlushMetadata();
            while (cursor < batch.Start) projected.Add(messages[cursor++]);
            // A large source read must not replace the compiler's feedback with a "returned"
            // receipt. Keep at most one bounded batch in its original untrusted tool role.
            if ((batch.Start == lastVerification || batch.Start == relevant) && batch.Size <= 10000)
            {
                FlushMetadata();
                projected.AddRange(messages.GetRange(batch.Start, batch.Count));
                cursor += batch.Count;
                continue;
            }
            var assistant = messages[batch.Start];
            var step = steps.Find(s => ReferenceEquals(s.AssistantMessage, assistant));
            for (int index = 0; index < assistant.ToolCalls.Count; index++)
            {
                var call = assistant.ToolCalls[index];
                var args = call.Arguments;
                var path = args.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    args.TryGetProperty("path", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.String
                    ? p.GetString() : null;
                var status = step is null ? "historical" : step.ToolResults[index].IsError ? "error" : "returned";
                if (path is { Length: > 160 } || path?.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('/' or '.' or '-' or '_')) == true)
                    path = null;
                var toolName = call.Name.Length <= 160 && call.Name.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '/' or '.' or '-' or '_')
                    ? call.Name : "omitted-name";
                // Projected receipts are prose, so provider tool-call mapping never sees them.
                // Keep canonical IDs in the trace only, not as competing function names.
                if (toolName.StartsWith("factory.tool.", StringComparison.Ordinal))
                    toolName = toolName["factory.tool.".Length..].Replace('-', '_');
                var key = (toolName, path, status);
                older[key] = older.TryGetValue(key, out int count) ? count + 1 : 1;
            }
            cursor += batch.Count;
        }
        FlushMetadata();
        while (cursor < messages.Count) projected.Add(messages[cursor++]);
        if (lastVerification >= 0 && lastVerification < batches[^2].Start)
            projected.Add(ChatMessage.User("No successful edit observed since the last verification. If it failed, apply a targeted correction "
                + "before running it again. If it passed and all requested behavior is complete, report the result now. "
                + "If required behavior is missing, continue implementation rather than declaring readiness. Do not repeat inspections."));
        return projected;
    }

    private static AgentExecutionResult Result(
        AgentExecutionStatus status,
        ChatMessage? finalMessage,
        IReadOnlyList<AgentStep> steps,
        int inputTokens,
        int outputTokens,
        string? error)
        => new(
            status,
            finalMessage,
            steps.ToArray(),
            (inputTokens + outputTokens) > 0 ? new ModelProviderUsage(inputTokens, outputTokens) : null,
            error);
    public async IAsyncEnumerable<AgentStreamEvent> ExecuteStreamingAsync(
        AgentExecutionRequest request,
        CapabilityContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(context);

        var options = request.Options;
        var offeredTools = request.Tools.ToArray();
        var allowedTools = options.EnforceToolAllowlist
            ? offeredTools.Select(static tool => tool.Name).ToHashSet(StringComparer.Ordinal)
            : null;
        var messages = new List<ChatMessage>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(ChatMessage.System(request.SystemPrompt));
        }

        messages.AddRange(request.InitialMessages);
        messages.Add(ChatMessage.User(request.Task));

        var steps = new List<AgentStep>();
        var totalInputTokens = 0;
        var totalOutputTokens = 0;
        var consecutiveFailures = 0;

        using var loopTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (options.Timeout > TimeSpan.Zero)
        {
            loopTimeout.CancelAfter(options.Timeout);
        }

        for (var stepIndex = 0; stepIndex < Math.Max(1, options.MaxSteps); stepIndex++)
        {
            var content = new System.Text.StringBuilder();
            var toolCalls = new List<ToolCall>();
            var modelFailed = false;
            string? modelFailure = null;

            IAsyncEnumerator<StreamingChunk> enumerator;
            try
            {
                enumerator = _chatModel.StreamAsync(
                    new ChatRequest(request.ModelId, messages, offeredTools),
                    context,
                    loopTimeout.Token).GetAsyncEnumerator(loopTimeout.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                modelFailed = true;
                modelFailure = $"model-error: {ex.GetType().Name}: {ex.Message}";
                enumerator = EmptyChunks().GetAsyncEnumerator(loopTimeout.Token);
            }

            var streamTimedOut = false;
            if (modelFailure is null)
            {
                try
                {
                    while (true)
                    {
                        StreamingChunk chunk;
                        try
                        {
                            if (!await enumerator.MoveNextAsync())
                            {
                                break;
                            }

                            chunk = enumerator.Current;
                        }
                        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                        {
                            streamTimedOut = true;
                            break;
                        }
                        catch (Exception ex)
                        {
                            modelFailed = true;
                            modelFailure = $"model-error: {ex.GetType().Name}: {ex.Message}";
                            break;
                        }

                        if (!string.IsNullOrEmpty(chunk.Delta))
                        {
                            content.Append(chunk.Delta);
                            yield return new AgentStreamEvent(AgentStreamEventKind.Delta, chunk.Delta);
                        }

                        if (chunk.ToolCall is not null)
                        {
                            toolCalls.Add(chunk.ToolCall);
                            yield return new AgentStreamEvent(AgentStreamEventKind.ToolCall, ToolCall: chunk.ToolCall);
                        }

                        totalInputTokens += chunk.Usage?.InputTokens ?? 0;
                        totalOutputTokens += chunk.Usage?.OutputTokens ?? 0;
                    }
                }
                finally
                {
                    await enumerator.DisposeAsync();
                }
            }

            if (streamTimedOut)
            {
                yield return new AgentStreamEvent(
                    AgentStreamEventKind.Failed,
                    Content: "stream-timeout",
                    Result: Result(
                        AgentExecutionStatus.TimedOut,
                        null,
                        steps,
                        totalInputTokens, totalOutputTokens,
                        $"Agent stream exceeded {options.Timeout.TotalSeconds:0.###}s."));
                yield break;
            }

            if (modelFailed)
            {
                yield return new AgentStreamEvent(
                    AgentStreamEventKind.Failed,
                    Content: modelFailure ?? "model-error",
                    Result: Result(AgentExecutionStatus.Failed, null, steps, totalInputTokens, totalOutputTokens, modelFailure));
                yield break;
            }

            var assistantMessage = ChatMessage.Assistant(content.ToString(), toolCalls);
            messages.Add(assistantMessage);

            if (toolCalls.Count == 0)
            {
                steps.Add(new AgentStep(stepIndex, assistantMessage, Array.Empty<ToolResult>()));
                yield return new AgentStreamEvent(
                    AgentStreamEventKind.Completed,
                    assistantMessage.Content,
                    Result: Result(AgentExecutionStatus.Completed, assistantMessage, steps, totalInputTokens, totalOutputTokens, error: null));
                yield break;
            }

            if (allowedTools is not null && toolCalls.Any(call => !allowedTools.Contains(call.Name)))
            {
                steps.Add(new AgentStep(stepIndex, assistantMessage, Array.Empty<ToolResult>()));
                yield return new AgentStreamEvent(
                    AgentStreamEventKind.Failed, Content: "tool-not-offered",
                    Result: Result(AgentExecutionStatus.Failed, null, steps, totalInputTokens, totalOutputTokens,
                        "tool-not-offered"));
                yield break;
            }

            var toolResults = new List<ToolResult>(toolCalls.Count);
            foreach (var call in toolCalls)
            {
                var toolResult = await _toolInvoker.InvokeAsync(call, context, loopTimeout.Token);
                toolResults.Add(toolResult);
                messages.Add(ChatMessage.Tool(call.Id, toolResult.Content, toolResult.IsError));
                consecutiveFailures = toolResult.IsError ? consecutiveFailures + 1 : 0;

                yield return new AgentStreamEvent(AgentStreamEventKind.ToolResult, ToolResult: toolResult);

                if (consecutiveFailures >= Math.Max(1, options.MaxConsecutiveToolFailures))
                {
                    steps.Add(new AgentStep(stepIndex, assistantMessage, toolResults));
                    yield return new AgentStreamEvent(
                        AgentStreamEventKind.Failed,
                        Content: "tool-failure-limit",
                        Result: Result(
                            AgentExecutionStatus.ToolFailureLimitReached,
                            null,
                            steps,
                            totalInputTokens, totalOutputTokens,
                            $"Tool failure limit ({options.MaxConsecutiveToolFailures}) reached."));
                    yield break;
                }
            }

            steps.Add(new AgentStep(stepIndex, assistantMessage, toolResults));

            if (options.MaxTotalTokens is > 0 && (totalInputTokens + totalOutputTokens) >= options.MaxTotalTokens.Value)
            {
                yield return new AgentStreamEvent(
                    AgentStreamEventKind.Failed,
                    Content: "token-budget",
                    Result: Result(
                        AgentExecutionStatus.TokenBudgetExhausted,
                        null,
                        steps,
                        totalInputTokens, totalOutputTokens,
                        $"Token budget ({options.MaxTotalTokens.Value}) exhausted."));
                yield break;
            }
        }

        yield return new AgentStreamEvent(
            AgentStreamEventKind.Failed,
            Content: "max-steps",
            Result: Result(
                AgentExecutionStatus.MaxStepsReached,
                null,
                steps,
                totalInputTokens, totalOutputTokens,
                $"Max steps ({options.MaxSteps}) reached without a final answer."));
    }

    private static async IAsyncEnumerable<StreamingChunk> EmptyChunks()
    {
        await Task.CompletedTask;
        yield break;
    }
}
internal sealed class MalformedToolBatchException(ModelProviderUsage usage)
    : InvalidOperationException("Model response included malformed tool-call arguments.")
{
    public ModelProviderUsage Usage { get; } = usage;
}
