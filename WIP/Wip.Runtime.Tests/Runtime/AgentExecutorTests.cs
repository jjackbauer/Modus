using System.Text.Json;
using Wip.Abstractions.Agents;
using Wip.Abstractions.Capabilities;
using Wip.Abstractions.Chat;
using Wip.Abstractions.Identifiers;
using Wip.Abstractions.Tools;
using Wip.Runtime.Runtime;
using Xunit;

namespace Wip.Runtime.Tests.Runtime;

public sealed class AgentExecutorTests
{
    [Theory]
    [InlineData(HistoryTreatment.Immutable, 3)]
    [InlineData(HistoryTreatment.Diagnostic, 1)]
    [InlineData(HistoryTreatment.Selective, 2)]
    [InlineData(HistoryTreatment.Hybrid, 3)]
    public async Task ExecuteAsync_GivenLongObservations_KeepsLedgerAndProjectsWholeBatches(HistoryTreatment policy, int kept)
    {
        var tool = new ToolDefinition("factory.tool.read-file", "read", JsonSerializer.SerializeToElement(new { }));
        var options = new AgentLoopOptions { LedgerWindowTokens = 100000, MaxSteps = 8, MaxTotalTokens = 100000,
            EnforceToolAllowlist = true, Treatment = policy };
        var request = new AgentExecutionRequest(new("session-test"), "work", "model", tools:[tool], options:options);
        var model = new ScriptedChatModel(Enumerable.Range(0,3).Select(i =>
            Response(Assistant("",[CreateToolCall("r"+i,tool.Name,new { path = i==1 ? "b.rs" : "a.rs", line=i })]),
                new ModelProviderUsage(100+i,4))).Append(Response(Assistant("done"),new ModelProviderUsage(103,5))).ToArray());
        var result = await new AgentExecutor(model,new RecordingToolInvoker(length:7000)).ExecuteAsync(request, CreateContext(), CancellationToken.None);
        Assert.True(result.Succeeded);
        Assert.Equal(4,result.Steps.Count);
        Assert.Equal(406,result.Usage!.InputTokens);
        Assert.Equal(4,result.Requests!.Count);
        Assert.Equal(kept,result.Requests!.Last().ToolResults);
        Assert.Equal(kept,model.Requests.Last().Messages.Sum(m=>m.ToolCalls.Count));
        Assert.All(result.Requests!,x=>Assert.True(x.Milliseconds>=0));
    }

    [Theory]
    [InlineData(7, 0)]
    [InlineData(8, 1)]
    [InlineData(12, 1)]
    public async Task ExecuteAsync_GivenUncheckedEdits_AppendsAdviceWithoutClosingTools(int count, int expected)
    {
        var schema = JsonSerializer.SerializeToElement(new { });
        var tools = new ToolDefinition[] {
            new("factory.tool.edit", "edit", schema) { IsEdit = true },
            new("factory.tool.verify", "verify", schema) { IsVerification = true }
        };
        var options = new AgentLoopOptions { LedgerWindowTokens = 100000, MaxSteps = 20,
            MaxTotalTokens = 100000, EnforceToolAllowlist = true, ReserveVerificationTurn = true };
        var request = new AgentExecutionRequest(new("session-test"), "work", "model", tools:tools, options:options);
        var responses = Enumerable.Range(0,count)
            .Select(i => Response(Assistant("",[CreateToolCall("edit-" + i, tools[0].Name,new { })])))
            .Append(Response(Assistant("done"))).ToArray();
        var model = new ScriptedChatModel(responses);
        var result = await new AgentExecutor(model,new RecordingToolInvoker())
            .ExecuteAsync(request, CreateContext(), CancellationToken.None);
        Assert.Equal(expected,result.VerificationPrompts);
        Assert.Equal(count,result.ToolInvocations);
        Assert.Equal(expected,model.Requests.Last().Messages.Count(m => m.Content.Contains("edit attempts since",StringComparison.Ordinal)));
    }

