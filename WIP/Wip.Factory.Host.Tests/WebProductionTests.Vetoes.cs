using System.Text.Json.Nodes;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Core.Fanout;
using Wip.Factory.Host.Factory;
using Xunit;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Tests;

public partial class WebProductionTests
{
    private const string Veto = """{"approve":false,"blockers":[{"origin":"architecture","issue":"missing transition"}],"evidence":["not in protocol"]}""";
    private const string Fix = """{"edits":{"protocol/0":"repaired transition"},"rationale":"added transition"}""";
    private const string Compatible = """{"edits":{},"rationale":"existing screens already match"}""";
    private static readonly AdaptivePolicy Routed = AdaptivePolicy.Baseline with { PropagateVetoes = true };

    private static JsonObject Seed()
    {
        var request = Input();
        var plan = PlanResponses();
        var inventory = Read(plan[0]);
        var architecture = Read(plan[1]);
        var design = Read(plan[2]);
        request["event"] = "resolve-veto";
        request["sourcePin"] = Digest(Obj(new { inventory, architecture, design }));
        request["planning"] = Obj(new { contract = request.S("digest"), run = "source",
            artifacts = new { inventory, architecture, design, reviews = new JsonArray() } });
        return request;
    }

    [Fact]
    public async Task Resolve_GivenUpstreamVeto_RepairsOnceAndRechecksEvenUnchangedDesign()
    {
        var input = Seed();
        var script = new Script(Yes, Veto, Veto, Fix, Compatible, Yes, Yes, Yes);
        var result = await WebProduction.ProduceAsync(input, Options, script, "revision", "run", policy: Routed);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        Assert.Equal(8, script.Requests.Count);
        var data = result.O("artifacts");
        var repairs = data.A("repairs");
        Assert.Equal(2, repairs.Count);
        Assert.Equal("strategic", repairs[0].S("owner"));
        Assert.Equal("designer", repairs[1].S("owner"));
        Assert.Contains("missing transition", Encode(script.Requests[3]));
        Assert.All(script.Requests.Skip(4), request => Assert.Contains("repaired transition", Encode(request)));
        Assert.Equal("a", input["planning"]!["artifacts"]!["architecture"]!["protocol"]![0]!.GetValue<string>());
        var reviews = data.A("reviews");
        Assert.Equal(reviews[0].S("digest"), reviews[1].S("digest"));
        Assert.NotEqual(reviews[0].S("snapshot"), reviews[1].S("snapshot"));
        Assert.Equal(reviews[1].S("snapshot"), data.S("approvedSnapshot"));
        Assert.Equal(3, reviews[1].O("votes").Count);
        Assert.False((bool)result["accepted"]!);
        var impl = Implementation();
        impl["planning"] = result;
        data["architecture"]!["protocol"]![0] = "tampered";
        var blocked = new Script();
        Assert.Equal("hold", (await WebProduction.ProduceAsync(impl, Options, blocked, "r", "x")).S("state"));
        Assert.Empty(blocked.Requests);
    }

    [Fact]
    public async Task Resolve_GivenInventoryVeto_ReconcilesEveryDependentAndExportsReplay()
    {
        var input = Seed();
        input["dispatchCents"] = 75;
        input["priorFindings"] = new JsonArray("incomplete behavior");
        const string inventory = """
            {"edits":{"requirements/0":{"cases":["C","B","D"],"behavior":"mapped"}},"rationale":"map missing behavior"}
            """;
        var script = new Script(Yes, Veto.Replace("architecture", "inventory"), Yes,
            inventory, Compatible, Compatible, Yes, Yes, Yes);
        var policy = Routed with { Comparison = true, Context = ContextMode.Cached };
        var result = await WebProduction.ProduceAsync(input, Options, script, "revision", "run", policy: policy);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        Assert.Equal(["requirements", "strategic", "designer"],
            result.O("artifacts").A("repairs").Select(r => r.S("owner")).ToArray());
        Assert.DoesNotContain("incomplete behavior", Encode(script.Requests[0]));
        Assert.Contains("incomplete behavior", Encode(script.Requests[3]));
        Assert.DoesNotContain("missing transition", Encode(script.Requests[6]));
        Assert.Contains("mapped", Encode(script.Requests[4]));
        Assert.Contains("mapped", Encode(script.Requests[5]));
        if (Environment.GetEnvironmentVariable("WIP_EXPERIMENT_EXPORT") is { } folder)
        {
            Directory.CreateDirectory(folder);
            result["wallMs"] = result["usage"]!["wallMs"]!.DeepClone();
            var response = Obj(new { input = Digest(input), run = "run", revision = "revision",
                results = new { resolution = result } });
            File.WriteAllText(Path.Combine(folder, "veto-request.json"), Encode(input));
            File.WriteAllText(Path.Combine(folder, "veto-response.json"), Encode(response));
        }
    }

