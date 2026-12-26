using System.Diagnostics;
using Wip.Factory.Adaptation;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

/// <summary>One sealed dispatch with isolated per-call state and atomic reservations. Reserve against actual serialized provider requests,
/// including retries. Missing or invalid usage retains the entire reservation.</summary>
internal sealed class FactoryInferenceLedger : DelegatingHandler
{
    private readonly object sync = new();
    private readonly AsyncLocal<Turn?> active = new();
    private readonly AdaptivePolicy policy;
    private int issued;
    private TaskCompletionSource settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal sealed class Turn(string role, string prefix, int limit, int? retry, ModelRoute route)
    {
        internal readonly string Role = role;
        internal readonly string Prefix = prefix;
        internal readonly int Limit = limit;
        internal readonly int? Retry = retry;
        internal readonly ModelRoute Route = route;
        internal string Failure = "model dispatch failed";
        internal int Id;
        internal long Refund;
        internal int Reused;
        internal bool Truncated;
        internal bool DesignVote;
        internal Action<JsonObject>? Validate;
        internal string? InvalidArtifact;
        internal int ContextBytes;
        internal string[] Lessons = [];
        internal JsonObject? Pending;
    }
    internal void Begin(Turn turn) => active.Value = turn;
    internal HashSet<string> Lessons { get; } = [];
    private readonly long budget;
    private readonly StringBuilder rows = new();
    private readonly string journal;
    private readonly List<JsonObject> completed = [];
    private string head = new('0', 64);
    private long spent;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    internal int MaxCalls => policy.Comparison ? (policy.PropagateVetoes ? 48 : 24) : 14;
    internal int Count { get { lock (sync) return issued; } }
    internal string Ledger => rows.ToString();

    internal FactoryInferenceLedger(HttpMessageHandler inner, string path, int cents, AdaptivePolicy policy) : base(inner)
    {
        Require(cents is > 0 and <= 100);
        this.policy = policy;
        var primary = policy.Routing.Primary;
        journal = path;
        budget = cents * 10_000_000L;
        var header = Obj(new
        {
            version = policy == AdaptivePolicy.Baseline ? 1 : 2,
            model = primary.Model.Value,
            budgetNano = budget,
            maxCalls = MaxCalls,
            rates = new[] { primary.Cached, primary.Fresh, primary.Output },
            window = Math.Min(policy.ContextBudget, ModelCatalog.Resolve(primary.Model).Window)
        });
        if (policy != AdaptivePolicy.Baseline) header["routing"] = Obj(policy.Routing);
        Append(header);
    }