    [Fact]
    public async Task ExecuteAsync_GivenImmediateFinalAnswer_ExpectedCompletedWithOneStep()
    {
        var model = new ScriptedChatModel(Response(Assistant("done")));
        var executor = new AgentExecutor(model, new RecordingToolInvoker());
        var request = CreateRequest();

        var result = await executor.ExecuteAsync(request, CreateContext(), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Single(result.Steps);
        Assert.Equal("done", result.FinalMessage!.Content);
        Assert.Equal(1, model.CallCount);
    }

    [Fact]
    public async Task ExecuteAsync_GivenToolCallThenFinalAnswer_ExpectedObservationIsFedBack()
    {
        var toolCall = CreateToolCall("call-1", "tool.echo", new { text = "hi" });
        var model = new ScriptedChatModel(
            Response(Assistant(string.Empty, [toolCall])),
            Response(Assistant("final")));
        var invoker = new RecordingToolInvoker(ToolResult.Success("call-1", "echo:hi"));
        var executor = new AgentExecutor(model, invoker);

        var result = await executor.ExecuteAsync(CreateRequest(), CreateContext(), CancellationToken.None);

        Assert.True(result.Succeeded);
        Assert.Equal(2, result.Steps.Count);
        Assert.Equal(1, invoker.CallCount);
        Assert.Equal(2, result.ModelRequests);
        Assert.Equal(1, result.ToolInvocations);
        Assert.True(result.ToolMilliseconds >= 0 && result.LoopMilliseconds >= result.ToolMilliseconds);
        var secondRequest = model.Requests[1];
        Assert.Contains(secondRequest.Messages, static message => message.Role == ChatRole.Tool && message.ToolCallId == "call-1");
    }

    [Fact]
    public async Task ExecuteAsync_GivenAlwaysToolCalls_ExpectedMaxStepsStop()
    {
        var call = CreateToolCall("call-1", "tool.echo", new { text = "x" });
        var model = new RepeatingChatModel(Response(Assistant(string.Empty, [call])));
        var executor = new AgentExecutor(model, new RecordingToolInvoker(ToolResult.Success("call-1", "ok")));
        var request = CreateRequest(options: new AgentLoopOptions { MaxSteps = 2 });

        var result = await executor.ExecuteAsync(request, CreateContext(), CancellationToken.None);

        Assert.Equal(AgentExecutionStatus.MaxStepsReached, result.Status);
        Assert.Equal(2, model.CallCount);
    }

    [Fact]
    public async Task ExecuteAsync_GivenRepeatedToolFailures_ExpectedToolFailureLimit()
    {
        var call = CreateToolCall("call-1", "tool.echo", new { text = "x" });
        var model = new RepeatingChatModel(Response(Assistant(string.Empty, [call])));
        var executor = new AgentExecutor(model, new RecordingToolInvoker(ToolResult.Error("call-1", "boom")));
        var request = CreateRequest(options: new AgentLoopOptions { MaxSteps = 5, MaxConsecutiveToolFailures = 2 });

        var result = await executor.ExecuteAsync(request, CreateContext(), CancellationToken.None);

        Assert.Equal(AgentExecutionStatus.ToolFailureLimitReached, result.Status);
    }

    [Fact]
    public async Task ExecuteAsync_GivenTokenBudget_ExpectedTokenStop()
    {
        var call = CreateToolCall("call-1", "tool.echo", new { text = "x" });
        var model = new RepeatingChatModel(
            Response(Assistant(string.Empty, [call]), new ModelProviderUsage(10, 10)));
        var executor = new AgentExecutor(model, new RecordingToolInvoker(ToolResult.Success("call-1", "ok")));
        var request = CreateRequest(options: new AgentLoopOptions { MaxSteps = 3, MaxTotalTokens = 15 });

        var result = await executor.ExecuteAsync(request, CreateContext(), CancellationToken.None);

        Assert.Equal(AgentExecutionStatus.TokenBudgetExhausted, result.Status);
    }

    [Fact]
    public async Task ExecuteAsync_GivenModelError_ExpectedFailedResult()
    {
        var executor = new AgentExecutor(new ThrowingChatModel(), new RecordingToolInvoker());

        var result = await executor.ExecuteAsync(CreateRequest(), CreateContext(), CancellationToken.None);

        Assert.Equal(AgentExecutionStatus.Failed, result.Status);
        Assert.Equal(1, result.ModelRequests);
        Assert.Equal(0, result.ToolInvocations);
        Assert.Contains("model-error", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecuteAsync_GivenCallerCancellation_ExpectedOperationCanceled()
    {
        var model = new CancellingChatModel();
        var executor = new AgentExecutor(model, new RecordingToolInvoker());
        using var cancellation = new CancellationTokenSource();

        var execution = executor.ExecuteAsync(CreateRequest(), CreateContext(), cancellation.Token).AsTask();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await execution);
    }

    private static AgentExecutionRequest CreateRequest(AgentLoopOptions? options = null)
        => new(
            new SessionId("session-agent-executor"),
            "answer the question",
            modelId: "model.test",
            systemPrompt: "system",
            options: options);

    private static CapabilityContext CreateContext()
        => new(new SessionId("session-agent-executor"), WorktreePath: Path.GetTempPath());

    private static ChatMessage Assistant(
        string content,
        IReadOnlyList<ToolCall>? toolCalls = null,
        ModelProviderUsage? usage = null)
        => ChatMessage.Assistant(content, toolCalls);

    private static ToolCall CreateToolCall(string id, string name, object arguments)
        => new(id, name, JsonSerializer.SerializeToElement(arguments));

    private sealed class ScriptedChatModel(params ChatResponse[] responses) : IChatModel
    {
        public int CallCount { get; private set; }

        public List<ChatRequest> Requests { get; } = [];

        public ValueTask<ChatResponse> CompleteAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
        {
            Requests.Add(request);
            var response = responses[Math.Min(CallCount, responses.Length - 1)];
            CallCount++;
            return ValueTask.FromResult(response);
        }

        public IAsyncEnumerable<StreamingChunk> StreamAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class RepeatingChatModel(ChatResponse response) : IChatModel
    {
        public int CallCount { get; private set; }

        public ValueTask<ChatResponse> CompleteAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return ValueTask.FromResult(response);
        }

        public IAsyncEnumerable<StreamingChunk> StreamAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class ThrowingChatModel : IChatModel
    {
        public ValueTask<ChatResponse> CompleteAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("provider down");

        public IAsyncEnumerable<StreamingChunk> StreamAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class CancellingChatModel : IChatModel
    {
        public async ValueTask<ChatResponse> CompleteAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new ChatResponse(ChatMessage.Assistant("late"), "model.test", "test");
        }

        public IAsyncEnumerable<StreamingChunk> StreamAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();
    }

    private sealed class RecordingToolInvoker(ToolResult? result = null, int length = 0) : IToolInvoker
    {
        public int CallCount { get; private set; }

        public ValueTask<ToolResult> InvokeAsync(
            ToolCall call,
            CapabilityContext context,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return ValueTask.FromResult(result ?? ToolResult.Success(call.Id, length==0 ? "ok" : new string('a',length)));
        }
    }

    private static ChatResponse Response(ChatMessage message, ModelProviderUsage? usage = null)
        => new(message, "model.test", "test", usage);
}