    [Fact]
    public async Task Resolve_GivenBadOriginOrOutOfScopeChange_DoesNotWriteOtherArtifacts()
    {
        const string wrong = """{"edits":{"protocol/0":"wrong owner"},"rationale":"invalid"}""";
        const string correct = """{"edits":{"system/0":"green"},"rationale":"fixed contrast"}""";
        var script = new Script(Veto.Replace("architecture", "unknown"), Veto.Replace("architecture", "design"),
            Yes, Yes, wrong, correct, Yes, Yes, Yes);
        var result = await WebProduction.ProduceAsync(Seed(), Options, script, "r", "x", policy: Routed);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        Assert.Equal(2, result.A("events").Count(e => e.S("kind") == "reformat"));
        var item = Assert.Single(result.O("artifacts").A("repairs"));
        Assert.Equal("designer", item.S("owner"));
        Assert.Equal("a", result["artifacts"]!["architecture"]!["protocol"]![0]!.GetValue<string>());
    }

    [Fact]
    public async Task Resolve_GivenSectionConsolidation_RejectsMixedEditsAndRechecksNewProtocol()
    {
        const string mixed = """{"edits":{"protocol/*":["b"],"protocol/0":"c"},"rationale":"ambiguous"}""";
        const string compact = """{"edits":{"protocol/*":["settled","only once"]},"rationale":"single rule"}""";
        var script = new Script(Yes, Veto, Yes, mixed, compact, Compatible, Yes, Yes, Yes);
        var result = await WebProduction.ProduceAsync(Seed(), Options, script, "rev", "run", policy: Routed);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        Assert.Equal(["settled", "only once"], result.O("artifacts").O("architecture").A("protocol").Strings());
        Assert.Single(result.A("events"), e => e.S("kind") == "reformat");
        Assert.All(script.Requests.Skip(5), request => Assert.Contains("settled", Encode(request)));
    }

    [Fact]
    public async Task Resolve_GivenSealedVeto_ResumesOnlyFindingsAndCollectsThreeNewVotes()
    {
        var input = Seed();
        input["dispatchCents"] = 18;
        var plan = input.O("planning").O("artifacts");
        plan.O("inventory")["roleMatrix"] = new JsonArray();
        var material = plan.DeepClone().AsObject();
        material.Remove("reviews");
        input["sourcePin"] = Digest(material);
        material["contract"] = input["digest"]!.DeepClone();
        input["rejectedPanel"] = Obj(new { snapshot = Digest(material), votes = new
            { strategic = Read(Yes), review = Read(Yes), tactical = Read(Veto.Replace("architecture", "inventory")) } });
        var policy = Routed with { Comparison = true, Context = ContextMode.Cached };
        const string append = """
            {"edits":{"roleMatrix/+":[{"actor":"verifier","scope":"test","checks":["receipt"],"permitted":["observe"]}]},"rationale":"catalogue test actor"}
            """;
        var script = new Script(append, Compatible, Compatible, Yes, Yes, Yes);
        var result = await WebProduction.ProduceAsync(input, Options, script, "revision", "run", policy: policy);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        Assert.Equal(6, script.Requests.Count);
        Assert.Single(result.O("artifacts").A("reviews"));
        Assert.Equal(3, result.O("artifacts").A("repairs").Count);
        if (Environment.GetEnvironmentVariable("WIP_EXPERIMENT_EXPORT") is { } folder)
        {
            Directory.CreateDirectory(folder);
            result["wallMs"] = result["usage"]!["wallMs"]!.DeepClone();
            var response = Obj(new { input = Digest(input), run = "run", revision = "revision",
                results = new { resolution = result } });
            File.WriteAllText(Path.Combine(folder, "resume-request.json"), Encode(input));
            File.WriteAllText(Path.Combine(folder, "resume-response.json"), Encode(response));
        }
        input["rejectedPanel"]!["votes"]!["tactical"] = Read(Yes);
        var refusal = new Script();
        var denied = await WebProduction.ProduceAsync(input, Options, refusal, "revision", "run", policy: policy);
        Assert.Equal("hold", denied.S("state"));
        Assert.Empty(refusal.Requests);
    }

