using System.Net;
using System.Text.Json.Nodes;
using Wip.Factory.Adaptation;
using Wip.Factory.Host.Factory;
using Xunit;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Tests;

public partial class WebProductionTests
{
    private static readonly ModelTariff Glm = new(new("glm-5.3"), 10, 200, 900);
    private static readonly ModelTariff Kimi = new(new("kimi-k3.1-pro"), 15, 300, 1200);

    private sealed class Vendor(params string[] replies) : HttpMessageHandler
    {
        internal List<(string Host, string? Key, JsonObject Body)> Calls { get; } = [];
        internal int Peak;
        private int current;
        internal int WaitForReviewers = 1;
        private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool Mismatch;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken token)
        {
            var payload = Read(await message.Content!.ReadAsStringAsync(token));
            string content;
            bool review;
            lock (Calls)
            {
                content = replies[Calls.Count];
                Calls.Add((message.RequestUri!.Host, message.Headers.Authorization?.Parameter, payload));
                Peak = Math.Max(Peak, ++current);
                review = replies.Length == 6 && Calls.Count > 3;
                if (review && current == WaitForReviewers) ready.TrySetResult();
            }
            try
            {
                if (review) await ready.Task.WaitAsync(TimeSpan.FromSeconds(8), token);
            }
            finally { lock (Calls) current--; }
            var usage = Obj(new { prompt_tokens = 100, completion_tokens = 20 });
            if (payload.S("model") == "glm-5.3") usage["prompt_tokens_details"] = Obj(new { cached_tokens = 70 });
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(Encode(Obj(new
                {
                    model = Mismatch ? "unknown" : payload.S("model"),
                    choices = new[] { new { finish_reason = content == "<truncated>" ? "length" : "stop", message = new { role = "assistant", content } } },
                    usage
                })))
            };
        }
    }

    private static Task<JsonObject> Dispatch(JsonObject input, Vendor vendor, AdaptivePolicy policy) =>
        WebProduction.ProduceAsync(input, Options, vendor, "commit", "trial", policy: policy, keys: s => "mock-" + s);

    [Fact]
    public async Task Adaptive_GivenMissingScreensAndTruncation_RepairsOnlyInvalidCalls()
    {
        var input = PlanResponses();
        var vendor = new Vendor(input[0], input[1], "{}", input[2], "<truncated>", Yes, Yes, Yes);
        var result = await Dispatch(Input(), vendor, new(new(1, RoutingMode.Economy, Glm), ContextMode.Cached));
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        Assert.Equal(8, vendor.Calls.Count);
        Assert.Contains("missing system", Encode(vendor.Calls[3].Body));
        Assert.Equal(16384, (int)vendor.Calls[4].Body["max_tokens"]!);
        Assert.Equal(32768, (int)vendor.Calls[5].Body["max_tokens"]!);
        var rows = result.S("ledger").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(s => Read(s).O("data")).ToArray();
        Assert.Equal("failed", rows[6].S("status"));
        Assert.Equal("output-limit", rows[10].S("error"));
        Assert.Equal(5, (int)rows[11]["retryOf"]!);
        Assert.Equal(0, (int)result["usage"]!["unpriced"]!);
    }

    private sealed class Refusal : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.PaymentRequired)
            {
                Content = new StringContent("Insufficient Balance sensitive echoed data")
            });
    }

    [Fact]
    public async Task Adaptive_GivenRefusal_RetainsReservationAndRedactsBody()
    {
        var output = await WebProduction.ProduceAsync(Implementation(), Options, new Refusal(), "commit", "trial");
        var finish = Read(output.S("ledger").Split('\n')[2]).O("data");
        Assert.Equal(402, (int)finish["httpStatus"]!);
        Assert.Equal("insufficient balance", finish.S("category"));
        Assert.DoesNotContain("sensitive echoed data", Encode(output));
        Assert.Equal(1, (int)output["usage"]!["unpriced"]!);
    }

    [Fact]
    public async Task Adaptive_GivenIndependentReview_UsesSeparateKeysAndTariffs()
    {
        var vendor = new Vendor(Edit, Approved);
        var output = await Dispatch(Implementation(), vendor, new(new(1, RoutingMode.Economy, Glm, Kimi,
            ExpertReview: true), ContextMode.Dependencies));
        Assert.True(output.S("state") == "build-pending", Encode(output["events"]));
        Assert.Equal(("api.z.ai", "mock-ZAI_API_KEY"), (vendor.Calls[0].Host, vendor.Calls[0].Key));
        Assert.Equal(("api.moonshot.ai", "mock-MOONSHOT_API_KEY"), (vendor.Calls[1].Host, vendor.Calls[1].Key));
        Assert.Equal("enabled", vendor.Calls[0].Body["thinking"].S("type"));
        Assert.Null(vendor.Calls[1].Body["thinking"]);
        Assert.DoesNotContain("missing entry", Encode(vendor.Calls[1].Body));
        Assert.DoesNotContain("mock-", Encode(output));
        Assert.Equal(70L, (long)output["usage"]!["hit"]!);
        Assert.Equal(130L, (long)output["usage"]!["miss"]!);
        Assert.Equal("0.0000787", output["usage"].S("estimateLowUSD"));
        Assert.False((bool)output["accepted"]!);
    }

    [Theory]
    [InlineData(RoutingMode.Consult)]
    [InlineData(RoutingMode.Sticky)]
    [InlineData(RoutingMode.Expert)]
    public async Task Adaptive_GivenFailure_ContainsIntervention(RoutingMode mode)
    {
        var vendor = mode == RoutingMode.Consult
            ? new Vendor("{", """{"advice":"check entry"}""", Edit, Approved)
            : new Vendor("{", Edit, Approved);
        var output = await Dispatch(Implementation(), vendor, new(new(1, mode, Glm, Kimi), ContextMode.Cached));
        Assert.True(output.S("state") == "build-pending", Encode(output["events"]));
        Assert.Single(output.A("events"), e => e.S("kind") == "generated" && e.S("role") == "implementation");
        var models = vendor.Calls.Select(x => x.Body.S("model")).ToArray();
        Assert.Equal(Kimi.Model.Value, models[1]);
        Assert.Equal(mode == RoutingMode.Expert ? Kimi.Model.Value : Glm.Model.Value, models.Last());
        if (mode == RoutingMode.Consult)
        {
            Assert.Equal(Glm.Model.Value, models[2]);
            Assert.Equal(1200, (int)vendor.Calls[1].Body["max_tokens"]!);
            Assert.Contains("check entry", Encode(vendor.Calls[2].Body));
            Assert.DoesNotContain("check entry", Encode(vendor.Calls[3].Body));
        }
    }

    [Fact]
    public async Task Adaptive_GivenWrongModelOrStub_FailsClosed()
    {
        var vendor = new Vendor(Edit) { Mismatch = true };
        var output = await Dispatch(Implementation(), vendor, new(new(1, RoutingMode.Economy, Glm)));
        Assert.Equal("hold", output.S("state"));
        Assert.Equal(1, (int)output["usage"]!["unpriced"]!);
        Assert.NotEqual("0", output["usage"].S("heldUSD"));
        Assert.Throws<NotSupportedException>(() => ModelCatalog.Resolve(new("deepseek-v4.1-pro")));
        Assert.Throws<InvalidDataException>(() => ModelCatalog.Resolve(new("invented")));
        Assert.Single(vendor.Calls);
    }

    [Theory]
    [InlineData(0, 0, 1)]
    [InlineData(1, 1, 1)]
    [InlineData(2, 2, 2)]
    [InlineData(3, 3, 3)]
    [InlineData(4, 3, 3)]
    public async Task Adaptive_GivenPlan_PreservesGatesAndLedger(int context, int schedule, int workers)
    {
        var vendor = new Vendor(PlanResponses()) { WaitForReviewers = workers };
        var output = await Dispatch(Input(), vendor, new(new(1, RoutingMode.Economy, Glm),
            (ContextMode)context, (ScheduleMode)schedule, workers));
        Assert.True(output.S("state") == "design-approved", Encode(output["events"]));
        Assert.Equal(workers, vendor.Peak);
        Assert.Equal(6, vendor.Calls.Count);
        Assert.All(vendor.Calls, x => Assert.Null(x.Body["tools"]));
        var head = new string('0', 64);
        foreach (var row in output.S("ledger").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Read))
        {
            Assert.Equal(head, row.S("previous"));
            head = Digest(Arr([JsonValue.Create(head), row["data"]]));
            Assert.Equal(head, row.S("digest"));
        }
        Assert.Equal(head, output["usage"].S("head"));
        Assert.False((bool)output["accepted"]!);
    }
}
