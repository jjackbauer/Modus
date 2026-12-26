using System.Diagnostics;
using System.Text.Json.Nodes;
using Wip.Factory.Adaptation;
using Wip.Runtime.Runtime;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

/// <summary>One serialized design-stage comparison. No product execution, promotion or release authority.</summary>
internal static class AdaptiveExperiment
{
    internal static IEnumerable<(string Arm, AdaptivePolicy Policy)> Arms(string store)
    {
        var baseline = AdaptivePolicy.Baseline with { Comparison = true };
        var routing = baseline.Routing with
        {
            Mode = RoutingMode.Consult, Expert = baseline.Routing.Primary, ExpertReview = true, ThinkingExpert = true
        };
        var memory = baseline with { Store = store, Memory = MemoryScope.Agent, TrialFormatLesson = true };
        yield return ("context", baseline with { Context = ContextMode.Cached });
        yield return ("memory", memory);
        yield return ("baseline", baseline);
        yield return ("scheduler", baseline with { Schedule = ScheduleMode.Adaptive, Workers = 3 });
        yield return ("router", baseline with { Routing = routing });
        yield return ("combined", memory with { Context = ContextMode.Cached, Routing = routing,
            Schedule = ScheduleMode.Adaptive, Workers = 3 });
    }

    internal static AdaptivePolicy ImplementationPolicy(JsonObject request)
    {
        var plan = request.O("planning");
        var data = plan.O("artifacts");
        var register = request.O("decisionRegister");
        Require(request.S("event") == "implement" && plan.S("state") == "design-approved" &&
            plan.S("contract") == request.S("digest") && request.S("designPin") == data.S("approvedSnapshot") &&
            request.S("approvalPin") == data.S("approvedDecisions") &&
            JsonNode.DeepEquals(data["decisionRegister"], register) &&
            request.O("scope").A("owned").Count > 0 && !request.ContainsKey("replan"),
            "registered implementation requires bound design, decisions and ownership");
        return AdaptivePolicy.Baseline with { Comparison = true, PropagateVetoes = true,
            DecisionPin = Digest(register), Context = ContextMode.Cached };
    }

    internal static async Task<int> RunAsync(TextReader input, TextWriter output, TextWriter error)
    {
        try
        {
            var request = Read(await input.ReadToEndAsync());
            bool resolve = request.S("event") == "resolve-veto";
            bool implement = request.S("event") == "implement";
            Require(implement || ((resolve || request.S("event") == "design") &&
                request["planning"]!["artifacts"].A("reviews").Count == 0));
            // A repair is one dispatch. Never multiply its ceiling by the comparison arm count.
            Require((int)request["dispatchCents"]! > 0 && (int)request["dispatchCents"]! <= (resolve || implement ? 95 : 45) &&
                Digest(request) == Environment.GetEnvironmentVariable("WIP_TRIAL_INPUT_SHA256"));
            var revision = Environment.GetEnvironmentVariable("GITHUB_SHA")!;
            var run = Environment.GetEnvironmentVariable("GITHUB_RUN_ID")!;
            Require(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEEPSEEK_API_KEY")));
            var uri = new Uri(Environment.GetEnvironmentVariable("DEEPSEEK_BASE_URL")!);
            Require(uri.Scheme == "https" && uri.Host == "api.deepseek.com" && uri.IsDefaultPort &&
                uri.UserInfo == "" && uri.PathAndQuery is "/" or "/v1" or "/v1/" && uri.Fragment == "");
            var options = new DeepSeekModelProviderOptions(new Uri(uri.AbsoluteUri.TrimEnd('/') + "/"),
                "env:DEEPSEEK_API_KEY", TimeSpan.FromSeconds(460), 0);
            var root = Directory.CreateTempSubdirectory("wip-trial-");
            var results = new JsonObject();
            // Keep time to serialize the partial receipts before the transport timeout.
            using var series = new CancellationTokenSource(TimeSpan.FromSeconds(6000));
            try
            {
                IEnumerable<(string, AdaptivePolicy)> jobs = implement
                    ? [("implementation", ImplementationPolicy(request))]
                    : resolve
                    ? [("resolution", AdaptivePolicy.Baseline with { Comparison = true, PropagateVetoes = true,
                        DecisionPin = request["decisionRegister"] is { } spec ? Digest(spec) : null,
                        Context = ContextMode.Cached, Schedule = ScheduleMode.Adaptive, Workers = 3 })]
                    : Arms(root.FullName);
                foreach (var (arm, policy) in jobs)
                {
                    if (series.IsCancellationRequested) break;
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(series.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(policy.DispatchSeconds));
                    var watch = Stopwatch.StartNew();
                    var result = await WebProduction.ProduceAsync(request.DeepClone().AsObject(), options,
                        new HttpClientHandler { AllowAutoRedirect = false }, revision, run, timeout.Token, policy);
                    result["wallMs"] = watch.ElapsedMilliseconds;
                    results[arm] = result;
                    if ((int)result["usage"]!["unpriced"]! != 0 || (int)result["usage"]!["sessions"]! == 0) break;
                }
                await output.WriteAsync(Encode(Obj(new { revision, run, input = Digest(request), results })));
                return FactoryCli.Ok;
            }
            finally { root.Delete(true); }
        }
        catch (Exception)
        {
            await error.WriteLineAsync("trial-refused");
            return FactoryCli.Refused;
        }
    }
}