    [Fact]
    public async Task Resolve_GivenPanelOnlyBudget_PreservesVetoAndDoesNotSpendOnAnotherBatch()
    {
        var request = Seed();
        request["dispatchCents"] = 11;
        var script = new Script(Yes, Veto, Yes);
        var policy = Routed with { Comparison = true, Schedule = ScheduleMode.Adaptive, Workers = 3 };
        var result = await WebProduction.ProduceAsync(request, Options, script, "revision", "run", policy: policy);
        Assert.Equal("design-hold", result.S("state"));
        Assert.Equal(3, script.Requests.Count);
        Assert.All(script.Requests, body => Assert.Equal(6144, (int)body["max_tokens"]!));
        Assert.Empty(result.O("artifacts").A("repairs"));
        var broken = new Script(Yes, Yes, "{}", "{}", "{}");
        var partial = await WebProduction.ProduceAsync(request, Options, broken, "revision", "run", policy: policy);
        Assert.Equal("hold", partial.S("state"));
        Assert.Equal(2, partial.O("artifacts").A("reviews")[0].O("votes").Count);
        Assert.Null(partial["artifacts"]!["approved"]);
    }

    [Fact]
    public async Task Resolve_GivenFrozenContractVeto_StopsWithoutApproval()
    {
        var script = new Script(Yes, Yes, Veto.Replace("architecture", "contract"));
        var result = await WebProduction.ProduceAsync(Seed(), Options, script, "r", "x", policy: Routed);
        Assert.Equal("design-hold", result.S("state"));
        Assert.Equal(3, script.Requests.Count);
        Assert.Null(result["artifacts"]!["approved"]);
        Assert.Empty(result.O("artifacts").A("repairs"));
    }

    [Fact]
    public async Task Resolve_GivenSourceDrift_RefusesBeforeFirstCall()
    {
        var request = Seed();
        request["sourcePin"] = "invalid";
        var script = new Script();
        var result = await WebProduction.ProduceAsync(request, Options, script, "r", "x", policy: Routed);
        Assert.Equal("hold", result.S("state"));
        Assert.Empty(script.Requests);
    }

    [Fact]
    public void Route_GivenStaleOrUnknownVeto_RejectsAndPropagatesOnlyDownstream()
    {
        var actor = new AgentDefinitionId("producer");
        var reviewer = new AgentDefinitionId("review");
        var panel = new HashSet<AgentDefinitionId> { reviewer };
        ActorJob[] graph = [new(new("input"), actor, [], new("v1"), 1, 1, []),
            new(new("child"), actor, [new("input")], new("v2"), 1, 1, []),
            new(new("sibling"), actor, [], new("v3"), 1, 1, [])];
        var veto = new ArtifactVeto(new("input"), new("v1"), reviewer, new("issue"));
        var affected = ArtifactVetoRouter.Route(graph, panel, [veto, veto]);
        Assert.Equal(2, affected.Count);
        Assert.Single(affected[0].Findings);
        Assert.Empty(affected[1].Findings);
        Assert.Equal(graph[1], affected[1].Producer);
        Assert.Throws<InvalidDataException>(() => ArtifactVetoRouter.Route(graph, panel, [veto with { Version = new("old") }]));
        Assert.Throws<InvalidDataException>(() => ArtifactVetoRouter.Route(graph, panel, [veto with { Origin = new("missing") }]));
        Assert.Throws<InvalidDataException>(() => ArtifactVetoRouter.Route(graph, panel, [veto with { Reviewer = actor }]));
    }
}
