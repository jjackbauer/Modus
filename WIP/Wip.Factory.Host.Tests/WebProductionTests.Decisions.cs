using System.Text.Json.Nodes;
using Wip.Factory.Host.Factory;
using Wip.Factory.Core.Decisions;
using Wip.Factory.Contracts.Identifiers;
using Xunit;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Tests;

public partial class WebProductionTests
{
    private static JsonObject Registered()
    {
        var input = Seed();
        var spec = Read("""
            {"version":1,"decisions":[
              {"id":"flow","revision":1,"choice":"Define a transition","rationale":"Recover after interruption",
               "cases":["C"],"dependsOn":[],"invariants":[
                 {"id":"transition","origin":"architecture","field":"protocol","kind":"SameRow","args":["repaired","transition"]},
                 {"id":"storage","origin":"architecture","field":"storage","kind":"PinnedSection","args":[]}]},
              {"id":"landing","revision":3,"choice":"Stable home","rationale":"Links survive retries",
               "cases":["B"],"dependsOn":["flow"],"invariants":[
                 {"id":"unique","origin":"design","field":"screens","kind":"Unique","args":["id"]},
                 {"id":"route","origin":"design","field":"screens","kind":"RowEquals","args":["id","home","route","/"]}]}]}
            """);
        spec["contract"] = input.S("digest");
        spec["decisions"]![0]!["invariants"]![1]!["args"] = new JsonArray(Digest(new JsonArray("a")));
        input["decisionRegister"] = spec;
        return input;
    }

    private static AdaptivePolicy Pin(JsonObject input) => Routed with { DecisionPin = Digest(input["decisionRegister"]) };

