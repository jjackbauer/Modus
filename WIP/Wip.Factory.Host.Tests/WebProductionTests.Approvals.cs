using System.Text.Json.Nodes;
using Wip.Factory.Core.Decisions;
using Wip.Factory.Host.Factory;
using Xunit;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Tests;

public partial class WebProductionTests
{
    private static JsonObject ApprovalSeed()
    {
        var input = Registered();
        input["conditionalApprovals"] = true;
        input["dispatchCents"] = 75;
        var source = input.O("planning").O("artifacts").DeepClone().AsObject();
        source.Remove("reviews");
        source.O("inventory")["roleMatrix"] = new JsonArray();
        source.O("architecture").A("protocol")[0] = "repaired transition initial";
        input.O("planning")["artifacts"] = source.DeepClone();
        input.O("planning").O("artifacts")["reviews"] = new JsonArray();
        input["sourcePin"] = Digest(source);
        source["contract"] = input.S("digest");
        var panel = Obj(new { snapshot = Digest(source),
            votes = new { strategic = Read(Yes), tactical = Read(Veto), review = Read(Yes) } });
        input["rejectedPanel"] = panel;
        input["approvalPin"] = Digest(Obj(new { panel, register = Pin(input).DecisionPin, run = "source" }));
        return input;
    }

    private const string Keep = """{"impact":"retain","quotes":[],"approve":true,"blockers":[],"evidence":["unchanged landing"]}""";

    [Fact]
    public async Task Resolve_GivenConfirmedPremises_RetainsOnlyOriginalPositiveVotes()
    {
        var input = ApprovalSeed();
        var policy = Pin(input) with { Comparison = true, Context = ContextMode.Cached };
        var script = new Script(Fix, Compatible, Keep, Yes, Keep);
        var result = await WebProduction.ProduceAsync(input, Options, script, "revision", "run", policy: policy);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        var data = result.O("artifacts");
        var chain = data.A("decisionHistory")[1].O("continuity");
        Assert.Equal("retain", chain.O("strategic").S("action"));
        Assert.Equal("fresh", chain.O("tactical").S("action"));
        var record = data.A("reviews")[0]!;
        Assert.Equal(Yes, record.O("votes").O("review").ToJsonString());
        Assert.Equal("retain", record.O("assessments").O("review").S("impact"));
        Assert.Equal(5, script.Requests.Count);
        if (Environment.GetEnvironmentVariable("WIP_EXPERIMENT_EXPORT") is { } folder)
        {
            Directory.CreateDirectory(folder);
            result["wallMs"] = result["usage"]!["wallMs"]!.DeepClone();
            var response = Obj(new { input = Digest(input), run = "run", revision = "revision",
                results = new { resolution = result } });
            File.WriteAllText(Path.Combine(folder, "conditional-request.json"), Encode(input));
            File.WriteAllText(Path.Combine(folder, "conditional-response.json"), Encode(response));
        }
        input.O("rejectedPanel").O("votes").O("review")["evidence"] = new JsonArray("changed");
        var refused = new Script();
        var denial = await WebProduction.ProduceAsync(input, Options, refused, "revision", "run", policy: policy);
        Assert.Equal("hold", denial.S("state"));
        Assert.Empty(refused.Requests);
    }

    [Fact]
    public async Task Resolve_GivenGroundedReopening_ReplacesEarlierApprovalAndStopsAfterTwoMisses()
    {
        var input = ApprovalSeed();
        var policy = Pin(input) with { Comparison = true };
        var reopen = Read(Veto);
        reopen["impact"] = "reopen";
        reopen["quotes"] = new JsonArray("repaired transition");
        var script = new Script(Fix, Compatible, Encode(reopen).Replace("repaired transition", "invented premise"),
            Encode(reopen), Yes, Keep, Fix.Replace("transition", "transition again"), Compatible, Veto, Keep, Keep);
        var result = await WebProduction.ProduceAsync(input, Options, script, "revision", "run", policy: policy);
        Assert.True(result.S("state") == "design-hold", Encode(result["events"]));
        var history = result.O("artifacts").A("decisionHistory");
        Assert.Equal("reopen", history[1].O("continuity").O("strategic").S("action"));
        Assert.Equal(2, (int)history[2]!["stagnant"]!);
        Assert.True((bool)history[2]!["stopped"]!);
        Assert.Equal(11, script.Requests.Count);
    }

    [Fact]
    public async Task Resolve_GivenInterruptedPanel_ReplaysBoundEditsAndRequestsAllAssessments()
    {
        var input = ApprovalSeed();
        var policy = Pin(input) with { Comparison = true };
        var original = await WebProduction.ProduceAsync(input, Options,
            new Script(Fix, Compatible, Keep, Yes, Keep), "revision", "run", policy: policy);
        var pending = original.O("artifacts").A("repairs").DeepClone().AsArray();
        foreach (var receipt in pending) receipt!["round"] = 1;
        input["pendingRepairs"] = pending;
        input["pendingPin"] = Digest(pending);
        var renew = Read(Keep);
        renew["impact"] = "renew";
        renew["quotes"] = new JsonArray("architecture/protocol/0");
        var script = new Script(Encode(renew), Yes, Keep);
        var result = await WebProduction.ProduceAsync(input, Options, script, "revision", "run", policy: policy);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        Assert.Equal(3, script.Requests.Count);
        Assert.Equal(original.O("artifacts").S("approvedSnapshot"), result.O("artifacts").S("approvedSnapshot"));
        if (Environment.GetEnvironmentVariable("WIP_EXPERIMENT_EXPORT") is { } folder)
        {
            Directory.CreateDirectory(folder);
            result["wallMs"] = result["usage"]!["wallMs"]!.DeepClone();
            var response = Obj(new { input = Digest(input), run = "run", revision = "revision",
                results = new { resolution = result } });
            File.WriteAllText(Path.Combine(folder, "recovered-request.json"), Encode(input));
            File.WriteAllText(Path.Combine(folder, "recovered-response.json"), Encode(response));
        }
        pending[0]!["after"] = "wrong";
        input["pendingPin"] = Digest(pending);
        var refused = new Script();
        var denial = await WebProduction.ProduceAsync(input, Options, refused, "revision", "run", policy: policy);
        Assert.Equal("hold", denial.S("state"));
        Assert.Empty(refused.Requests);
    }

    [Fact]
    public void Assess_GivenDriftOrUnsubstantiatedVeto_RefusesCarry()
    {
        var prior = new ConditionalApproval(new("role"), new("before"), new("register"), new("vote"));
        Assert.Throws<InvalidDataException>(() => prior.Assess(new("other"), new("next"), new("register"), true, true, true, false, false));
        Assert.Throws<InvalidDataException>(() => prior.Assess(new("role"), new("next"), new("new"), true, true, true, false, false));
        Assert.Throws<InvalidDataException>(() => prior.Assess(new("role"), new("next"), new("register"), false, true, true, false, false));
        Assert.Throws<InvalidDataException>(() => prior.Assess(new("role"), new("next"), new("register"), true, false, false, false, false));
        Assert.Equal(ApprovalAction.Renew, prior.Assess(new("role"), new("next"), new("register"), true, true, false, true, false));
        Assert.Equal(ApprovalAction.Reopen, prior.Assess(new("role"), new("next"), new("register"), true, false, false, false, true));
    }
}
