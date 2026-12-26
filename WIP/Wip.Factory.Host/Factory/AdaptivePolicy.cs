using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Wip.Abstractions.Capabilities;
using Wip.Abstractions.Chat;
using Wip.Factory.Adaptation;
using Wip.Factory.Contracts.Identifiers;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal enum ContextMode { Baseline, Role, Dependencies, Incremental, Cached }
internal enum ScheduleMode { Fixed, Graph, Parallel, Adaptive }
internal enum MemoryScope { Off, Agent, Product, Domain, Factory }

internal sealed record AdaptivePolicy(RoutingPolicy Routing, ContextMode Context = ContextMode.Baseline,
    ScheduleMode Schedule = ScheduleMode.Fixed, int Workers = 1, MemoryScope Memory = MemoryScope.Off,
    string? Store = null, int ContextBudget = 1_048_576, string? EvidencePin = null, string? ReviewPin = null, bool TrialFormatLesson = false,
    bool PropagateVetoes = false, string? DecisionPin = null)
{
    // Only the sealed comparison entrypoint can enable recovery capacity.
    [JsonIgnore] internal bool Comparison { get; init; }
    internal int DispatchSeconds => Comparison ? 2000 : 1000;
    internal static AdaptivePolicy Baseline => new(RoutingPolicy.Default);
    internal static AdaptivePolicy Load()
    {
        var path = Environment.GetEnvironmentVariable("WIP_ADAPTIVE_POLICY");
        if (string.IsNullOrEmpty(path)) return Baseline;
        return Parse(File.ReadAllText(path));
    }

    internal static AdaptivePolicy Parse(string json)
    {
        var settings = new JsonSerializerOptions
        {
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowDuplicateProperties = false,
            Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
        };
        var policy = JsonSerializer.Deserialize<AdaptivePolicy>(json, settings)!;
        policy.Validate();
        return policy;
    }

    internal void Validate()
    {
        Routing.Validate();
        _ = ModelCatalog.Resolve(Routing.Primary.Model);
        if (Routing.Expert != null) _ = ModelCatalog.Resolve(Routing.Expert.Model);
        Require(Enum.IsDefined(Context) && Enum.IsDefined(Schedule) && Enum.IsDefined(Memory));
        Require(DecisionPin == null || PropagateVetoes && DecisionPin.Length == 64 && DecisionPin.All(char.IsAsciiHexDigitLower));
        Require(!PropagateVetoes || ReviewPin == null, "fresh reviews required");
        Require(ReviewPin == null || Store != null && Schedule != ScheduleMode.Fixed);
        Require(Workers is >= 1 and <= 8 && ContextBudget is > 0 and <= 1_048_576);
        Require(Store == null || Path.IsPathFullyQualified(Store));
        Require(Memory == MemoryScope.Off || Store != null);
        Require(!TrialFormatLesson || Memory == MemoryScope.Agent && EvidencePin == null);
    }
}

internal sealed record ProviderBinding(string Capability, Uri Endpoint, string KeyVariable, int Window);

internal static class ModelCatalog
{
    internal static ProviderBinding Resolve(ModelId id) => id.Value switch
    {
        "deepseek-flash" => new("model.deepseek", new("https://api.deepseek.com/v1/chat/completions"), "DEEPSEEK_API_KEY", 1_048_576),
        "glm-5.3" => new("model.zai", new("https://api.z.ai/api/paas/v4/chat/completions"), "ZAI_API_KEY", 1_000_000),
        "kimi-k3.1-pro" => new("model.moonshot", new("https://api.moonshot.ai/v1/chat/completions"), "MOONSHOT_API_KEY", 1_000_000),
        "deepseek-v4.1-pro" => throw new NotSupportedException("DeepSeek V4.1 Pro is a disabled stub."),
        _ => throw new InvalidDataException("model not admitted")
    };
}

/// <summary>One-shot, tool-free artifact requests. Vendor credentials never cross endpoints.</summary>
internal sealed class ArtifactChatModel(IChatModel flash, HttpClient client, Func<string, string?> key) : IChatModel
{
    public async ValueTask<ChatResponse> CompleteAsync(ChatRequest request, CapabilityContext context, CancellationToken token)
    {
        if (request.ModelId == "deepseek-flash") return await flash.CompleteAsync(request, context, token);
        var provider = ModelCatalog.Resolve(new(request.ModelId));
        Require(request.Tools.Count == 0 && request.Messages.All(m => m.Role is ChatRole.User or ChatRole.System));
        var secret = key(provider.KeyVariable);
        Require(!string.IsNullOrWhiteSpace(secret), "provider not configured");
        var payload = Obj(new
        {
            model = request.ModelId,
            messages = request.Messages.Select(m => new { role = m.Role == ChatRole.User ? "user" : "system", content = m.Content }),
            reasoning_effort = "high"
        });
        if (request.ModelId == "glm-5.3") payload["thinking"] = Obj(new { type = "enabled" });
        using var message = new HttpRequestMessage(HttpMethod.Post, provider.Endpoint) { Content = JsonContent.Create(payload) };
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        using var response = await client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, token);
        var body = Read(await response.Content.ReadAsStringAsync(token));
        var usage = body.O("usage");
        return new ChatResponse(ChatMessage.Assistant(body.A("choices")[0]!["message"].S("content")),
            body.S("model"), provider.Capability,
            new ModelProviderUsage((int)usage["prompt_tokens"]!, (int)usage["completion_tokens"]!));
    }

    public IAsyncEnumerable<StreamingChunk> StreamAsync(ChatRequest request, CapabilityContext context, CancellationToken token)
        => throw new NotSupportedException("sealed artifacts require one complete object");
}