    [Fact]
    public async Task Resolve_GivenUnanimousButContradictoryVotes_RoutesInvariantAndRequiresFreshApproval()
    {
        var input = Registered();
        input["dispatchCents"] = 75;
        var policy = Pin(input) with { Comparison = true };
        var script = new Script(Yes, Yes, Yes, Fix, Compatible, Yes, Yes, Yes);
        var result = await WebProduction.ProduceAsync(input, Options, script, "r", "run", policy: policy);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        var data = result.O("artifacts");
        Assert.Equal(8, script.Requests.Count);
        Assert.All(script.Requests, r => Assert.Contains("Recover after interruption", Encode(r)));
        Assert.Contains("flow/transition", Encode(script.Requests[3]));
        Assert.Equal(["strategic", "designer"], data.A("repairs").Select(r => r.S("owner")).ToArray());
        var history = data.A("decisionHistory");
        Assert.Equal(2, history.Count);
        Assert.Equal("flow", history[0]!["evidence"]!["decisions"]![1]!["invalidatedBy"]![0]!.GetValue<string>());
        Assert.False((bool)history[0]!["panel"]!["eligible"]!);
        Assert.False((bool)history[1]!["advanced"]!);
        Assert.True((bool)history[1]!["panel"]!["unanimous"]!);
        Assert.All(history[1]!["evidence"].A("decisions"), d => Assert.False((bool)d!["reopened"]!));
        Assert.Equal(Digest(history[1]!["evidence"]), data.A("reviews")[1].S("decisionEvidence"));
        if (Environment.GetEnvironmentVariable("WIP_EXPERIMENT_EXPORT") is { } folder)
        {
            Directory.CreateDirectory(folder);
            result["wallMs"] = result["usage"]!["wallMs"]!.DeepClone();
            var response = Obj(new { input = Digest(input), run = "run", revision = "r", results = new { resolution = result } });
            File.WriteAllText(Path.Combine(folder, "decision-request.json"), Encode(input));
            File.WriteAllText(Path.Combine(folder, "decision-response.json"), Encode(response));
        }
        var impl = Implementation();
        impl["planning"] = result;
        impl["decisionRegister"] = input["decisionRegister"]!.DeepClone();
        impl["designPin"] = data.S("approvedSnapshot");
        impl["approvalPin"] = data.S("approvedDecisions");
        var bound = AdaptiveExperiment.ImplementationPolicy(impl);
        Assert.Equal(policy.DecisionPin, bound.DecisionPin);
        var stale = impl.DeepClone().AsObject();
        stale["designPin"] = "obsolete";
        Assert.Throws<InvalidDataException>(() => AdaptiveExperiment.ImplementationPolicy(stale));
        stale = impl.DeepClone().AsObject();
        stale["approvalPin"] = "other";
        Assert.Throws<InvalidDataException>(() => AdaptiveExperiment.ImplementationPolicy(stale));
        var valid = new Script(Edit.Replace("old", "not present"), Edit, """{"type":"json_object"}""", Approved.Replace("\"line\":1", "\"line\":9"), Approved);
        var produced = await WebProduction.ProduceAsync(impl, Options, valid, "r", "next", policy: bound);
        Assert.Contains(produced.A("events"), e => e.S("kind") == "implementation-bound");
        Assert.Equal("build-pending", produced.S("state"));
        Assert.Equal(5, valid.Requests.Count);
        Assert.Equal(3, produced.A("events").Count(e => e.S("kind") == "reformat"));
        Assert.Contains("Recover after interruption", Encode(valid.Requests[0]));
        foreach (string path in new[] { "receipt", "history", "choice", "votes", "snapshot", "approval", "omission" })
        {
            var copy = impl.DeepClone().AsObject();
            var plan = copy["planning"].O("artifacts");
            switch (path)
            {
                case "history": plan.A("decisionHistory")[0]!["stagnant"] = 2; break;
                case "receipt": plan.A("decisionHistory").Last()!["evidence"]!["pin"] = "changed"; break;
                case "choice": plan["decisionRegister"]!["decisions"]![0]!["revision"] = 2; break;
                case "votes": plan.A("reviews").Last()!["votes"]!["review"]!["evidence"]![0] = "changed"; break;
                case "snapshot": plan["architecture"]!["protocol"]![0] = "changed"; break;
                case "approval": plan.Remove("approvedDecisions"); break;
                case "omission": copy.Remove("decisionRegister"); break;
            }
            var blocked = new Script();
            Assert.Equal("hold", (await WebProduction.ProduceAsync(copy, Options, blocked, "r", "next", policy: policy)).S("state"));
            Assert.Empty(blocked.Requests);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolve_GivenMisspelledOriginWithDecisionGuidance_RetriesInsideReviewerSession(bool adaptive)
    {
        var input = Registered();
        var script = new Script(Veto.Replace("architecture", "architecure"), Yes, Yes, Yes, Fix, Compatible, Yes, Yes, Yes);
        var result = await WebProduction.ProduceAsync(input, Options, script, "r", "run",
            policy: Pin(input) with { Schedule = adaptive ? ScheduleMode.Adaptive : ScheduleMode.Fixed, Workers = 1 });
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        var retry = Assert.Single(result.A("events"), e => e.S("kind") == "reformat");
        Assert.Contains("each blocker requires origin", retry.S("reason"));
        Assert.Equal(9, script.Requests.Count);
        Assert.DoesNotContain("architecure", Encode(result["artifacts"]));
    }

    [Fact]
    public async Task Resolve_GivenRepeatedUnrelatedEdits_HaltsWithoutClosingTheDecision()
    {
        var input = Registered();
        input["dispatchCents"] = 75;
        var script = new Script(Yes, Yes, Yes, Fix.Replace("repaired transition", "unrelated"), Compatible,
            Yes, Yes, Yes, Fix.Replace("repaired transition", "other"), Compatible, Yes, Yes, Yes);
        var result = await WebProduction.ProduceAsync(input, Options, script, "r", "run",
            policy: Pin(input) with { Comparison = true });
        Assert.Equal("design-hold", result.S("state"));
        Assert.Equal(13, script.Requests.Count);
        Assert.Equal("decision-progress-stalled", result.A("events").Last().S("kind"));
        Assert.False(result.O("artifacts").ContainsKey("approvedDecisions"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolve_GivenSealedPriorPanel_ContinuesStreakWithoutImportingVotes(bool tampered)
    {
        var input = Registered();
        input["dispatchCents"] = 75;
        var src = input["planning"].O("artifacts").DeepClone().AsObject();
        src.Remove("reviews");
        src["architecture"]!["protocol"]![0] = "repaired transition before";
        var snapshot = Digest(Obj(new { contract = input.S("digest"), inventory = src["inventory"],
            architecture = src["architecture"], design = src["design"] }));
        input["convergencePrefix"] = new JsonArray(Obj(new { snapshot, source = src,
            votes = new { strategic = Read(Yes), tactical = Read(Veto), review = Read(Yes) } }));
        input["prefixPin"] = Digest(input["convergencePrefix"]);
        if (tampered) input["convergencePrefix"]![0]!["snapshot"] = "other";
        src["architecture"]!["protocol"]![0] = "repaired transition now";
        input["planning"]!["artifacts"]!["architecture"] = src["architecture"]!.DeepClone();
        input["sourcePin"] = Digest(src);
        var script = new Script(Yes, Veto, Yes, Fix, Compatible, Yes, Veto, Yes);
        var result = await WebProduction.ProduceAsync(input, Options, script, "r", "run",
            policy: Pin(input) with { Comparison = true });
        if (tampered)
        {
            Assert.Equal("hold", result.S("state"));
            Assert.Empty(script.Requests);
            return;
        }
        Assert.Equal("design-hold", result.S("state"));
        Assert.Equal(8, script.Requests.Count);
        Assert.Equal([1, 2], result.O("artifacts").A("decisionHistory").Select(e => (int)e!["stagnant"]!).ToArray());
        Assert.Equal("decision-progress-stalled", result.A("events").Last().S("kind"));
        if (Environment.GetEnvironmentVariable("WIP_EXPERIMENT_EXPORT") is { } folder)
        {
            Directory.CreateDirectory(folder);
            result["wallMs"] = result["usage"]!["wallMs"]!.DeepClone();
            var response = Obj(new { input = Digest(input), run = "run", revision = "r", results = new { resolution = result } });
            File.WriteAllText(Path.Combine(folder, "prefix-request.json"), Encode(input));
            File.WriteAllText(Path.Combine(folder, "prefix-response.json"), Encode(response));
        }
    }

    [Fact]
    public void Observe_GivenTradeoffsAndRepeatedObjections_RequiresStrictImprovementOverBestPanel()
    {
        AgentDefinitionId a = new("a"), b = new("b"), c = new("c");
        var progress = new PanelConvergence([a, b, c]);
        static PanelVote V(AgentDefinitionId role, params string[] ids) =>
            new(role, ids.Length == 0, ids.Select(s => new PanelFindingId(s)).ToArray());
        Assert.Throws<InvalidDataException>(() => progress.Observe(new("a"), [V(a), V(b)], true));
        var start = progress.Observe(new("a"), [V(a, "x", "x"), V(b, "y"), V(c, "z")], true);
        Assert.Equal(3, start.Current.Open);
        Assert.False(start.Advanced);
        Assert.Throws<InvalidDataException>(() => progress.Observe(new("a"), [V(a), V(b), V(c)], true));
        var gain = progress.Observe(new("b"), [V(a), V(b, "y"), V(c, "z")], true);
        Assert.True(gain.Advanced);
        Assert.Equal(1, gain.Removed);
        var trade = progress.Observe(new("c"), [V(a), V(b), V(c, "x", "y", "z")], true);
        Assert.False(trade.Advanced);
        Assert.Equal(1, trade.Reappeared);
        var better = progress.Observe(new("d"), [V(a), V(b), V(c, "z")], true);
        Assert.True(better.Advanced);
        Assert.Equal(0, better.Stagnant);
        Assert.False(progress.Observe(new("e"), [V(a), V(b), V(c)], false).Advanced);
        var swap = progress.Observe(new("f"), [V(a, "other"), V(b), V(c)], true);
        Assert.True(swap.Stopped);
        Assert.Equal(1, swap.LostApprovals);
        Assert.Throws<InvalidDataException>(() => progress.Observe(new("g"), [V(a), V(b), V(c)], true));
    }

    [Fact]
    public async Task Replay_GivenFullInvariantCoverage_TracksNineteenThirteenEighteenAndRecovery()
    {
        var input = Registered();
        string contract = input.S("digest");
        var source = input["planning"].O("artifacts").DeepClone().AsObject();
        source.Remove("reviews");
        var sessions = new JsonArray();
        static JsonObject Vote(int count)
        {
            if (count == 0) return Read(Yes);
            var vote = Read(Veto);
            vote["blockers"] = Arr(Enumerable.Range(0, count).Select(i => Obj(new { origin = "design", issue = "issue " + i })));
            return vote;
        }
        void Add(int strategic, int tactical, int review)
        {
            string session = "panel-" + sessions.Count;
            source["architecture"]!["protocol"] = new JsonArray("repaired transition " + session);
            var votes = Obj(new { strategic = Vote(strategic), tactical = Vote(tactical), review = Vote(review) });
            sessions.Add(Obj(new { session, source, votes,
                snapshot = Digest(Obj(new { contract, inventory = source["inventory"], architecture = source["architecture"], design = source["design"] })) }));
        }
        Add(2, 6, 11);
        Add(8, 5, 0);
        Add(4, 0, 14);
        Add(8, 5, 0);
        Add(0, 0, 0);
        var batch = Obj(new { contract, register = input["decisionRegister"], pin = Pin(input).DecisionPin,
            work = Read(input["docs"].S("contracts/work.json"))["work"], sessions });
        var output = new StringWriter();
        Task<int> Run() => WebProduction.ReplayDecisions(new StringReader(Encode(batch)), output, TextWriter.Null);
        Assert.Equal(0, await Run());
        var result = Read(output.ToString());
        Assert.True((bool)result["stopped"]!);
        Assert.Equal([0, 0, 1, 2], result.A("history").Select(o => (int)o!["stagnant"]!).ToArray());
        Assert.True((bool)result.A("history")[1]!["advanced"]!);
        Assert.Equal(13, (int)result.A("history")[2]!["panel"]!["bestOpen"]!);
        batch.A("sessions")[1]!.O("votes").Remove("review");
        Assert.Equal(2, await Run());
    }

    [Fact]
    public void Observe_GivenIndividualMode_WaitsForStreakThenExtendsForNewReviewersOnly()
    {
        AgentDefinitionId a = new("a"), b = new("b"), c = new("c");
        var tracker = new PanelConvergence([a, b, c], individual: true);
        static PanelVote Vote(AgentDefinitionId id, bool yes) => new(id, yes, yes ? [] : [new(id.Value)]);
        PanelTransition Next(int i, bool first, bool second, bool valid = true) =>
            tracker.Observe(new(i.ToString()), [Vote(a, first), Vote(b, second), Vote(c, false)], valid);
        Next(1, true, false);
        Next(2, false, true);
        Assert.True(Next(3, false, true, false).AwaitingFirstStreak);
        Assert.False(Next(4, false, true).Stopped);
        Assert.False(tracker.Reached(b));
        Assert.Equal(0, Next(5, false, true).Stagnant);
        Assert.True(tracker.Reached(b));
        Assert.Equal(1, Next(6, true, false).Stagnant);
        Assert.Equal(0, Next(7, true, false).Stagnant);
        Assert.True(tracker.Reached(a));
        Assert.False(tracker.Consecutive(b));
        Assert.False(Next(8, true, false).Stopped);
        Assert.True(Next(9, true, false).Stopped);
    }

    [Fact]
    public async Task Resolve_GivenIndividualMode_RetriesBrokenInvariantsAndKeepsReviewingOtherRoles()
    {
        var input = Registered();
        input["dispatchCents"] = 95;
        input["individualConvergence"] = true;
        var script = new Script(Yes, Veto, Yes, Fix, Compatible, Yes, Veto, Yes,
            Fix.Replace("repaired transition", "lost"), Fix.Replace("transition", "transition two"),
            Compatible, Yes, Veto, Yes, Fix.Replace("transition", "transition three"), Compatible, Yes, Veto, Yes,
            Fix.Replace("transition", "transition four"), Compatible, Yes, Veto, Yes);
        var result = await WebProduction.ProduceAsync(input, Options, script, "r", "run",
            policy: Pin(input) with { Comparison = true });
        Assert.True(result.S("state") == "design-hold", Encode(result["events"]));
        var history = result.O("artifacts").A("decisionHistory");
        Assert.Equal(5, history.Count);
        Assert.Equal(["strategic", "review"], history[2]!["individual"].A("reached").Strings());
        Assert.True((bool)history[4]!["stopped"]!);
        Assert.Contains("restore registered checks", Encode(result["events"]));
        if (Environment.GetEnvironmentVariable("WIP_EXPERIMENT_EXPORT") is { } folder)
        {
            Directory.CreateDirectory(folder);
            result["wallMs"] = result["usage"]!["wallMs"]!.DeepClone();
            var response = Obj(new { input = Digest(input), run = "run", revision = "r", results = new { resolution = result } });
            File.WriteAllText(Path.Combine(folder, "individual-request.json"), Encode(input));
            File.WriteAllText(Path.Combine(folder, "individual-response.json"), Encode(response));
        }
    }

    [Fact]
    public void CheckContractEvidence_GivenGeneratedOrMissingQuotes_RequiresOriginalClauses()
    {
        var vote = Read(Veto.Replace("architecture", "contract"));
        var docs = Obj(new { input = "First constraint. Second constraint." });
        Assert.Throws<System.Text.Json.JsonException>(() => WebProduction.CheckContractEvidence(vote, docs));
        var issue = vote.A("blockers")[0]!;
        issue["clauses"] = new JsonArray("First constraint.", "generated requirement");
        Assert.Throws<System.Text.Json.JsonException>(() => WebProduction.CheckContractEvidence(vote, docs));
        issue["clauses"] = new JsonArray("First constraint.", "Second constraint.");
        WebProduction.CheckContractEvidence(vote, docs);
    }

    [Theory]
    [InlineData("pin")]
    [InlineData("contract")]
    [InlineData("duplicate")]
    [InlineData("dependency")]
    [InlineData("case")]
    [InlineData("operator")]
    [InlineData("scope")]
    [InlineData("unsealed")]
    public async Task Resolve_GivenInvalidRegister_RefusesBeforeDispatch(string problem)
    {
        var input = Registered();
        var spec = input.O("decisionRegister");
        var first = spec.A("decisions")[0]!;
        switch (problem)
        {
            case "contract": spec["contract"] = "other"; break;
            case "duplicate": first["invariants"]![0]!["id"] = "route"; break;
            case "dependency": first["dependsOn"] = new JsonArray("landing"); break;
            case "case": first["cases"] = new JsonArray("unknown"); break;
            case "operator": first["invariants"]![0]!["kind"] = "Eval"; break;
            case "scope": first["invariants"]![0]!["origin"] = "contract"; break;
        }
        var policy = problem == "unsealed" ? Routed : Pin(input);
        if (problem == "pin") first["choice"] = "new";
        var script = new Script();
        var result = await WebProduction.ProduceAsync(input, Options, script, "r", "run", policy: policy);
        Assert.Equal("hold", result.S("state"));
        Assert.Empty(script.Requests);
    }

    [Fact]
    public async Task Replay_GivenRegressionThenRecovery_StopsAfterTwoWithoutNewProgress()
    {
        var input = Registered();
        var source = input["planning"].O("artifacts").DeepClone().AsObject();
        source.Remove("reviews");
        input["decisionRegister"]!["decisions"]![0]!.A("invariants").Add(Read("""
            {"id":"consistent","origin":"design","field":"screens","kind":"RowText","args":["id","home","states","ready","missing"]}
            """));
        var sessions = new JsonArray();
        string contract = input.S("digest");
        void Add(string session) => sessions.Add(Obj(new { session, source,
            snapshot = Digest(Obj(new { contract, inventory = source["inventory"], architecture = source["architecture"], design = source["design"] })) }));
        source["architecture"]!["protocol"] = new JsonArray("repaired", "transition");
        source["design"]!["screens"]![0]!["states"] = "ready but missing";
        Add("baseline");
        source["design"]!["screens"]![0]!["states"] = "ready";
        source["architecture"]!["protocol"] = new JsonArray("repaired transition");
        Add("advance");
        source["architecture"]!["storage"] = new JsonArray("changed");
        source["design"]!["screens"]!.AsArray().Add(source["design"]!["screens"]![0]!.DeepClone());
        Add("regress");
        source["architecture"]!["storage"] = new JsonArray("a");
        source["design"]!["screens"]!.AsArray().RemoveAt(1);
        Add("recover");
        Add("unused");
        var batch = Obj(new { contract, register = input["decisionRegister"], pin = Pin(input).DecisionPin,
            work = Read(input["docs"].S("contracts/work.json"))["work"], sessions });
        var output = new StringWriter();
        Task<int> Run() => WebProduction.ReplayDecisions(new StringReader(Encode(batch)), output, TextWriter.Null);
        Assert.Equal(0, await Run());
        var report = Read(output.ToString());
        var history = report.A("history");
        Assert.False((bool)report["approved"]!);
        Assert.True((bool)report["stopped"]!);
        Assert.Equal([0, 0, 1, 2], history.Select(r => (int)r!["stagnant"]!).ToArray());
        Assert.Contains("missing-cooccurrence", Encode(history[0]));
        Assert.Contains("conflicting-clause", Encode(history[0]));
        Assert.Contains("section-changed", Encode(history[2]));
        Assert.Contains("ambiguous-row", Encode(history[2]));
        Assert.Contains("missing-or-duplicate-key", Encode(history[2]));
        batch.A("sessions")[1]!["session"] = "baseline";
        Assert.Equal(2, await Run());
        batch.A("sessions")[0]!["snapshot"] = "bad";
        Assert.Equal(2, await Run());
    }
}
