using Wip.Abstractions.Capabilities;
using Wip.Abstractions.Chat;
using Wip.Abstractions.Identifiers;

namespace Wip.Abstractions.Agents;

public enum HistoryTreatment { Immutable, Diagnostic, Selective, Hybrid }

public sealed record RequestObservation(int Ordinal, int LedgerMessages, int ActiveMessages,
    int? Input, int? Output, int? CacheHit, int? CacheMiss, double Milliseconds, int ToolResults);

public sealed record AgentLoopOptions
{
    public int MaxSteps { get; init; } = 8;

    /// <summary>Opt into append-only request history with a separate per-call context window.</summary>
    public HistoryTreatment Treatment { get; init; } = HistoryTreatment.Immutable;
    public int? LedgerWindowTokens { get; init; }

    public int? MaxTotalTokens { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    public int MaxConsecutiveToolFailures { get; init; } = 3;

    /// <summary>Refuse a model turn requesting a tool not explicitly offered by this execution.
    /// Opt-in preserves legacy callers that rely on the registered tool catalog.</summary>
    public bool EnforceToolAllowlist { get; init; }

    /// <summary>Reserve a tool-free decision on readiness for independent verification
    /// in a metered, allowlisted, non-streaming execution.</summary>
    public bool ReserveVerificationTurn { get; init; }

    /// <summary>Allow one fresh generation after rejecting a whole unoffered batch in
    /// a metered non-streaming edit session. Never authorize or replay a rejected call.</summary>
    public bool AllowToolReselection { get; init; }
}

public sealed record AgentExecutionRequest
{
    public AgentExecutionRequest(
        SessionId sessionId,
        string task,
        string modelId,
        string? systemPrompt = null,
        IReadOnlyList<ToolDefinition>? tools = null,
        IReadOnlyList<ChatMessage>? initialMessages = null,
        AgentLoopOptions? options = null)
    {
        if (string.IsNullOrWhiteSpace(task))
            throw new ArgumentException("An agent task is required.", nameof(task));

        if (string.IsNullOrWhiteSpace(modelId))
            throw new ArgumentException("A model id is required.", nameof(modelId));

        SessionId = sessionId;
        Task = task;
        ModelId = modelId;
        SystemPrompt = systemPrompt;
        Tools = tools ?? Array.Empty<ToolDefinition>();
        InitialMessages = initialMessages ?? Array.Empty<ChatMessage>();
        Options = options ?? new AgentLoopOptions();
    }

    public SessionId SessionId { get; }

    public string Task { get; }

    public string ModelId { get; }

    public string? SystemPrompt { get; }

    public IReadOnlyList<ToolDefinition> Tools { get; }

    public IReadOnlyList<ChatMessage> InitialMessages { get; }

    public AgentLoopOptions Options { get; }
}

public enum AgentExecutionStatus
{
    Completed,
    MaxStepsReached,
    TokenBudgetExhausted,
    ToolFailureLimitReached,
    TimedOut,
    Failed,
}

public sealed record AgentStep(
    int Index,
    ChatMessage AssistantMessage,
    IReadOnlyList<ToolResult> ToolResults);

public sealed record AgentExecutionResult(
    AgentExecutionStatus Status,
    ChatMessage? FinalMessage,
    IReadOnlyList<AgentStep> Steps,
    ModelProviderUsage? Usage,
    string? Error)
{
    public bool Succeeded => Status == AgentExecutionStatus.Completed;
    public IReadOnlyList<RequestObservation>? Requests { get; init; }
    public int? ModelRequests { get; init; }
    public int? VerificationPrompts { get; init; }
    public int? ToolInvocations { get; init; }
    public double? ToolMilliseconds { get; init; }
    public double? LoopMilliseconds { get; init; }
}

/// <summary>
/// Provider-neutral agent loop (WP-3.3): model turn -> tool calls -> observations -> repeat until a
/// final answer or a budget/limit/cancellation stop.
/// </summary>
public interface IAgentExecutor
{
    ValueTask<AgentExecutionResult> ExecuteAsync(
        AgentExecutionRequest request,
        CapabilityContext context,
        CancellationToken cancellationToken);
}