    private void Append(JsonObject data)
    {
        var digest = Digest(Arr([JsonValue.Create(head), data]));
        var line = Encode(Obj(new { previous = head, digest, data })) + "\n";
        using var file = new FileStream(journal, FileMode.Append, FileAccess.Write, FileShare.None);
        file.Write(Encoding.UTF8.GetBytes(line));
        file.Flush(true);
        rows.Append(line);
        head = digest;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var payload = Read(await request.Content!.ReadAsStringAsync(token));
        var turn = active.Value ?? throw new InvalidOperationException();
        var rate = turn.Route.Tariff;
        var modelId = rate.Model.Value;
        var binding = ModelCatalog.Resolve(rate.Model);
        var limit = turn.Limit;
        Require(payload.S("model") == modelId && turn.Id == 0 && payload["tools"] is null);
        if (modelId != "deepseek-flash") Require(request.RequestUri == binding.Endpoint);
        payload["max_tokens"] = limit;
        if (modelId == "deepseek-flash")
        {
            payload["response_format"] = Obj(new { type = "json_object" });
            if (policy.Routing.ThinkingExpert && turn.Route.Kind != RouteKind.Primary)
                payload["thinking"] = Obj(new { type = "enabled" });
        }
        string body = Encode(payload);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        int upper = Encoding.UTF8.GetByteCount(body) + 1024;
        long reserve = 2 * rate.Cost(0, upper, limit);
        var window = Math.Min(policy.ContextBudget, binding.Window);
        int id;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            Task change;
            lock (sync)
            {
                if (upper + limit > window || issued >= MaxCalls || elapsed.Elapsed.TotalSeconds >= policy.DispatchSeconds)
                {
                    turn.Failure = upper + limit > window ? "context bound exceeded" : "budget exhausted";
                    throw new InvalidDataException(turn.Failure);
                }
                if (spent + reserve <= budget)
                {
                    turn.Failure = "provider or usage failure";
                    id = turn.Id = ++issued;
                    var reservation = Obj(new
                    {
                        @event = "reserve",
                        id,
                        role = turn.Role,
                        retryOf = turn.Retry,
                        prefix = turn.Prefix,
                        request = Hash(body),
                        model = modelId,
                        started = DateTimeOffset.UtcNow.ToString("O"),
                        reservedNano = reserve,
                        maxInput = upper,
                        maxOutput = limit
                    });
                    if (policy != AdaptivePolicy.Baseline)
                    {
                        reservation["route"] = turn.Route.Kind.ToString();
                        reservation["contextBytes"] = turn.ContextBytes;
                        reservation["reusedFrames"] = turn.Reused;
                        reservation["lessons"] = Arr(turn.Lessons.Select(s => JsonValue.Create(s)));
                        Lessons.UnionWith(turn.Lessons);
                    }
                    Append(reservation);
                    spent += reserve;
                    turn.Pending = Obj(new { @event = "finish", id, status = "failed" });
                    break;
                }
                // A sibling's temporary reservation may be released when its usage is committed.
                // Wait without consuming a call or reserving funds. Recheck under the same lock.
                if (!policy.Comparison || issued == completed.Count)
                {
                    turn.Failure = "budget exhausted";
                    throw new InvalidDataException(turn.Failure);
                }
                change = settled.Task;
            }
            await change.WaitAsync(token);
        }
        var timer = Stopwatch.StartNew();
        HttpResponseMessage response;
        try { response = await base.SendAsync(request, token); }
        catch (HttpRequestException ex)
        {
            turn.Pending["transport"] = ex.HttpRequestError.ToString();
            throw;
        }
        try
        {
            turn.Pending["httpStatus"] = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                // Store only an allowlisted class. The vendor may echo private request content.
                await response.Content.LoadIntoBufferAsync(64 * 1024, token);
                var detail = await response.Content.ReadAsStringAsync(token);
                string[] classes = ["insufficient balance", "invalid api key", "model not found",
                    "response_format", "temperature", "thinking", "rate limit", "max_tokens", "context length"];
                turn.Pending["category"] = classes.FirstOrDefault(c => detail.Contains(c, StringComparison.OrdinalIgnoreCase))
                    ?? "provider refusal";
                response.EnsureSuccessStatusCode();
            }
            turn.Pending["stage"] = "decode";
            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, token);
            var root = Read(await response.Content.ReadAsStringAsync(token));
            turn.Pending["stage"] = "model";
            var model = root.S("model");
            Require(model == modelId || modelId == "deepseek-flash" &&
                model is "deepseek-v4-flash" or "deepseek-v4.1-flash" or "deepseek-v4.1-flash-1214");
            turn.Pending["stage"] = "usage";
            var u = root.O("usage");
            int input = (int)u["prompt_tokens"]!, output = (int)u["completion_tokens"]!;
            bool flash = modelId == "deepseek-flash";
            var cached = flash ? u["prompt_cache_hit_tokens"] : u["prompt_tokens_details"]?["cached_tokens"] ?? u["cached_tokens"];
            int hit = cached == null && !flash ? 0 : (int)cached!;
            int miss = flash ? (int)u["prompt_cache_miss_tokens"]! : input - hit;
            Require(hit >= 0 && miss >= 0 && (long)hit + miss == input && input > 0 && input <= upper
                && output >= 0 && output <= limit);
            long low = rate.Cost(hit, miss, output);
            turn.Refund = reserve - 2 * low;
            turn.Pending = Obj(new
            {
                @event = "finish",
                id,
                status = "failed",
                returnedModel = model,
                input,
                hit,
                miss,
                output,
                estimateLowNano = low,
                estimateHighNano = low * 2,
                elapsedMs = timer.ElapsedMilliseconds
            });
            if (policy != AdaptivePolicy.Baseline) turn.Pending["cacheReported"] = cached != null;
            Require(root.A("choices").Count == 1);
            var reason = root["choices"]![0].S("finish_reason");
            turn.Truncated = reason == "length";
            if (turn.Truncated) turn.Failure = "output limit reached";
            turn.Pending["stop"] = reason == "stop" ? "complete" : turn.Truncated ? "length" : "other";
            Require(reason == "stop", turn.Failure);
            return response;
        }
        catch { response.Dispose(); throw; }
    }

    internal void Finish(Turn turn, JsonObject? artifact, string error)
    {
        active.Value = null;
        if (turn.Pending is not { } pending) return;
        lock (sync)
        {
            pending["finished"] = DateTimeOffset.UtcNow.ToString("O");
            if (artifact is null) pending["error"] = turn.Truncated ? "output-limit" : turn.InvalidArtifact ?? error;
            else
            {
                pending["status"] = "succeeded";
                pending["result"] = Digest(artifact);
            }
            Append(pending);
            pending["model"] = turn.Route.Tariff.Model.Value;
            pending["role"] = turn.Role;
            pending["retry"] = turn.Retry is not null;
            completed.Add(pending);
            spent -= turn.Refund;
            settled.TrySetResult();
            settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
            turn.Pending = null;
        }
    }

    internal JsonObject Summary()
    {
        long Sum(string key, Func<JsonObject, bool>? predicate = null) =>
            completed.Where(predicate ?? (_ => true)).Sum(x => x[key]?.GetValue<long>() ?? 0L);
        string Usd(long n) => (n / 1_000_000_000m).ToString(CultureInfo.InvariantCulture);
        long high = Sum("estimateHighNano");
        var roles = completed.GroupBy(r => r.S("role")).ToDictionary(g => g.Key, g => new
        {
            calls = g.Count(),
            succeeded = g.Count(r => r.S("status") == "succeeded"),
            failed = g.Count(r => r.S("status") == "failed"),
            unresolved = 0
        });
        var summary = Obj(new
        {
            head,
            model = policy.Routing.Primary.Model.Value,
            sessions = Count,
            roles,
            remainingUSD = Usd(budget - spent),
            unpriced = completed.Count(x => x["input"] is null),
            heldUSD = Usd(spent - high),
            providerUSD = (string?)null,
            estimateLowUSD = Usd(Sum("estimateLowNano")),
            estimateHighUSD = Usd(high),
            retryHighUSD = Usd(Sum("estimateHighNano", x => (bool)x["retry"]!)),
            failedHighUSD = Usd(Sum("estimateHighNano", x => x.S("status") == "failed")),
            input = Sum("input"),
            hit = Sum("hit"),
            miss = Sum("miss"),
            output = Sum("output"),
            elapsedMs = Sum("elapsedMs")
        });
        if (policy != AdaptivePolicy.Baseline)
        {
            summary["wallMs"] = elapsed.ElapsedMilliseconds;
            summary["models"] = Obj(completed.GroupBy(x => x.S("model")).ToDictionary(g => g.Key, g => new
            {
                calls = g.Count(),
                hit = Sum("hit", x => x.S("model") == g.Key),
                input = Sum("input", x => x.S("model") == g.Key),
                output = Sum("output", x => x.S("model") == g.Key),
                highNano = Sum("estimateHighNano", x => x.S("model") == g.Key)
            }));
        }
        return summary;
    }
}
