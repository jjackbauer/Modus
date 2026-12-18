using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wip.Abstractions.Agents;
using Wip.Abstractions.Capabilities;
using Wip.Abstractions.Chat;
using Wip.Abstractions.Identifiers;
using Wip.Abstractions.Sessions;
using Wip.Abstractions.Tools;
using Wip.Builder;
using Wip.Factory.Adaptation;
using Wip.Factory.Adaptation.Improvement;
using Wip.Factory.Contracts.Telemetry;
using Wip.Factory.Telemetry;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Contracts.Plugins;
using Wip.Factory.Contracts.Profiles;
using Wip.Factory.Wip.Fanout;
using Wip.Runtime.Runtime;
using Xunit;

namespace Wip.Factory.Agents.Tests;

public sealed class DispatcherTests : IDisposable
{

    [Fact]
    public void Dispatcher_GivenPassingCargoThenSuccessfulWrite_RecordsPendingRecheckOnlyForObservedCalls()
    {
        var method = typeof(FactoryAgentDispatcher).GetMethod("CountPendingCargoRechecks");
        Assert.NotNull(method);
        var verify = new ToolDefinition("factory.tool.run-command", "verify", JsonSerializer.SerializeToElement(new { })) { IsVerification = true };
        var edit = new ToolDefinition("factory.tool.write-file", "edit", JsonSerializer.SerializeToElement(new { })) { IsEdit = true };
        var inspect = new ToolDefinition("factory.tool.read-file", "inspect", JsonSerializer.SerializeToElement(new { }));
        const string passed = """{"subcommand":"test","exitCode":0,"terminatedByWallTime":false,"isolationApplied":true,"cargoTestOutcome":"passed"}""";
        var check = (verify, ToolResult.Success("check", passed));
        var write = (edit, ToolResult.Success("write", """{"path":"src/ui.rs","bytesWritten":40}"""));
        var rejected = (edit, ToolResult.Error("rejected", "permission-denied: private path"));
        int Count(params (ToolDefinition, ToolResult)[] evidence) =>
            Assert.IsType<int>(method!.Invoke(null, [evidence]));
        Assert.Equal(1, Count(check, write));
        Assert.Equal(2, Count(check, write, (inspect, ToolResult.Success("read", "ignored")), write));
        Assert.Equal(0, Count(check, write, check));
        Assert.Equal(0, Count(write, check));
        Assert.Equal(0, Count(check, rejected));
        Assert.Equal(0, Count((verify, ToolResult.Success("zero", passed.Replace("\"passed\"", "\"no-tests\""))), write));
        Assert.Equal(0, Count((verify, ToolResult.Success("build", passed.Replace("\"test\"", "\"build\""))), write));
        Assert.Equal(0, Count((verify, ToolResult.Success("unisolated", passed.Replace("\"isolationApplied\":true", "\"isolationApplied\":false"))), write));
        Assert.Equal(0, Count((verify, ToolResult.Success("malformed", "{")), write));
        Assert.Equal(0, Count((verify, ToolResult.Error("refused", passed)), write));
    }

    [Fact]
    public void Dispatcher_GivenMoreThanThreeToolErrors_CountsEveryCategoryWithoutRawData()
    {
        var patch = ("factory.tool.apply-patch", ToolResult.Error("p", "tool-error: InvalidOperationException: patch-context-not-found: confidential"));
        var unsupported = ("factory.tool.apply-patch", ToolResult.Error("x", "tool-error: InvalidOperationException: patch-unsupported-form: confidential"));
        var refusal = ("factory.tool.write-file", ToolResult.Error("w", "tool-error: InvalidOperationException: path-outside-worktree: confidential"));
        var valid = ("factory.tool.write-file", ToolResult.Success("ok", "confidential"));
        var counts = FactoryAgentDispatcher.SummarizeToolErrors([patch, patch, patch, unsupported, refusal, valid]);
        Assert.Equal(new[] {
            "factory.tool.apply-patch/patch-context-not-found:3",
            "factory.tool.apply-patch/patch-unsupported-form:1",
            "factory.tool.write-file/path-outside-worktree:1"
        }, counts);
    }

