using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

/// <summary>One sequential, sealed dispatch. Reserve against actual serialized provider requests,
/// including retries. Missing or invalid usage retains the entire reservation.</summary>
internal sealed class FactoryInferenceLedger : DelegatingHandler
{
    private const int Window = 1_048_576;
    private const string Model = "deepseek-flash";
    private readonly long budget;
    private readonly StringBuilder rows = new();
    private readonly string journal;
    private readonly List<JsonObject> completed = [];
    private string head = new('0', 64);
    private JsonObject? pending;
    private long spent;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    internal int Count => completed.Count;
    internal string Role { get; set; } = "";
    internal int Limit { get; set; }
    internal int? Retry { get; set; }
    internal string Prefix { get; set; } = "";
    internal string Failure { get; private set; } = "model dispatch failed";
    internal string Ledger => rows.ToString();

    internal FactoryInferenceLedger(HttpMessageHandler inner, string path, int cents) : base(inner)
    {
        Require(cents is > 0 and <= 100);
        journal = path;
        budget = cents * 10_000_000L;
        Append(Obj(new
        {
            version = 1,
            model = Model,
            budgetNano = budget,
            maxCalls = 14,
            rates = new[] { 3, 150, 600 },
            window = Window
        }));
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
        Require(payload.S("model") == Model && pending is null && payload["tools"] is null);
        payload["max_tokens"] = Limit;
        payload["response_format"] = Obj(new { type = "json_object" });
        string body = Encode(payload);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        int upper = Encoding.UTF8.GetByteCount(body) + 1024;
        long reserve = 300L * upper + 1200L * Limit;
        if (upper + Limit > Window || Count >= 14 || elapsed.Elapsed.TotalSeconds >= 1000 || spent + reserve > budget)
        {
            Failure = upper + Limit > Window ? "context bound exceeded" : "budget exhausted";
            throw new InvalidDataException(Failure);
        }
        Failure = "provider or usage failure";
        var id = Count + 1;
        Append(Obj(new
        {
            @event = "reserve",
            id,
            role = Role,
            retryOf = Retry,
            prefix = Prefix,
            request = Hash(body),
            model = Model,
            started = DateTimeOffset.UtcNow.ToString("O"),
            reservedNano = reserve,
            maxInput = upper,
            maxOutput = Limit
        }));
        spent += reserve;
        pending = Obj(new { @event = "finish", id, status = "failed" });
        var timer = Stopwatch.StartNew();
        var response = await base.SendAsync(request, token);
        try
        {
            response.EnsureSuccessStatusCode();
            await response.Content.LoadIntoBufferAsync(8 * 1024 * 1024, token);
            var root = Read(await response.Content.ReadAsStringAsync(token));
            var model = root.S("model");
            Require(model is Model or "deepseek-v4-flash" or "deepseek-v4.1-flash" or "deepseek-v4.1-flash-1214");
            var u = root.O("usage");
            int input = (int)u["prompt_tokens"]!, hit = (int)u["prompt_cache_hit_tokens"]!,
                miss = (int)u["prompt_cache_miss_tokens"]!, output = (int)u["completion_tokens"]!;
            Require(hit >= 0 && miss >= 0 && (long)hit + miss == input && input > 0 && input <= upper
                && output >= 0 && output <= Limit);
            long low = 3L * hit + 150L * miss + 600L * output;
            spent -= reserve - 2 * low;
            pending = Obj(new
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
            Require(root.A("choices").Count == 1 && root["choices"]![0].S("finish_reason") == "stop");
            return response;
        }
        catch { response.Dispose(); throw; }
    }

    internal void Finish(JsonObject? artifact, string error)
    {
        if (pending is null) return;
        pending["finished"] = DateTimeOffset.UtcNow.ToString("O");
        if (artifact is null) pending["error"] = error;
        else
        {
            pending["status"] = "succeeded";
            pending["result"] = Digest(artifact);
        }
        Append(pending);
        pending["role"] = Role;
        pending["retry"] = Retry is not null;
        completed.Add(pending);
        pending = null;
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
        return Obj(new
        {
            head,
            model = Model,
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
    }
}
