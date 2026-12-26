using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Wip.Abstractions.Identifiers;
using Wip.Factory.Adaptation;
using Wip.Factory.Contracts.Profiles;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Wip.Fanout;
using Wip.Runtime.Runtime;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

/// <summary>Rust web contract adapter. The host returns inert proposals only. A detached
/// controller owns qualification, product staging and acceptance, including the total budget.</summary>
internal sealed partial class WebProduction(JsonObject request, FactoryArtifactSession actors,
    string revision, string run, CancellationToken token)
{
    private readonly JsonObject artifacts = new();
    private readonly JsonArray events = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private string state = "hold";
    private string Contract => request.S("digest");
    private JsonArray Work => Read(request["docs"].S("contracts/work.json")).A("work");
    private JsonObject Plan => request["planning"].O("artifacts");

    internal static async Task<int> RunAsync(TextReader input, TextWriter output, TextWriter error)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1000));
            var policy = AdaptivePolicy.Load();
            var uri = new Uri(Environment.GetEnvironmentVariable("DEEPSEEK_BASE_URL") ?? "https://api.deepseek.com/v1/");
            Require(uri.Scheme == "https" && uri.Host == "api.deepseek.com" && uri.IsDefaultPort &&
                uri.UserInfo == "" && uri.PathAndQuery is "/" or "/v1" or "/v1/" && uri.Fragment == "");
            var options = new DeepSeekModelProviderOptions(new Uri(uri.AbsoluteUri.TrimEnd('/') + "/"),
                "env:DEEPSEEK_API_KEY", TimeSpan.FromSeconds(460), 0);
            var result = await ProduceAsync(Read(await input.ReadToEndAsync(timeout.Token)), options,
                new HttpClientHandler { AllowAutoRedirect = false }, Environment.GetEnvironmentVariable("GITHUB_SHA")!,
                Environment.GetEnvironmentVariable("GITHUB_RUN_ID")!, timeout.Token, policy);
            await output.WriteAsync(Encode(result));
            return FactoryCli.Ok;
        }
        catch (Exception)
        {
            await error.WriteLineAsync("web-production-refused");
            return FactoryCli.Refused;
        }
    }

    internal static async Task<JsonObject> ProduceAsync(JsonObject envelope, DeepSeekModelProviderOptions options,
        HttpMessageHandler handler, string revision, string run, CancellationToken token = default,
        AdaptivePolicy? policy = null, Func<string, string?>? keys = null)
    {
        var docs = envelope.O("docs");
        var parts = WebIntake.Inputs.Select(docs.S).ToArray();
        Require(!string.IsNullOrWhiteSpace(revision) && !string.IsNullOrWhiteSpace(run) && options.MaxTransientRetries == 0);
        Require(docs.Count == parts.Length && parts.All(x => x.Length > 0) && Hash(string.Concat(parts)) == envelope.S("digest"));
        WebIntake.Validate(Encoding.UTF8.GetBytes(parts[1]), Encoding.UTF8.GetBytes(parts[2]));
        Require(envelope["proof"].S("fixture") == "e6b7c86dd64f62eb6effdfa26094501d1ec48840" &&
            envelope["proof"].A("controls").Strings().SequenceEqual(["C01", "C02"]));
        var prefix = "Application class " + SupportedAppClass.RustWebLocal + "\nFrozen input " +
            envelope.S("digest") + "\n" + Encode(docs);
        await using var scope = new FactoryArtifactSession(prefix, options, handler,
            envelope.ContainsKey("dispatchCents") ? (int)envelope["dispatchCents"]! : 100,
            policy ?? AdaptivePolicy.Baseline, envelope.S("digest"), keys ?? Environment.GetEnvironmentVariable);
        return await new WebProduction(envelope, scope, revision, run, token).ExecuteAsync();
    }

    private void Event(string kind, object fields)
    {
        var record = Obj(fields);
        record["kind"] = kind;
        record["ms"] = clock.ElapsedMilliseconds;
        lock (events) events.Add(record);
    }

    private async Task<JsonObject> ExecuteAsync()
    {
        Event("admitted", new { fixture = request["proof"]!["fixture"], executor = "WipRuntimeOrchestrator" });
        try
        {
            LoadRegister();
            switch (request.S("event"))
            {
                case "plan": await PlanAsync(); break;
                case "design": await DesignAsync(); break;
                case "resolve-veto" when actors.Policy.PropagateVetoes: await DesignAsync(); break;
                case "amend": await AmendAsync(); break;
                case "implement": await ImplementAsync(); break;
                case "trace-change": await TraceAsync(); break;
                case "reassess": await ReassessAsync(); break;
                default: throw new InvalidDataException("unknown event");
            }
        }
        catch (Exception ex)
        {
            state = "hold";
            Event("fault", new { origin = "factory", message = ex is InvalidDataException ? ex.Message : "invalid artifact or dispatch failure" });
        }
        actors.RecordOutcome(request["work"]?.GetValue<string>() ?? "web-contract", state,
            Digest(Obj(new { revision, run, state, artifacts, ledger = Hash(actors.Meter.Ledger) })));
        return Obj(new
        {
            contract = Contract,
            factory = revision,
            run,
            state,
            accepted = false,
            events,
            artifacts,
            usage = actors.Meter.Summary(),
            ledger = actors.Meter.Ledger
        });
    }

    internal static AgentProfileDraft Profile(string role) =>
        role == "designer" ? FactoryRolePack.DesignerProfile :
            FactoryRolePack.Profiles.Single(x => x.DefinitionId.Value == "factory." + (role switch
            {
                "requirements" => "requirements-analyst",
                "strategic" => "strategic-architecture-analyst",
                "tactical" => "tactical-architecture-analyst",
                "implementation" or "test-engineering" => "implementations-analyst",
                "review" or "change-trace" => "review-analyst",
                "delivery-review" => "deliver-analyst",
                _ => throw new InvalidDataException()
            }));

    private async Task<JsonObject> Ask(string role, string task, JsonObject context, int limit,
        CancellationToken? cancellation = null, Action<JsonObject>? validate = null)
    {
        var profile = Profile(role);
        var projected = Project(role, context);
        var routing = actors.Policy.Routing;
        var router = new ModelRouter(routing);
        bool designVote = (task.EndsWith(Vote, StringComparison.Ordinal) ||
            task.EndsWith(OriginInstructions, StringComparison.Ordinal)) && context.ContainsKey("design");
        var review = designVote || role is "review" or "delivery-review" or "change-trace" || task.EndsWith(Vote, StringComparison.Ordinal) || context.ContainsKey("voteInstructions");
        var failures = context["diagnosis"] is JsonObject last
            ? request.A("findings").Count(f => JsonNode.DeepEquals(f!["case"], last["case"]) &&
                JsonNode.DeepEquals(f["invariant"], last["invariant"])) : 0;
        int retryLimit = actors.Policy.Comparison ? (role == "designer" || validate != null ? 5 : 2)
            : (role is "designer" or "delivery-review" ? 2 : 1);
        int? retry = null;
        int interventions = 0, errors = 0;
        bool consulted = false;
        while (true)
        {
            var route = router.Select(new(failures, errors, review, false, consulted, interventions));
            bool consult = route.Kind == RouteKind.Consultation;
            var input = consult ? Select(projected, ["item", "diagnosis", "gateDependencies"]) : projected;
            var prompt = consult
                ? "Suggest one discriminating check for the current failure. Return {advice:string}. No edits or verdict."
                : task;
            var version = route.Kind == RouteKind.Primary ? 1 : 2;
            if (version == 2) interventions++;
            Event(consult ? "consult-requested" : retry == null ? "requested" : "retry-requested", new
            {
                role, context = Digest(context), profile = profile.DefinitionId.Value,
                version, projection = Digest(input), model = route.Tariff.Model.Value, route = route.Kind.ToString()
            });
            var dispatch = new FactoryWorkDispatch(new SessionId("session-" + Guid.NewGuid().ToString("N")),
                new WorkItemId(request["work"]?.GetValue<string>() ?? "web-contract"), new StageName(role),
                profile.DefinitionId, new AgentProfileVersion(version), prompt, Tools: []);
            var turn = new FactoryInferenceLedger.Turn(role, actors.PrefixDigest, consult ? Math.Min(limit, 1200) : limit, retry, route) { DesignVote = designVote, Validate = validate ??
                    (designVote && actors.Policy.PropagateVetoes ? CheckOriginVote : null) };
            try
            {
                var result = await actors.InvokeAsync(profile, dispatch, input, turn, cancellation ?? token);
                Event(consult ? "consulted" : "generated", new { role, session = turn.Id, artifact = Digest(result) });
                if (!consult) return result;
                retry = null;
                consulted = true;
                failures = errors = 0;
                if (result["advice"] is JsonValue value && value.TryGetValue<string>(out var advice) &&
                    advice.Length is > 0 and <= 4096)
                {
                    projected = projected.DeepClone().AsObject();
                    projected["untrustedAdvisory"] = advice;
                }
            }
            catch (Exception ex) when (turn.Id > 0 && (turn.Truncated || ex is JsonException)
                && !(cancellation ?? token).IsCancellationRequested && errors < retryLimit)
            {
                retry = turn.Id;
                var reason = turn.Truncated ? "output-limit" : turn.InvalidArtifact ?? "invalid JSON";
                Event("reformat", new { role, session = retry, reason });
                if (turn.Truncated) limit = Math.Min(65536, 2 * limit);
                if (consult) { consulted = true; failures = errors = 0; continue; }
                errors++;
                task += "\nPrevious attempt failed (" + reason + "). Return a complete, concise JSON object only. Preserve all objections.";
            }
        }
    }
}