    [Theory]
    [InlineData("timeout: tool 'factory.tool.list-files' exceeded 10s.", "timeout")]
    [InlineData("tool-error: InvalidOperationException: path-outside-worktree: C:/private", "path-outside-worktree")]
    [InlineData("tool-error: InvalidOperationException: path-reparse-point: C:/private", "path-reparse-point")]
    [InlineData("tool-error: UnauthorizedAccessException: C:/private", "access-denied")]
    [InlineData("tool-error: IOException: C:/private", "workspace-io")]
    [InlineData("tool-error: DirectoryNotFoundException: C:/private", "workspace-not-found")]
    [InlineData("tool-error: InvalidOperationException: search-invalid-pattern: private", "search-invalid-pattern")]
    [InlineData("tool-error: InvalidOperationException: search-regex-timeout: private", "search-regex-timeout")]
    [InlineData("tool-error: InvalidOperationException: other C:/private", "tool-error")]
    public void Dispatcher_GivenDiscoveryFailure_RecordsFixedCategoryWithoutPath(string error, string category)
    {
        var method = typeof(FactoryAgentDispatcher).GetMethod("ClassifyToolError");
        Assert.NotNull(method);
        Assert.Equal(category, Assert.IsType<string>(method!.Invoke(null, [error])));
    }

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "wip-factory-dispatcher-tests", Guid.NewGuid().ToString("N"));

    private static readonly SessionId Session = new("session-1");

    private static readonly CapabilityCatalog Catalog = new(
    [
        new CapabilityCatalogEntry(new CapabilityId("tool.repo-read"), new CapabilityVersion("1.0.0"))
    ]);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private sealed class Marker
    {
    }

    private sealed class RecordingPort : IFactoryAgentExecutionPort
    {
        private readonly Func<AgentExecutionResult> _result;

        public RecordingPort(Func<AgentExecutionResult> result) => _result = result;

        public AgentExecutionRequest? Request { get; private set; }

        public object? ResolvedMarker { get; private set; }

        public int Invocations { get; private set; }

        public ValueTask<AgentExecutionResult> ExecuteAsync(
            AgentExecutionRequest request,
            WipBuilder builder,
            IServiceProvider scopedServices,
            CancellationToken cancellationToken = default)
        {
            Invocations++;
            Request = request;
            ResolvedMarker = scopedServices.GetService(typeof(Marker));
            return ValueTask.FromResult(_result());
        }
    }

    private sealed class TestSessionStore : ISessionStore
    {
        private readonly Dictionary<string, SessionSnapshot> _snapshots = new(StringComparer.Ordinal);

        public ValueTask SaveAsync(SessionSnapshot snapshot, CancellationToken cancellationToken)
        {
            _snapshots[snapshot.SessionId.Value] = snapshot;
            return ValueTask.CompletedTask;
        }

        public ValueTask<SessionSnapshot?> LoadAsync(SessionId sessionId, CancellationToken cancellationToken)
            => ValueTask.FromResult(_snapshots.TryGetValue(sessionId.Value, out var snapshot) ? snapshot : null);
    }

    private sealed class NoOpEventPublisher : ISessionEventPublisher
    {
        public ValueTask PublishAsync(SessionEvent sessionEvent, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    private sealed class CapturingExecutor : IAgentExecutor
    {
        public CapabilityContext? CapturedContext { get; private set; }

        public ValueTask<AgentExecutionResult> ExecuteAsync(
            AgentExecutionRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
        {
            CapturedContext = context;
            return ValueTask.FromResult(new AgentExecutionResult(
                AgentExecutionStatus.Completed,
                ChatMessage.Assistant("done"),
                [],
                new ModelProviderUsage(3, 2),
                null));
        }
    }

    private sealed class UnusedChatModel : IChatModel
    {
        public ValueTask<ChatResponse> CompleteAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("The chat model must not be used when an executor is registered.");

        public IAsyncEnumerable<StreamingChunk> StreamAsync(
            ChatRequest request,
            CapabilityContext context,
            CancellationToken cancellationToken)
            => throw new InvalidOperationException("The chat model must not be used when an executor is registered.");
    }

    private (FactoryAgentDispatcher Dispatcher, ServiceProvider Provider, LocalAgentProfileRegistry Registry) Build(
        IFactoryAgentExecutionPort port,
        ICapabilityCatalog? catalog = null,
        IAgentSessionTraceStore? traces = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<Marker>();
        services.AddSingleton<IChatModel, UnusedChatModel>();
        var provider = services.BuildServiceProvider();

        var builder = new WipBuilder(services);
        var registry = new LocalAgentProfileRegistry(
            _directory,
            catalog ?? Catalog,
            FactoryRolePack.Definitions);

        var dispatcher = new FactoryAgentDispatcher(
            registry,
            FactoryRolePack.Definitions,
            catalog ?? Catalog,
            new AgentProfilePermissionResolver(),
            port,
            provider.GetRequiredService<IServiceScopeFactory>(),
            builder, traces);

        return (dispatcher, provider, registry);
    }

    private static FactoryWorkDispatch Dispatch(string definitionId = "factory.requirements-analyst", int version = 1) =>
        new(
            Session,
            new WorkItemId("W-1"),
            new StageName("requirements"),
            new AgentDefinitionId(definitionId),
            new AgentProfileVersion(version),
            "Align the requirement");

    private static AgentExecutionResult Completion(string content = "done", int input = 0, int output = 0) =>
        new(AgentExecutionStatus.Completed, ChatMessage.Assistant(content), [], new ModelProviderUsage(input, output), null);

    [Fact]
    public async Task Dispatcher_GivenSingletonMarker_ResolvesSameInstanceInHostAndDispatchScope()
    {
        var port = new RecordingPort(() => Completion());
        var (dispatcher, provider, registry) = Build(port);
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);

        var hostMarker = provider.GetRequiredService<Marker>();
        var result = await dispatcher.ExecuteAsync(Dispatch());

        Assert.True(result.Completed, result.FailureCategory);
        Assert.NotNull(port.ResolvedMarker);
        Assert.Same(hostMarker, port.ResolvedMarker);
    }

    [Fact]
    public async Task Dispatcher_GivenPinnedProfile_BuildsExecutionRequestFromProfileFields()
    {
        var port = new RecordingPort(() => Completion());
        var (dispatcher, _, registry) = Build(port);
        var profile = FactoryRolePack.Profiles[0];
        await registry.PublishAsync(profile);

        await dispatcher.ExecuteAsync(Dispatch());

        var request = Assert.IsType<AgentExecutionRequest>(port.Request);
        Assert.Equal(Session.Value, request.SessionId.Value);
        Assert.Equal("Align the requirement", request.Task);
        Assert.Equal(profile.Model.PreferredModel, request.ModelId);
        Assert.Equal(profile.ExecutionPolicy.MaxSteps, request.Options.MaxSteps);
        Assert.Equal(
            TimeSpan.FromSeconds(profile.ExecutionPolicy.TimeoutSeconds),
            request.Options.Timeout);
        Assert.Equal(profile.ExecutionPolicy.MaxTotalTokens, request.Options.MaxTotalTokens);
        Assert.Equal("deepseek-flash", request.ModelId);
        Assert.Equal(1_048_576, request.Options.LedgerWindowTokens);
        Assert.Equal(
            profile.ExecutionPolicy.MaxConsecutiveToolFailures,
            request.Options.MaxConsecutiveToolFailures);
        Assert.True(request.Options.EnforceToolAllowlist);
    }

    [Fact]
    public async Task Dispatcher_GivenAnalyticalRole_CompletesWithoutWorktree()
    {
        var store = new TestSessionStore();
        var created = DateTimeOffset.UtcNow;
        await store.SaveAsync(
            new SessionSnapshot(
                Session,
                new WorkflowId("workflow.linear"),
                SessionState.Editing,
                RepositoryPath: "repo",
                WorktreePath: string.Empty,
                UpdatedAtUtc: created),
            CancellationToken.None);

        var executor = new CapturingExecutor();
        var orchestrator = new WipRuntimeOrchestrator(store, new NoOpEventPublisher());
        var services = new ServiceCollection();
        services.AddSingleton<IAgentExecutor>(executor);
        services.AddSingleton<IChatModel, UnusedChatModel>();
        services.AddSingleton<Marker>();
        await using var provider = services.BuildServiceProvider();

        var builder = new WipBuilder(services);
        var registry = new LocalAgentProfileRegistry(_directory, Catalog, FactoryRolePack.Definitions);
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);

        var dispatcher = new FactoryAgentDispatcher(
            registry,
            FactoryRolePack.Definitions,
            Catalog,
            new AgentProfilePermissionResolver(),
            new WipRuntimeAgentExecutorPort(orchestrator),
            provider.GetRequiredService<IServiceScopeFactory>(),
            builder);

        var result = await dispatcher.ExecuteAsync(Dispatch());

        Assert.True(result.Completed, result.FailureCategory);
        Assert.NotNull(executor.CapturedContext);
        Assert.Equal(string.Empty, executor.CapturedContext!.WorktreePath);
    }

    [Fact]
    public async Task Dispatcher_GivenMultiStepExecution_RecordsSeparatedInputAndOutputTokens()
    {
        var port = new RecordingPort(() => Completion("answer", input: 11, output: 7));
        var (dispatcher, _, registry) = Build(port);
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);

        var result = await dispatcher.ExecuteAsync(Dispatch());

        Assert.True(result.Completed, result.FailureCategory);
        Assert.Equal(11, result.InputTokens);
        Assert.Equal(7, result.OutputTokens);

        // A completed step with no content is a failure, not an empty artifact recorded as success.
        var empty = new RecordingPort(() => new AgentExecutionResult(
            AgentExecutionStatus.Completed, null, [], new ModelProviderUsage(9, 4), null));
        var (emptyDispatcher, _, emptyRegistry) = Build(empty);
        await emptyRegistry.PublishAsync(FactoryRolePack.Profiles[0]);

        var emptyResult = await emptyDispatcher.ExecuteAsync(Dispatch());
        Assert.False(emptyResult.Completed);
        Assert.StartsWith(FactoryAgentDispatcher.EmptyModelContentCategory, emptyResult.FailureCategory, StringComparison.Ordinal);
        Assert.Equal(9, emptyResult.InputTokens);
        Assert.Equal(4, emptyResult.OutputTokens);
    }

    [Fact]
    public async Task Dispatcher_GivenExplicitOutputRequest_ReturnsExactContentWithoutClaimingArtifact()
    {
        const string content = "  {\"hypothesis\":\"unverified\"}\n";
        var port = new RecordingPort(() => Completion(content, input: 11, output: 7));
        var (dispatcher, provider, registry) = Build(port);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);

        var execution = await dispatcher.ExecuteWithOutputAsync(Dispatch());

        Assert.True(execution.Result.Completed, execution.Result.FailureCategory);
        Assert.Equal(content, execution.FinalContent);
        Assert.Empty(execution.Result.OutputArtifactRefs);
        Assert.Equal(11, execution.Result.InputTokens);
        Assert.Equal(7, execution.Result.OutputTokens);
        Assert.Equal(1, port.Invocations);
        var ordinary = await dispatcher.ExecuteAsync(Dispatch());
        Assert.Empty(ordinary.OutputArtifactRefs);
        Assert.DoesNotContain(content.Trim(), System.Text.Json.JsonSerializer.Serialize(ordinary));
    }

    [Theory]
    [InlineData(AgentExecutionStatus.MaxStepsReached, "partial hypothesis")]
    [InlineData(AgentExecutionStatus.Completed, "   ")]
    public async Task Dispatcher_GivenUnsuccessfulOutput_DoesNotExposeContent(
        AgentExecutionStatus status, string content)
    {
        var port = new RecordingPort(() => new AgentExecutionResult(
            status, ChatMessage.Assistant(content), [], new ModelProviderUsage(5, 1), null));
        var (dispatcher, provider, registry) = Build(port);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);

        var execution = await dispatcher.ExecuteWithOutputAsync(Dispatch());

        Assert.False(execution.Result.Completed);
        Assert.Null(execution.FinalContent);
        Assert.Empty(execution.Result.OutputArtifactRefs);
        Assert.Equal(5, execution.Result.InputTokens);
        Assert.Equal(1, port.Invocations);
    }

    [Fact]
    public async Task Dispatcher_GivenUnpinnedOutputRequest_DoesNotExecuteOrExposeContent()
    {
        var port = new RecordingPort(() => Completion("must not be returned"));
        var (dispatcher, provider, _) = Build(port);
        await using var ownedProvider = provider;

        var execution = await dispatcher.ExecuteWithOutputAsync(Dispatch(version: 2));

        Assert.False(execution.Result.Completed);
        Assert.StartsWith(FactoryAgentDispatcher.ProfileNotPinnedCategory, execution.Result.FailureCategory, StringComparison.Ordinal);
        Assert.Null(execution.FinalContent);
        Assert.Empty(execution.Result.OutputArtifactRefs);
        Assert.Equal(0, port.Invocations);
    }

    [Theory]
    [InlineData(AgentExecutionStatus.Completed, "private-model-content", true)]
    [InlineData(AgentExecutionStatus.MaxStepsReached, "private-model-content", false)]
    [InlineData(AgentExecutionStatus.Completed, "   ", false)]
    public async Task Dispatcher_GivenReturnedExecution_PersistsOnlyObservedMetadata(
        AgentExecutionStatus status, string content, bool completed)
    {
        var root = Path.Combine(_directory, "telemetry");
        var port = new RecordingPort(() => new AgentExecutionResult(status,
            ChatMessage.Assistant(content), [], new ModelProviderUsage(17, 9), null));
        var (dispatcher, provider, registry) = Build(port, traces: new LocalAgentSessionTraceStore(root));
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        var dispatch = Dispatch() with { Task = "private-task-content" };

        var result = await dispatcher.ExecuteWithOutputAsync(dispatch);

        var trace = Assert.Single(await new LocalAgentSessionTraceStore(root).QueryAsync(dispatch.WorkItemId));
        Assert.Equal(completed, result.Result.Completed);
        Assert.Equal(completed ? content : null, result.FinalContent);
        Assert.Equal(dispatch.SessionId, trace.SessionId);
        Assert.Equal(dispatch.AgentDefinitionId, trace.AgentDefinitionId);
        Assert.Equal(dispatch.AgentProfileVersion, trace.AgentProfileVersion);
        Assert.Equal(port.Request!.ModelId, trace.ModelId.Value);
        Assert.Equal(17, trace.InputTokens);
        Assert.Equal(9, trace.OutputTokens);
        Assert.Equal(completed ? "Completed" : "Failed", trace.Outcome);
        Assert.Equal(result.Result.FailureCategory, trace.FailureCategory);
        Assert.Empty(trace.ToolNames);
        var persisted = await File.ReadAllTextAsync(Path.Combine(root, "session-traces.jsonl"));
        Assert.DoesNotContain("private-model-content", persisted, StringComparison.Ordinal);
        Assert.DoesNotContain("private-task-content", persisted, StringComparison.Ordinal);
        Assert.Equal(1, port.Invocations);
    }

    [Fact]
    public async Task Dispatcher_GivenRefusalOrUnknownExecution_DoesNotInventTrace()
    {
        var root = Path.Combine(_directory, "telemetry");
        var store = new LocalAgentSessionTraceStore(root);
        var port = new RecordingPort(() => throw new InvalidOperationException("unknown result"));
        var (dispatcher, provider, registry) = Build(port, traces: store);
        await using var ownedProvider = provider;
        var refusal = await dispatcher.ExecuteAsync(Dispatch(version: 2));
        Assert.False(refusal.Completed);
        Assert.Equal(0, port.Invocations);
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => dispatcher.ExecuteAsync(Dispatch()).AsTask());
        Assert.Equal(1, port.Invocations);
        Assert.Empty(await store.QueryAsync(Dispatch().WorkItemId));
    }

    [Fact]
    public async Task Dispatcher_GivenCorruptTraceLedger_DoesNotReturnUnrecordedSuccess()
    {
        var root = Path.Combine(_directory, "telemetry");
        var store = new LocalAgentSessionTraceStore(root);
        var path = Path.Combine(root, "session-traces.jsonl");
        await File.WriteAllTextAsync(path, "{broken");
        var before = await File.ReadAllBytesAsync(path);
        var port = new RecordingPort(() => Completion("done", input: 17, output: 9));
        var (dispatcher, provider, registry) = Build(port, traces: store);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        await Assert.ThrowsAsync<InvalidDataException>(() => dispatcher.ExecuteAsync(Dispatch()).AsTask());
        Assert.Equal(before, await File.ReadAllBytesAsync(path));
        Assert.Equal(1, port.Invocations);
    }

    private static readonly DateTimeOffset ReflectionTime = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private async Task<(EvidenceBoundReflectionCycle Cycle, DurableHypothesisLedger Ledger)> BuildReflection(
        FactoryAgentDispatcher dispatcher, int sampleCount = 3)
    {
        var traceStore = new LocalAgentSessionTraceStore(Path.Combine(_directory, "reflection-traces"));
        var dispatch = Dispatch();
        for (var i = 1; i <= sampleCount; i++)
            await traceStore.AppendAsync(new AgentSessionTrace(new SessionId("source-" + i),
                dispatch.WorkItemId, dispatch.AgentDefinitionId, dispatch.AgentProfileVersion,
                new ModelId("deepseek-chat"), 120, 40, "Failed", "MaxStepsReached", [],
                "private-free-text-summary", ReflectionTime));
        var admission = new EvidenceBoundReflectionAdmission(traceStore,
            new DurableAgentReflectionPolicy(Path.Combine(_directory, "reflection-budget")));
        var ledger = new DurableHypothesisLedger(Path.Combine(_directory, "hypotheses"));
        return (new EvidenceBoundReflectionCycle(admission, dispatcher, ledger, ReflectionJournal()), ledger);
    }

    private DurableReflectionAttemptJournal ReflectionJournal()
        => new(Path.Combine(_directory, "reflection-attempts"));

    private const string ValidReflection = """{"statement":"Reducing task scope may reduce exhausted budgets.","evidenceRefs":["trace:source-3","trace:source-1","trace:source-2"]}""";

    [Fact]
    public async Task Reflection_GivenValidOutput_PublishesCanonicalHypothesisAndDoesNotReplayCohort()
    {
        var port = new RecordingPort(() => Completion(ValidReflection, input: 13, output: 7));
        var (dispatcher, provider, registry) = Build(port);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        var (cycle, ledger) = await BuildReflection(dispatcher);

        var result = await cycle.RunAsync(Dispatch(), "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime);
        Assert.True(result.Admission.Decision.ShouldReflect);
        Assert.Null(result.FailureCategory);
        var hypothesis = Assert.IsType<HypothesisArtifact>(result.Hypothesis);
        Assert.Equal("reflection:" + Session.Value, hypothesis.HypothesisId);
        Assert.Equal(new[] { "trace:source-1", "trace:source-2", "trace:source-3" }, hypothesis.EvidenceRefs.ToArray());
        Assert.Equal(hypothesis.ContentDigest, (await new DurableHypothesisLedger(
            Path.Combine(_directory, "hypotheses")).GetAsync(hypothesis.HypothesisId))!.ContentDigest);
        Assert.Equal(13, result.Execution!.InputTokens);
        Assert.Empty(result.Execution.OutputArtifactRefs);
        Assert.Contains("trace:source-1", port.Request!.Task);
        Assert.Contains("\"InputTokens\":120", port.Request!.Task);
        Assert.Contains("\"OutputTokens\":40", port.Request!.Task);
        Assert.DoesNotContain("private-free-text-summary", port.Request!.Task);
        var attempt = Assert.IsType<ReflectionAttemptRecord>(await ReflectionJournal().GetAsync(hypothesis.HypothesisId));
        Assert.NotNull(attempt.CompletedAtUtc);
        Assert.Equal(hypothesis.ContentDigest, attempt.HypothesisDigest);
        Assert.Null(attempt.FailureCategory);
        Assert.Contains(attempt.EvidenceScope, port.Request!.Task);
        Assert.DoesNotContain("private-free-text-summary", attempt.EvidenceScope);
        Assert.Equal(1, port.Invocations);

        var reopened = await BuildReflection(dispatcher, sampleCount: 0);
        var replay = await reopened.Cycle.RunAsync(Dispatch() with { SessionId = new SessionId("another-reflection") },
            "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime.AddHours(25));
        Assert.False(replay.Admission.Decision.ShouldReflect);
        Assert.Null(replay.Hypothesis);
        Assert.Equal(1, port.Invocations);
        Assert.Null(await ledger.GetAsync("reflection:another-reflection"));
    }

    [Theory]
    [InlineData("not JSON")]
    [InlineData("""{"statement":"claim","evidenceRefs":["trace:source-1","trace:source-2","trace:invented"]}""")]
    [InlineData("""{"statement":"claim","evidenceRefs":["trace:source-1","trace:source-1","trace:source-2"]}""")]
    [InlineData("""{"statement":" ","evidenceRefs":["trace:source-1","trace:source-2","trace:source-3"]}""")]
    [InlineData("""{"statement":"claim","evidenceRefs":["trace:source-1","trace:source-2","trace:source-3"],"accepted":true}""")]
    [InlineData("""{"statement":"claim","statement":"replacement","evidenceRefs":["trace:source-1","trace:source-2","trace:source-3"]}""")]
    public async Task Reflection_GivenInvalidOutput_ConsumesAdmissionButPublishesNothing(string content)
    {
        var port = new RecordingPort(() => Completion(content));
        var (dispatcher, provider, registry) = Build(port);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        var (cycle, ledger) = await BuildReflection(dispatcher);

        var result = await cycle.RunAsync(Dispatch(), "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime);
        Assert.True(result.Admission.Decision.ShouldReflect);
        Assert.Equal("invalid-reflection-output", result.FailureCategory);
        var attempt = Assert.IsType<ReflectionAttemptRecord>(await ReflectionJournal().GetAsync("reflection:" + Session.Value));
        Assert.NotNull(attempt.CompletedAtUtc);
        Assert.Equal("invalid-reflection-output", attempt.FailureCategory);
        Assert.Null(attempt.HypothesisDigest);
        Assert.Null(result.Hypothesis);
        Assert.Null(await ledger.GetAsync("reflection:" + Session.Value));
        Assert.Equal(1, port.Invocations);
        var retry = await cycle.RunAsync(Dispatch(), "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime);
        Assert.False(retry.Admission.Decision.ShouldReflect);
        Assert.Equal(1, port.Invocations);
    }

    [Fact]
    public async Task Reflection_GivenInterruptedDispatchAndNewCohort_DoesNotReplaySession()
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("interrupted execution"));
        var (dispatcher, provider, registry) = Build(port);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        var (cycle, ledger) = await BuildReflection(dispatcher);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cycle.RunAsync(Dispatch(), "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime).AsTask());

        var id = "reflection:" + Session.Value;
        var attempt = Assert.IsType<ReflectionAttemptRecord>(await ReflectionJournal().GetAsync(id));
        Assert.Null(attempt.CompletedAtUtc);
        Assert.Contains(attempt.EvidenceScope, port.Request!.Task);
        Assert.Null(await ledger.GetAsync(id));

        var traceStore = new LocalAgentSessionTraceStore(Path.Combine(_directory, "reflection-traces"));
        var dispatch = Dispatch();
        var later = ReflectionTime.AddHours(25);
        await traceStore.AppendAsync(new AgentSessionTrace(new SessionId("source-new"),
            dispatch.WorkItemId, dispatch.AgentDefinitionId, dispatch.AgentProfileVersion,
            new ModelId("deepseek-chat"), 20, 10, "Failed", "MaxStepsReached", [],
            "observed failure", later));
        var reopened = await BuildReflection(dispatcher, sampleCount: 0);
        var budgetPath = Path.Combine(_directory, "reflection-budget", "reflection-admissions.json");
        var budgetBefore = await File.ReadAllTextAsync(budgetPath);
        var retry = await reopened.Cycle.RunAsync(dispatch, "MaxStepsReached", TimeSpan.FromDays(7), later);
        Assert.False(retry.Admission.Decision.ShouldReflect);
        Assert.Equal("reflection-attempt-already-recorded", retry.FailureCategory);
        Assert.Equal(budgetBefore, await File.ReadAllTextAsync(budgetPath));
        Assert.Equal(1, port.Invocations);
        Assert.Equal(attempt, await ReflectionJournal().GetAsync(id));
    }

    [Fact]
    public async Task Reflection_GivenLegacyAttemptWithoutKeyedReservation_RefusesBeforeBudgetMutation()
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("must not dispatch"));
        var (dispatcher, provider, _) = Build(port);
        await using var ownedProvider = provider;
        var (cycle, _) = await BuildReflection(dispatcher);
        var id = "reflection:" + Session.Value;
        Assert.True(await ReflectionJournal().TryBeginAsync(id, "legacy scope", ReflectionTime));
        var result = await cycle.RunAsync(Dispatch(), "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime);
        Assert.False(result.Admission.Decision.ShouldReflect);
        Assert.Equal("reflection-attempt-already-recorded", result.FailureCategory);
        Assert.False(File.Exists(Path.Combine(_directory, "reflection-budget", "reflection-admissions.json")));
        Assert.Equal(0, port.Invocations);
    }

    [Fact]
    public async Task ReflectionRecovery_GivenPublishedHypothesis_ConvergesWithoutDispatch()
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("must not dispatch"));
        var (dispatcher, provider, _) = Build(port);
        await using var ownedProvider = provider;
        var (_, ledger) = await BuildReflection(dispatcher, sampleCount: 0);
        var id = "reflection:published-before-completion";
        var refs = new[] { "trace:source-1", "trace:source-2" };
        var scope = System.Text.Json.JsonSerializer.Serialize(new { EvidenceRefs = refs });
        Assert.True(await ReflectionJournal().TryBeginAsync(id, scope, ReflectionTime));
        var published = await ledger.PublishAsync(id, "Testable conjecture", refs, ReflectionTime.AddMinutes(1));

        var a = await BuildReflection(dispatcher, sampleCount: 0);
        var b = await BuildReflection(dispatcher, sampleCount: 0);
        var results = await Task.WhenAll(a.Cycle.ReconcileAsync(id).AsTask(), b.Cycle.ReconcileAsync(id).AsTask());

        var record = Assert.IsType<ReflectionAttemptRecord>(results[0]);
        Assert.Equal(record, results[1]);
        Assert.Equal(published.ContentDigest, record.HypothesisDigest);
        Assert.Equal(published.PublishedAtUtc, record.CompletedAtUtc);
        Assert.Null(record.FailureCategory);
        Assert.Equal(record, await ReflectionJournal().GetAsync(id));
        Assert.Equal(record, await a.Cycle.ReconcileAsync(id));
        Assert.Equal(0, port.Invocations);
    }

    [Fact]
    public async Task ReflectionRecovery_GivenNoPublication_LeavesUnknownOutcomeUnchanged()
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("must not dispatch"));
        var (dispatcher, provider, _) = Build(port);
        await using var ownedProvider = provider;
        var (cycle, _) = await BuildReflection(dispatcher, sampleCount: 0);
        var id = "reflection:unknown";
        Assert.True(await ReflectionJournal().TryBeginAsync(id, """{"EvidenceRefs":["trace:source-1"]}""", ReflectionTime));
        var before = Assert.IsType<ReflectionAttemptRecord>(await ReflectionJournal().GetAsync(id));

        Assert.Equal(before, await cycle.ReconcileAsync(id));
        Assert.Null(before.CompletedAtUtc);
        Assert.Equal(before, await ReflectionJournal().GetAsync(id));
        Assert.Null(await cycle.ReconcileAsync("reflection:absent"));
        Assert.Equal(0, port.Invocations);
    }

    [Theory]
    [InlineData("different-references")]
    [InlineData("duplicate-references")]
    [InlineData("terminal-failure")]
    [InlineData("wrong-terminal-digest")]
    [InlineData("missing-publication")]
    [InlineData("missing-attempt")]
    public async Task ReflectionRecovery_GivenConflictingLedgers_RefusesWithoutMutation(string conflict)
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("must not dispatch"));
        var (dispatcher, provider, _) = Build(port);
        await using var ownedProvider = provider;
        var (cycle, ledger) = await BuildReflection(dispatcher, sampleCount: 0);
        var id = "reflection:conflicting";
        var journal = ReflectionJournal();
        var refs = new[] { "trace:source-1", "trace:source-2" };
        var scope = System.Text.Json.JsonSerializer.Serialize(new { EvidenceRefs = refs });
        if (conflict != "missing-attempt")
            Assert.True(await journal.TryBeginAsync(id, scope, ReflectionTime));

        if (conflict == "terminal-failure")
            await journal.CompleteAsync(id, null, "failed", ReflectionTime.AddMinutes(1));
        if (conflict is "wrong-terminal-digest" or "missing-publication")
            await journal.CompleteAsync(id, "sha256:other", null, ReflectionTime.AddMinutes(1));

        if (conflict != "missing-publication")
        {
            var publishedRefs = conflict switch
            {
                "different-references" => new[] { "trace:source-1", "trace:unrelated" },
                "duplicate-references" => new[] { "trace:source-1", "trace:source-1" },
                _ => refs
            };
            await ledger.PublishAsync(id, "Testable conjecture", publishedRefs, ReflectionTime.AddMinutes(1));
        }

        var before = await journal.GetAsync(id);
        await Assert.ThrowsAsync<InvalidDataException>(() => cycle.ReconcileAsync(id).AsTask());
        Assert.Equal(before, await journal.GetAsync(id));
        Assert.Equal(0, port.Invocations);
    }

    [Fact]
    public async Task ReflectionRecovery_GivenRestartWithoutKnownIds_ReconcilesOnlyPublishedPendingAttempts()
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("must not dispatch"));
        var (dispatcher, provider, _) = Build(port);
        await using var ownedProvider = provider;
        var (_, ledger) = await BuildReflection(dispatcher, sampleCount: 0);
        var journal = ReflectionJournal();
        var refs = new[] { "trace:source-1" };
        var scope = System.Text.Json.JsonSerializer.Serialize(new { EvidenceRefs = refs });
        Assert.True(await journal.TryBeginAsync("reflection:published", scope, ReflectionTime));
        Assert.True(await journal.TryBeginAsync("reflection:unknown", scope, ReflectionTime));
        Assert.True(await journal.TryBeginAsync("reflection:failed", scope, ReflectionTime));
        await journal.CompleteAsync("reflection:failed", null, "failed", ReflectionTime.AddMinutes(1));
        var published = await ledger.PublishAsync("reflection:published", "Conjecture", refs, ReflectionTime.AddMinutes(1));
        var unknown = await journal.GetAsync("reflection:unknown");
        var failed = await journal.GetAsync("reflection:failed");
        var a = await BuildReflection(dispatcher, sampleCount: 0);
        var b = await BuildReflection(dispatcher, sampleCount: 0);

        await Task.WhenAll(a.Cycle.ReconcilePendingAsync().AsTask(), b.Cycle.ReconcilePendingAsync().AsTask());
        var recovered = Assert.IsType<ReflectionAttemptRecord>(await journal.GetAsync("reflection:published"));
        Assert.Equal(published.ContentDigest, recovered.HypothesisDigest);
        Assert.Equal(published.PublishedAtUtc, recovered.CompletedAtUtc);
        Assert.Equal(unknown, await journal.GetAsync("reflection:unknown"));
        Assert.Equal(failed, await journal.GetAsync("reflection:failed"));
        Assert.Equal(unknown, Assert.Single(await a.Cycle.ReconcilePendingAsync()));
        Assert.False(File.Exists(Path.Combine(_directory, "reflection-budget", "reflection-admissions.json")));
        Assert.Equal(0, port.Invocations);
    }

    [Theory]
    [InlineData("modified")]
    [InlineData("misnamed")]
    public async Task ReflectionRecovery_GivenInvalidJournalSnapshot_RefusesBeforeReconciliation(string fault)
    {
        var port = new RecordingPort(() => throw new InvalidOperationException("must not dispatch"));
        var (dispatcher, provider, _) = Build(port);
        await using var ownedProvider = provider;
        var (cycle, ledger) = await BuildReflection(dispatcher, sampleCount: 0);
        var journal = ReflectionJournal();
        var refs = new[] { "trace:source-1" };
        var scope = System.Text.Json.JsonSerializer.Serialize(new { EvidenceRefs = refs });
        Assert.True(await journal.TryBeginAsync("reflection:invalid", scope, ReflectionTime));
        var directory = Path.Combine(_directory, "reflection-attempts");
        var path = Assert.Single(Directory.GetFiles(directory, "*.json"));
        if (fault == "modified")
            await File.WriteAllTextAsync(path, "{}");
        else
            File.Move(path, Path.Combine(directory, "misnamed.json"));

        Assert.True(await journal.TryBeginAsync("reflection:valid", scope, ReflectionTime));
        await ledger.PublishAsync("reflection:valid", "Conjecture", refs, ReflectionTime.AddMinutes(1));
        var before = await journal.GetAsync("reflection:valid");

        await Assert.ThrowsAsync<InvalidDataException>(() => cycle.ReconcilePendingAsync().AsTask());
        Assert.Equal(before, await journal.GetAsync("reflection:valid"));
        Assert.Equal(0, port.Invocations);
    }

    [Fact]
    public async Task ReflectionJournal_GivenCompetingStartsAndFinalization_CannotReplaceAttempt()
    {
        var id = "reflection:competing";
        var a = ReflectionJournal();
        var b = ReflectionJournal();
        var starts = await Task.WhenAll(
            a.TryBeginAsync(id, "first", ReflectionTime).AsTask(),
            b.TryBeginAsync(id, "second", ReflectionTime).AsTask());
        Assert.Single(starts.Where(x => x));
        var started = Assert.IsType<ReflectionAttemptRecord>(await b.GetAsync(id));
        Assert.Equal(starts[0] ? "first" : "second", started.EvidenceScope);
        var completion = ReflectionTime.AddMinutes(1);
        await a.CompleteAsync(id, null, "failed", completion);
        await b.CompleteAsync(id, null, "failed", completion);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            b.CompleteAsync(id, "other-result", null, completion).AsTask());
        Assert.False(await b.TryBeginAsync(id, "new", ReflectionTime));
        Assert.Equal(started with { CompletedAtUtc = completion, FailureCategory = "failed" }, await b.GetAsync(id));
    }

    [Fact]
    public async Task ReflectionJournal_GivenChangedRecord_RefusesReadAndRestart()
    {
        var id = "reflection:corrupt";
        var journal = ReflectionJournal();
        Assert.True(await journal.TryBeginAsync(id, "original", ReflectionTime));
        var path = Assert.Single(Directory.GetFiles(Path.Combine(_directory, "reflection-attempts"), "*.json"));
        var content = await File.ReadAllTextAsync(path);
        await File.WriteAllTextAsync(path, content.Replace("original", "changed", StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(() => ReflectionJournal().GetAsync(id).AsTask());
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            ReflectionJournal().TryBeginAsync(id, "original", ReflectionTime).AsTask());
    }

    [Fact]
    public async Task Reflection_GivenOversizedEvidence_RefusesRatherThanTruncatingCohort()
    {
        var port = new RecordingPort(() => Completion(ValidReflection));
        var (dispatcher, provider, registry) = Build(port);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        var (cycle, ledger) = await BuildReflection(dispatcher, sampleCount: 0);
        var traceStore = new LocalAgentSessionTraceStore(Path.Combine(_directory, "reflection-traces"));
        var dispatch = Dispatch();
        for (var i = 0; i < 3; i++)
            await traceStore.AppendAsync(new AgentSessionTrace(new SessionId(new string('a', 12000) + i),
                dispatch.WorkItemId, dispatch.AgentDefinitionId, dispatch.AgentProfileVersion,
                new ModelId("deepseek-chat"), 120, 40, "Failed", "MaxStepsReached", [],
                "observed failure", ReflectionTime));

        var result = await cycle.RunAsync(dispatch, "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime);
        Assert.True(result.Admission.Decision.ShouldReflect);
        Assert.Equal("reflection-evidence-too-large", result.FailureCategory);
        Assert.Null(result.Execution);
        Assert.Null(await ledger.GetAsync("reflection:" + Session.Value));
        Assert.Equal(0, port.Invocations);
    }

    [Fact]
    public async Task Reflection_GivenInsufficientEvidence_DoesNotDispatch()
    {
        var port = new RecordingPort(() => Completion(ValidReflection));
        var (dispatcher, provider, registry) = Build(port);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        var (cycle, ledger) = await BuildReflection(dispatcher, sampleCount: 1);

        var result = await cycle.RunAsync(Dispatch(), "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime);
        Assert.Equal(AgentReflectionPolicy.InsufficientSamples, result.FailureCategory);
        Assert.Null(result.Execution);
        Assert.Null(await ledger.GetAsync("reflection:" + Session.Value));
        Assert.Equal(0, port.Invocations);
    }

    [Fact]
    public async Task Reflection_GivenFailedDispatch_DoesNotPublishEvenValidPartialOutput()
    {
        var port = new RecordingPort(() => new AgentExecutionResult(AgentExecutionStatus.MaxStepsReached,
            ChatMessage.Assistant(ValidReflection), [], new ModelProviderUsage(5, 1), null));
        var (dispatcher, provider, registry) = Build(port);
        await using var ownedProvider = provider;
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        var (cycle, ledger) = await BuildReflection(dispatcher);
        var result = await cycle.RunAsync(Dispatch(), "MaxStepsReached", TimeSpan.FromDays(7), ReflectionTime);
        Assert.Equal(nameof(AgentExecutionStatus.MaxStepsReached), result.FailureCategory);
        Assert.Null(result.Hypothesis);
        Assert.Null(await ledger.GetAsync("reflection:" + Session.Value));
        Assert.Equal(1, port.Invocations);
    }

    [Fact]
    public async Task Dispatcher_GivenBudgetExhaustion_ReturnsBoundedFailureCategory()
    {
        var port = new RecordingPort(() => new AgentExecutionResult(
            AgentExecutionStatus.MaxStepsReached,
            ChatMessage.Assistant("partial"),
            [],
            new ModelProviderUsage(5, 1),
            null));
        var (dispatcher, _, registry) = Build(port);
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);

        var result = await dispatcher.ExecuteAsync(Dispatch());

        Assert.False(result.Completed);
        Assert.Equal(nameof(AgentExecutionStatus.MaxStepsReached), result.FailureCategory);
        Assert.Equal(5, result.InputTokens);
    }

    [Fact]
    public async Task Dispatcher_GivenUnavailableCapability_RefusesAndRecordsExplanation()
    {
        var emptyCatalog = new CapabilityCatalog([]);
        var port = new RecordingPort(() => Completion());

        var services = new ServiceCollection();
        services.AddSingleton<Marker>();
        services.AddSingleton<IChatModel, UnusedChatModel>();
        using var provider = services.BuildServiceProvider();
        var builder = new WipBuilder(services);

        // Publish against the full catalog, then dispatch against a host that has admitted nothing.
        var publishing = new LocalAgentProfileRegistry(_directory, Catalog, FactoryRolePack.Definitions);
        await publishing.PublishAsync(FactoryRolePack.Profiles[0]);

        var dispatcher = new FactoryAgentDispatcher(
            publishing,
            FactoryRolePack.Definitions,
            emptyCatalog,
            new AgentProfilePermissionResolver(),
            port,
            provider.GetRequiredService<IServiceScopeFactory>(),
            builder);

        var result = await dispatcher.ExecuteAsync(Dispatch());

        Assert.False(result.Completed);
        Assert.Contains(FactoryAgentDispatcher.CapabilityUnavailableCategory, result.FailureCategory, StringComparison.Ordinal);
        Assert.Contains("tool.repo-read@1.0.0", result.FailureCategory, StringComparison.Ordinal);
        Assert.Equal(0, port.Invocations);
    }

    private sealed class ToolTurnModel(IReadOnlyList<ToolCall> calls) : IChatModel
    {
        private int _turn;
        public ValueTask<ChatResponse> CompleteAsync(ChatRequest request, CapabilityContext context,
            CancellationToken cancellationToken)
        {
            var message = _turn++ == 0 ? ChatMessage.Assistant("", calls) : ChatMessage.Assistant("done");
            return ValueTask.FromResult(new ChatResponse(message, "deepseek-chat", "fixture"));
        }

        public async IAsyncEnumerable<StreamingChunk> StreamAsync(ChatRequest request, CapabilityContext context,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_turn++ == 0)
            {
                foreach (var call in calls)
                    yield return new StreamingChunk("", toolCall: call);
            }
            else
            {
                yield return new StreamingChunk("done", isFinal: true);
            }
            await Task.CompletedTask;
        }
    }

    // Negative parser input only. No successful model response, execution or product is supplied.
    private sealed class MalformedBatch : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string LastRequest { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            LastRequest = await request.Content!.ReadAsStringAsync(token);
            ++Calls;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"choices":[{"message":{"tool_calls":[
                       {"id":"one","function":{"name":"tool_repo-read","arguments":"{}"}},
                       {"id":"two","function":{"name":"tool_repo-read","arguments":"{private-broken"}}
                    ]}}],"usage":{"prompt_tokens":11,"completion_tokens":7}}
                    """)
            };
        }
    }

    [Theory]
    [InlineData(100, 2, AgentExecutionStatus.ToolFailureLimitReached)]
    [InlineData(24, 2, AgentExecutionStatus.TokenBudgetExhausted)]
    [InlineData(18, 1, AgentExecutionStatus.TokenBudgetExhausted)]
    public async Task Executor_GivenMalformedToolBatch_RejectsWholeTurnWithinExistingBounds(
        int tokens, int expectedRequests, AgentExecutionStatus expectedStatus)
    {
        using var wire = new MalformedBatch();
        using var client = new HttpClient(wire);
        var model = new DeepSeekChatModel(client,
            new DeepSeekModelProviderOptions(new Uri("https://example.invalid/"), "unused", TimeSpan.FromSeconds(5)));
        var invoker = new CountingToolInvoker();
        var request = new AgentExecutionRequest(Session, "test malformed input", "deepseek-chat",
            tools: [OfferedRead()], options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, MaxSteps = 4, MaxTotalTokens = tokens, MaxConsecutiveToolFailures = 2
            });
        var result = await new AgentExecutor(model, invoker).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);

        Assert.Empty(invoker.Names);
        Assert.False(result.Succeeded);
        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(expectedRequests, wire.Calls);
        Assert.Equal(expectedRequests * 11, result.Usage?.InputTokens);
        Assert.Equal(expectedRequests * 7, result.Usage?.OutputTokens);
        Assert.DoesNotContain("private-broken", wire.LastRequest, StringComparison.Ordinal);
        if (expectedRequests > 1)
            Assert.Contains("invalid JSON", wire.LastRequest, StringComparison.Ordinal);
        if (tokens == 24)
        {
            Assert.Contains("6 of 24 tokens remaining", wire.LastRequest, StringComparison.Ordinal);
            Assert.Contains("final answer", wire.LastRequest, StringComparison.Ordinal);
        }
        else
            Assert.DoesNotContain("tokens remaining", wire.LastRequest, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Executor_GivenLargeToolHistory_ReservesToolFreeVerificationTurnOnlyWhenRequested(bool reserve)
    {
        using var wire = new MalformedBatch();
        using var client = new HttpClient(wire);
        var model = new DeepSeekChatModel(client,
            new DeepSeekModelProviderOptions(new Uri("https://example.invalid/"), "unused", TimeSpan.FromSeconds(5)));
        var invoker = new CountingToolInvoker();
        var request = new AgentExecutionRequest(Session, "verification decision", "deepseek-chat",
            tools: [OfferedRead()], options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, MaxSteps = 4, MaxTotalTokens = 24, MaxConsecutiveToolFailures = 2,
                ReserveVerificationTurn = reserve
            });
        var result = await new AgentExecutor(model, invoker).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);

        Assert.Empty(invoker.Names);
        Assert.Equal(AgentExecutionStatus.TokenBudgetExhausted, result.Status);
        Assert.Equal(2, wire.Calls);
        Assert.Equal(22, result.Usage?.InputTokens);
        using var body = JsonDocument.Parse(wire.LastRequest);
        Assert.Equal(!reserve, body.RootElement.TryGetProperty("tools", out _));
        Assert.Equal(reserve, wire.LastRequest.Contains("READY_FOR_VERIFICATION", StringComparison.Ordinal));
    }

    // Adapter/allowlist regression only: a response containing tool calls, never an accepted product.
    [Fact]
    public async Task Executor_GivenLargeToolHistory_LedgerExtendsExactWirePrefixAndCountsCache()
    {
        using var wire = new FactoryWireToolBatch(["read_file"]);
        using var client = new HttpClient(wire);
        var model = new DeepSeekChatModel(client,
            new DeepSeekModelProviderOptions(new Uri("https://example.invalid/"), "unused", TimeSpan.FromSeconds(5)),
            DeepSeekThinkingMode.Disabled);
        var read = new ToolDefinition("factory.tool.read-file", "read", JsonSerializer.SerializeToElement(new { type = "object" }));
        var old = new ToolCall("old", read.Name, JsonSerializer.SerializeToElement(new { path = "first.txt" }));
        var data = new string('x', 22000);
        var request = new AgentExecutionRequest(Session, "repair", "deepseek-flash", systemPrompt: "stable",
            tools: [read], initialMessages: [ChatMessage.Assistant("", [old]), ChatMessage.Tool("old", data)],
            options: new AgentLoopOptions { EnforceToolAllowlist = true, MaxSteps = 3,
                MaxTotalTokens = 3 * 1_048_576, LedgerWindowTokens = 1_048_576 });
        var result = await new AgentExecutor(model, new CountingToolInvoker()).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);
        Assert.Equal(3, wire.Bodies.Count);
        string[] prefix = [];
        foreach (var body in wire.Bodies)
        {
            using var json = JsonDocument.Parse(body);
            var messages = json.RootElement.GetProperty("messages").EnumerateArray().Select(m => m.GetRawText()).ToArray();
            Assert.True(messages.Length > prefix.Length);
            Assert.Equal(prefix, messages.Take(prefix.Length).ToArray());
            Assert.Contains(data, body, StringComparison.Ordinal);
            Assert.Single(messages, m => m.Contains("Current tools", StringComparison.Ordinal));
            prefix = messages;
        }
        Assert.Equal(33, result.Usage?.InputTokens);
        Assert.Equal(24, result.Usage?.PromptCacheHitTokens);
        Assert.Equal(9, result.Usage?.PromptCacheMissTokens);
    }

    private sealed class FactoryWireToolBatch(string[] functionNames) : HttpMessageHandler
    {
        public string LastRequest { get; private set; } = "";
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            LastRequest = await request.Content!.ReadAsStringAsync(token);
            Bodies.Add(LastRequest);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    choices = new[] { new { message = new { tool_calls = functionNames.Select((name, i) => new
                    {
                        id = "call-" + i, function = new { name, arguments = "{}" }
                    }) } } },
                    usage = new { prompt_tokens = 11, completion_tokens = 7, prompt_cache_hit_tokens = 8, prompt_cache_miss_tokens = 3 }
                }))
            };
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Executor_GivenLargeToolHistory_UsesStableFactoryWireNamesWithoutGrantingUnlistedTools(bool forbidden)
    {
        using var wire = new FactoryWireToolBatch(forbidden ? ["apply_patch", "write_file"] : ["apply_patch"]);
        using var client = new HttpClient(wire);
        var model = new DeepSeekChatModel(client,
            new DeepSeekModelProviderOptions(new Uri("https://example.invalid/"), "unused", TimeSpan.FromSeconds(5)));
        var invoker = new CountingToolInvoker();
        string[] wireNames = ["list_files", "read_file", "search_text", "apply_patch", "write_file", "run_command"];
        var canonical = wireNames.Select(name => "factory.tool." + name.Replace('_', '-')).ToArray();
        var offered = canonical.Where(name => !forbidden || name != "factory.tool.write-file")
            .Select(name => new ToolDefinition(name, "bounded tool", JsonSerializer.SerializeToElement(new { type = "object" })))
            .ToArray();
        // The historical write is not permission to write in a focused repair.
        var past = new ToolCall("past", "factory.tool.write-file", JsonSerializer.SerializeToElement(new { }));
        var request = new AgentExecutionRequest(Session, "inspect exact line and correct", "deepseek-chat",
            tools: offered, initialMessages: [ChatMessage.Assistant("", [past]), ChatMessage.Tool("past", "prior receipt")],
            options: new AgentLoopOptions { EnforceToolAllowlist = true, MaxSteps = 1, MaxTotalTokens = 1000 });
        var result = await new AgentExecutor(model, invoker).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);
        using var body = JsonDocument.Parse(wire.LastRequest);
        var actual = body.RootElement.GetProperty("tools").EnumerateArray()
            .Select(tool => tool.GetProperty("function").GetProperty("name").GetString()).ToArray();
        Assert.Equal(wireNames.Where(name => !forbidden || name != "write_file").ToArray(), actual);
        // Current access, not the task's broad description or the historical tool
        // calls, grounds the wire instruction. The guard must not grant new access.
        var reminder = body.RootElement.GetProperty("messages").EnumerateArray().Last();
        Assert.Equal("user", reminder.GetProperty("role").GetString());
        Assert.Equal("Current tools (exact function names): " + string.Join(", ", actual)
            + ". Invoke only these names through tool calls. Historical names and unavailable tools are not permissions. "
            + "If required work cannot be completed with this set, report INCOMPLETE instead of inventing a tool.",
            reminder.GetProperty("content").GetString());
        var historyName = body.RootElement.GetProperty("messages").EnumerateArray()
            .Single(message => message.TryGetProperty("tool_calls", out _))
            .GetProperty("tool_calls")[0].GetProperty("function").GetProperty("name").GetString();
        Assert.Equal("write_file", historyName);
        if (forbidden)
        {
            Assert.Empty(invoker.Names);
            Assert.Equal("tool-not-offered", result.Error);
        }
        else
        {
            Assert.Equal("factory.tool.apply-patch", Assert.Single(invoker.Names));
            Assert.Equal(AgentExecutionStatus.MaxStepsReached, result.Status);
        }
    }

    [Fact]
    public async Task Executor_GivenLargeToolHistory_CompactedReceiptsCannotSuggestInternalToolNames()
    {
        using var wire = new MalformedBatch();
        using var client = new HttpClient(wire);
        var model = new DeepSeekChatModel(client,
            new DeepSeekModelProviderOptions(new Uri("https://example.invalid/"), "unused", TimeSpan.FromSeconds(5)));
        var name = "factory.tool.read-file";
        var tool = new ToolDefinition(name, "read", JsonSerializer.SerializeToElement(new { }));
        var old = new ToolCall("old", name, JsonSerializer.SerializeToElement(new { path = "src/state.rs" }));
        var recent = new ToolCall("new", name, JsonSerializer.SerializeToElement(new { path = "src/lib.rs" }));
        var request = new AgentExecutionRequest(Session, "inspect", "deepseek-chat", tools: [tool],
            initialMessages: [ChatMessage.Assistant("", [old]), ChatMessage.Tool("old", new string('x', 20000)),
                ChatMessage.Assistant("", [recent]), ChatMessage.Tool("new", "recent")],
            options: new AgentLoopOptions { EnforceToolAllowlist = true, MaxSteps = 1, MaxTotalTokens = 120000 });
        await new AgentExecutor(model, new CountingToolInvoker()).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);
        Assert.Contains("src/state.rs", wire.LastRequest);
        Assert.Contains("read_file", wire.LastRequest);
        Assert.DoesNotContain(name, wire.LastRequest);
    }

    [Fact]
    public async Task Executor_GivenLargeToolHistory_BoundsReplayWithoutLosingTaskOrLatestObservation()
    {
        // Request projection test. The transport only supplies malformed input and cannot complete the task.
        using var wire = new MalformedBatch();
        using var client = new HttpClient(wire);
        var model = new DeepSeekChatModel(client,
            new DeepSeekModelProviderOptions(new Uri("https://example.invalid/"), "unused", TimeSpan.FromSeconds(5)));
        var first = new ToolCall("old", "tool.repo-read", JsonSerializer.SerializeToElement(new { path = "first.txt" }));
        var last = new ToolCall("recent", "tool.repo-read", JsonSerializer.SerializeToElement(new { path = "last.txt" }));
        var history = new[]
        {
            ChatMessage.Assistant("", [first]), ChatMessage.Tool("old", new string('x', 22000)),
            ChatMessage.Assistant("", [last]), ChatMessage.Tool("recent", "latest-observation")
        };
        var request = new AgentExecutionRequest(Session, "keep-task", "deepseek-chat", systemPrompt: "keep-system",
            tools: [OfferedRead()], initialMessages: history, options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, MaxSteps = 1, MaxTotalTokens = 120000
            });
        var result = await new AgentExecutor(model, new CountingToolInvoker()).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Equal(1, wire.Calls);
        Assert.Contains("keep-system", wire.LastRequest, StringComparison.Ordinal);
        Assert.Contains("keep-task", wire.LastRequest, StringComparison.Ordinal);
        Assert.Contains("latest-observation", wire.LastRequest, StringComparison.Ordinal);
        Assert.Contains("first.txt", wire.LastRequest, StringComparison.Ordinal);
        Assert.True(wire.LastRequest.Length < 8000, $"Replayed {wire.LastRequest.Length} characters.");
        Assert.Equal(22000, history[1].Content.Length);
        Assert.Equal(11, result.Usage?.InputTokens);
        Assert.Equal(7, result.Usage?.OutputTokens);
    }

    [Fact]
    public async Task Executor_GivenLargeToolHistory_CompactsRepeatedReadReceiptsWithoutLosingLatestEvidence()
    {
        // Live trial 49758256951 accumulated dozens of reads on each repair. Replaying one
        // metadata message per old call still spends unbounded repeated-input tokens.
        using var wire = new MalformedBatch();
        using var client = new HttpClient(wire);
        var model = new DeepSeekChatModel(client,
            new DeepSeekModelProviderOptions(new Uri("https://example.invalid/"), "unused", TimeSpan.FromSeconds(5)));
        var history = new List<ChatMessage>();
        for (int index = 0; index < 60; index++)
        {
            var id = "read-" + index;
            var call = new ToolCall(id, "tool.repo-read",
                JsonSerializer.SerializeToElement(new { path = "src/app.rs", startLine = index + 1 }));
            history.Add(ChatMessage.Assistant("", [call]));
            history.Add(ChatMessage.Tool(id, new string('x', 22000)));
        }
        var latest = new ToolCall("fresh", "tool.repo-read", JsonSerializer.SerializeToElement(new { path = "src/main.rs" }));
        history.Add(ChatMessage.Assistant("", [latest]));
        history.Add(ChatMessage.Tool("fresh", "latest-source-evidence"));
        var request = new AgentExecutionRequest(Session, "preserve-frozen-task", "deepseek-chat", systemPrompt: "preserve-system",
            tools: [OfferedRead()], initialMessages: history, options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, MaxSteps = 1, MaxTotalTokens = 120000
            });
        await new AgentExecutor(model, new CountingToolInvoker()).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);
        using var body = JsonDocument.Parse(wire.LastRequest);
        var metadata = body.RootElement.GetProperty("messages").EnumerateArray()
            .Where(message => message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
                && content.GetString()!.StartsWith("Older tool metadata", StringComparison.Ordinal)).ToArray();
        var receipt = Assert.Single(metadata).GetProperty("content").GetString()!;
        Assert.Contains("src/app.rs", receipt, StringComparison.Ordinal);
        Assert.Contains("\"count\":60", receipt, StringComparison.Ordinal);
        Assert.Contains("latest-source-evidence", wire.LastRequest, StringComparison.Ordinal);
        Assert.Contains("preserve-frozen-task", wire.LastRequest, StringComparison.Ordinal);
        Assert.Contains("preserve-system", wire.LastRequest, StringComparison.Ordinal);
        Assert.True(wire.LastRequest.Length < 6000, $"Replayed {wire.LastRequest.Length} characters.");
        Assert.Equal(122, history.Count);
        Assert.Equal(22000, history[1].Content.Length);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Executor_GivenLargeToolHistory_RetainsLatestCompilerFeedbackUntilEdit(bool edit, bool distinctRange)
    {
        using var wire = new MalformedBatch();
        using var client = new HttpClient(wire);
        var model = new DeepSeekChatModel(client,
            new DeepSeekModelProviderOptions(new Uri("https://example.invalid/"), "unused", TimeSpan.FromSeconds(5)));
        var verify = new ToolDefinition("tool.verify", "verify", JsonSerializer.SerializeToElement(new { })) { IsVerification = true };
        var change = new ToolDefinition("tool.edit", "edit", JsonSerializer.SerializeToElement(new { })) { IsEdit = true };
        var read = OfferedRead();
        var history = new List<ChatMessage>();
        void Pair(ToolDefinition tool, string id, string text)
        {
            var arguments = JsonSerializer.SerializeToElement(new { startLine = distinctRange && id == "recent" ? 200 : 1 });
            history.Add(ChatMessage.Assistant("", [new ToolCall(id, tool.Name, arguments)]));
            history.Add(ChatMessage.Tool(id, text));
        }
        Pair(verify, "earlier", "obsolete-diagnostic");
        Pair(verify, "latest", "src/main.rs:28:37 E0308");
        Pair(edit ? change : read, "intermediate", new string('x', 10000));
        Pair(read, "recent", "source-observation");
        var request = new AgentExecutionRequest(Session, "resolve diagnostics", "deepseek-chat",
            tools: [read, change, verify], initialMessages: history, options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, ReserveVerificationTurn = true, MaxSteps = 1, MaxTotalTokens = 120000
            });
        var result = await new AgentExecutor(model, new CountingToolInvoker()).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);

        Assert.False(result.Succeeded);
        Assert.Contains("source-observation", wire.LastRequest, StringComparison.Ordinal);
        Assert.DoesNotContain("obsolete-diagnostic", wire.LastRequest, StringComparison.Ordinal);
        Assert.Equal(!edit, wire.LastRequest.Contains("src/main.rs:28:37 E0308", StringComparison.Ordinal));
        Assert.True(wire.LastRequest.Length < 8000);
        using var body = JsonDocument.Parse(wire.LastRequest);
        var offered = body.RootElement.GetProperty("tools").EnumerateArray()
            .Select(t => t.GetProperty("function").GetProperty("name").GetString()).ToArray();
        Assert.Contains("tool_edit", offered);
        Assert.Equal(edit || distinctRange, offered.Contains("tool_verify"));
        Assert.Equal(edit || distinctRange, offered.Contains("tool_repo-read"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Executor_GivenLargeToolHistory_RejectedEditRetainsCompilerObservationWithoutChangingToolBudget(bool rejected)
    {
        // Actual trial 49704421855 stopped after repeated patch-context-not-found results.
        // The projected transcript must keep the compiler counterexample until a real edit succeeds.
        var verify = new ToolDefinition("tool.verify", "verify", JsonSerializer.SerializeToElement(new { })) { IsVerification = true };
        var edit = new ToolDefinition("tool.edit", "edit", JsonSerializer.SerializeToElement(new { })) { IsEdit = true };
        var read = OfferedRead();
        var model = new RepairReplayModel([
            new ToolCall("verify", verify.Name, JsonSerializer.SerializeToElement(new { })),
            new ToolCall("edit", edit.Name, JsonSerializer.SerializeToElement(new { })),
            new ToolCall("large", read.Name, JsonSerializer.SerializeToElement(new { path = "src/app.rs", startLine = 1 })),
            new ToolCall("fresh", read.Name, JsonSerializer.SerializeToElement(new { path = "src/app.rs", startLine = 80 }))
        ]);
        var invoker = new RepairReplayInvoker(rejected);
        var request = new AgentExecutionRequest(Session, "resolve diagnostics", "deepseek-chat", tools: [verify, edit, read],
            options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, ReserveVerificationTurn = true, MaxSteps = 5,
                MaxTotalTokens = 120000, MaxConsecutiveToolFailures = 2
            });
        var result = await new AgentExecutor(model, invoker).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);
        Assert.Equal(5, model.Requests.Count);
        Assert.Equal(rejected, Assert.Single(result.Steps[1].ToolResults).IsError);
        var last = model.Requests[^1];
        Assert.Contains(last.Messages, m => m.Role == ChatRole.Tool && m.Content == "fresh-observation");
        Assert.Equal(rejected, last.Messages.Any(m => m.Role == ChatRole.Tool && m.Content == "compiler-counterexample"));
        Assert.DoesNotContain(last.Messages, m => m.Content.Length > 10000);
        Assert.Equal(3, last.Tools.Count);
    }

    private sealed class RepairReplayModel(IReadOnlyList<ToolCall> calls) : IChatModel
    {
        public List<ChatRequest> Requests { get; } = [];
        public ValueTask<ChatResponse> CompleteAsync(ChatRequest request, CapabilityContext context,
            CancellationToken cancellationToken)
        {
            var index = Requests.Count;
            Requests.Add(request);
            var message = index < calls.Count ? ChatMessage.Assistant("", [calls[index]]) : ChatMessage.Assistant("fixture-end");
            return ValueTask.FromResult(new ChatResponse(message, "deepseek-chat", "fixture"));
        }

        public async IAsyncEnumerable<StreamingChunk> StreamAsync(ChatRequest request, CapabilityContext context,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class RepairReplayInvoker(bool rejected) : IToolInvoker
    {
        public ValueTask<ToolResult> InvokeAsync(ToolCall call, CapabilityContext context, CancellationToken cancellationToken)
            => ValueTask.FromResult(call.Id switch
            {
                "verify" => ToolResult.Success(call.Id, "compiler-counterexample"),
                "edit" when rejected => ToolResult.Error(call.Id, "tool-error: InvalidOperationException: patch-context-not-found: stale range"),
                "edit" => ToolResult.Success(call.Id, "edited"),
                "large" => ToolResult.Success(call.Id, new string('x', 22000)),
                "fresh" => ToolResult.Success(call.Id, "fresh-observation"),
                _ => throw new InvalidOperationException("Unexpected fixture call.")
            });
    }

    [Fact]
    public async Task Executor_GivenLargeToolHistory_WithDistinctInspectionRanges_RequiresEditOrVerification()
    {
        var read = OfferedRead();
        var change = new ToolDefinition("tool.edit", "edit", JsonSerializer.SerializeToElement(new { })) { IsEdit = true };
        var history = new List<ChatMessage>();
        for (var index = 0; index < 12; index++)
        {
            var id = "read-" + index;
            var call = new ToolCall(id, read.Name,
                JsonSerializer.SerializeToElement(new { path = "src/app.rs", startLine = 1 + index * 20 }));
            history.Add(ChatMessage.Assistant("", [call]));
            history.Add(ChatMessage.Tool(id, "source-" + index));
        }
        var request = new AgentExecutionRequest(Session, "repair compiler diagnostics", "deepseek-chat",
            tools: [read, change], initialMessages: history, options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, ReserveVerificationTurn = true, MaxSteps = 1,
                MaxTotalTokens = 120000, MaxConsecutiveToolFailures = 2
            });
        var invoker = new CountingToolInvoker();
        var result = await new AgentExecutor(new ToolTurnModel([ReadCall()]), invoker).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);

        Assert.Empty(invoker.Names);
        Assert.False(result.Succeeded);
        Assert.Equal(AgentExecutionStatus.MaxStepsReached, result.Status);
        Assert.StartsWith("Max steps", result.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, AgentExecutionStatus.MaxStepsReached)]
    [InlineData(true, AgentExecutionStatus.Failed)]
    public async Task Executor_GivenLargeToolHistory_RejectsMixedInspectionWithoutRunningEdits(
        bool unauthorized, AgentExecutionStatus expected)
    {
        var change = new ToolDefinition("tool.edit", "edit", JsonSerializer.SerializeToElement(new { })) { IsEdit = true };
        var edit = new ToolCall("edit", change.Name, JsonSerializer.SerializeToElement(new { }));
        var archived = new ToolCall("prev", OfferedRead().Name, JsonSerializer.SerializeToElement(new { }));
        var request = new AgentExecutionRequest(Session, "resolve diagnostics", "deepseek-chat",
            tools: [OfferedRead(), change], initialMessages: [
                ChatMessage.Assistant("", [archived]), ChatMessage.Tool("prev", "first"),
                ChatMessage.Assistant("", [ReadCall()]), ChatMessage.Tool("read", "second")
            ], options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, ReserveVerificationTurn = true, MaxSteps = 1,
                MaxTotalTokens = 120000, MaxConsecutiveToolFailures = 2
            });
        // One invalid batch only. No successful answer or tool execution can occur.
        var invoker = new CountingToolInvoker();
        var model = new ToolTurnModel([edit, unauthorized ? UnofferedCall() : ReadCall()]);
        var result = await new AgentExecutor(model, invoker).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);
        Assert.Empty(invoker.Names);
        Assert.False(result.Succeeded);
        Assert.Equal(expected, result.Status);
        Assert.Empty(Assert.Single(result.Steps).ToolResults);
    }

    [Theory]
    [InlineData("correct", true)]
    [InlineData("repeat", false)]
    [InlineData("declare", false)]
    [InlineData("default", false)]
    [InlineData("limit", false)]
    [InlineData("closed", false)]
    [InlineData("mixed", false)]
    public async Task Executor_GivenLargeToolHistory_RejectsUnofferedBatchBeforeBoundedReselection(
        string mode, bool succeeds)
    {
        var edit = new ToolDefinition("factory.tool.apply-patch", "edit", JsonSerializer.SerializeToElement(new { })) { IsEdit = true };
        var change = new ToolCall("fresh", edit.Name, JsonSerializer.SerializeToElement(new { }));
        ToolCall[] sequence = mode == "declare" ? [UnofferedCall()] :
            [UnofferedCall(), mode == "repeat" ? UnofferedCall() : change];
        var replay = new RepairReplayModel(sequence);
        var request = new AgentExecutionRequest(Session, "repair", "deepseek-flash",
            tools: mode == "closed" ? [] : [edit], options: new AgentLoopOptions
            {
                EnforceToolAllowlist = true, ReserveVerificationTurn = true, MaxSteps = 5,
                AllowToolReselection = mode != "default", LedgerWindowTokens = 100000,
                MaxTotalTokens = 120000, MaxConsecutiveToolFailures = mode == "limit" ? 1 : 3
            });
        var invoker = new CountingToolInvoker();
        IChatModel model = mode == "mixed" ? new ToolTurnModel([change, UnofferedCall()]) : replay;
        var result = await new AgentExecutor(model, invoker).ExecuteAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None);
        Assert.Empty(result.Steps[0].ToolResults);
        Assert.Equal(succeeds, result.Succeeded);
        if (succeeds)
        {
            Assert.Equal(edit.Name, Assert.Single(invoker.Names));
            Assert.Equal(3, replay.Requests.Count);
            var correction = replay.Requests[1];
            Assert.Equal(edit.Name, Assert.Single(correction.Tools).Name);
            Assert.Contains("apply_patch", correction.Messages.Last().Content, StringComparison.Ordinal);
            Assert.DoesNotContain(correction.Messages, m => m.ToolCalls.Count != 0 ||
                m.Content.Contains("tool.other", StringComparison.Ordinal));
        }
        else
        {
            Assert.Empty(invoker.Names);
            Assert.Equal("tool-not-offered", result.Error);
            Assert.Equal(mode is "repeat" or "declare" or "mixed" ? 2 : 1, result.Steps.Count);
        }
    }

    private sealed class CountingToolInvoker(string? error = null) : IToolInvoker
    {
        public List<string> Names { get; } = [];
        public ValueTask<ToolResult> InvokeAsync(ToolCall call, CapabilityContext context,
            CancellationToken cancellationToken)
        {
            Names.Add(call.Name);
            return ValueTask.FromResult(error is null ? ToolResult.Success(call.Id, "ok") : ToolResult.Error(call.Id, error));
        }
    }

    private static ToolDefinition OfferedRead() =>
        new("tool.repo-read", "read", JsonSerializer.SerializeToElement(new { type = "object" }));

    private static ToolCall ReadCall() => new("read", "tool.repo-read", JsonSerializer.SerializeToElement(new { }));
    private static ToolCall UnofferedCall() => new("other", "tool.other", JsonSerializer.SerializeToElement(new { }));

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Dispatcher_GivenModelToolTurn_EnforcesOfferedSetBeforeAnyInvocation(int mode)
    {
        // 0: even a pinned capability is forbidden in a tool-free analytical invocation.
        // 1: a mixed batch is refused before the legitimate first call can have a side effect.
        // 2: a pinned and explicitly offered call is still executed normally.
        // 3: a real returned path refusal cannot be erased by a later model readiness message.
        var model = new ToolTurnModel(mode == 1 ? [ReadCall(), UnofferedCall()] : [ReadCall()]);
        var invoker = new CountingToolInvoker(mode == 3 ?
            "tool-error: InvalidOperationException: path-outside-worktree: private-path" : null);
        var store = new TestSessionStore();
        await store.SaveAsync(new SessionSnapshot(Session, new WorkflowId("workflow.linear"), SessionState.Editing,
            RepositoryPath: "repo", WorktreePath: string.Empty, UpdatedAtUtc: DateTimeOffset.UtcNow),
            CancellationToken.None);
        var services = new ServiceCollection();
        services.AddSingleton<IChatModel>(model);
        services.AddSingleton<IToolInvoker>(invoker);
        await using var provider = services.BuildServiceProvider();
        var builder = new WipBuilder(services);
        var registry = new LocalAgentProfileRegistry(_directory, Catalog, FactoryRolePack.Definitions);
        await registry.PublishAsync(FactoryRolePack.Profiles[0]);
        var traces = new LocalAgentSessionTraceStore(Path.Combine(_directory, "actual-tools"));
        var dispatcher = new FactoryAgentDispatcher(registry, FactoryRolePack.Definitions, Catalog,
            new AgentProfilePermissionResolver(),
            new WipRuntimeAgentExecutorPort(new WipRuntimeOrchestrator(store, new NoOpEventPublisher())),
            provider.GetRequiredService<IServiceScopeFactory>(), builder, traces);

        var result = await dispatcher.ExecuteWithOutputAsync(Dispatch() with
        {
            Tools = mode == 0 ? [] : [OfferedRead()]
        });

        var recorded = Assert.Single(await traces.QueryAsync(Dispatch().WorkItemId));
        Assert.Equal(invoker.Names.ToArray(), recorded.ToolNames.ToArray());
        if (mode == 3)
        {
            Assert.False(result.Result.Completed);
            Assert.False(result.Result.Retryable);
            Assert.Null(result.FinalContent);
            Assert.Equal("path-outside-worktree", result.Result.FailureReason);
            Assert.Contains("tool.repo-read/path-outside-worktree:1", recorded.Summary, StringComparison.Ordinal);
            Assert.DoesNotContain("private-path", recorded.Summary, StringComparison.Ordinal);
            Assert.Single(invoker.Names);
            return;
        }
        Assert.Equal(mode == 2, result.Result.Retryable);
        if (mode != 2)
        {
            Assert.Contains("reason=tool-not-offered", recorded.Summary, StringComparison.Ordinal);
            Assert.Contains("refusal=not-in-offered-set", recorded.Summary, StringComparison.Ordinal);
            Assert.Equal("tool-not-offered", result.Result.FailureReason);
        }
        if (mode == 2)
        {
            Assert.True(result.Result.Completed);
            Assert.Equal("done", result.FinalContent);
            Assert.Equal("tool.repo-read", Assert.Single(invoker.Names));
        }
        else
        {
            Assert.False(result.Result.Completed);
            Assert.Equal(nameof(AgentExecutionStatus.Failed), result.Result.FailureCategory);
            Assert.Null(result.FinalContent);
            Assert.Empty(invoker.Names);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StreamingExecutor_GivenStrictToolSet_RefusesMixedBatchAndAllowsOfferedCall(bool mixed)
    {
        var model = new ToolTurnModel(mixed ? [ReadCall(), UnofferedCall()] : [ReadCall()]);
        var invoker = new CountingToolInvoker();
        var executor = new AgentExecutor(model, invoker);
        var request = new AgentExecutionRequest(Session, "analyse", "deepseek-chat", tools: [OfferedRead()],
            options: new AgentLoopOptions { EnforceToolAllowlist = true });
        var events = new List<AgentStreamEvent>();
        await foreach (var item in executor.ExecuteStreamingAsync(request,
            new CapabilityContext(Session, WorktreePath: string.Empty), CancellationToken.None))
            events.Add(item);

        if (mixed)
        {
            Assert.Empty(invoker.Names);
            Assert.DoesNotContain(events, item => item.Kind == AgentStreamEventKind.ToolResult);
            Assert.Equal("tool-not-offered", events[^1].Result!.Error);
            Assert.Equal(AgentExecutionStatus.Failed, events[^1].Result!.Status);
        }
        else
        {
            Assert.Equal("tool.repo-read", Assert.Single(invoker.Names));
            Assert.Equal(AgentExecutionStatus.Completed, events[^1].Result!.Status);
        }
    }
}
