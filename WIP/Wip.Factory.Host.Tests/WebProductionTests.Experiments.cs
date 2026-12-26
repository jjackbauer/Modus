using System.Text;
using System.Text.Json.Nodes;
using Wip.Factory.Adaptation;
using Wip.Factory.Host.Factory;
using Xunit;
using Xunit.Abstractions;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Tests;

public partial class WebProductionTests(ITestOutputHelper log)
{
    [Fact]
    public async Task Adaptive_GivenPinnedVotes_ResumesAndRechecksVetoes()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var policy = new AdaptivePolicy(new(1, RoutingMode.Economy, Glm), Schedule: ScheduleMode.Parallel,
                Workers: 3, Store: folder.FullName);
            var plan = await Dispatch(Input(), new Vendor(PlanResponses()), policy);
            Assert.Equal("design-approved", plan.S("state"));
            var entries = new JsonArray();
            foreach (var file in Directory.GetFiles(Path.Combine(folder.FullName, "checkpoints")))
                entries.Add(Obj(new { receipt = Read(File.ReadAllText(file)), vote = Read(Yes) }));
            var bundle = Obj(new { version = 1, reviews = entries });
            var path = Path.Combine(folder.FullName, "reviews.json");
            File.WriteAllText(path, Encode(bundle));
            var vendor = new Vendor(PlanResponses()[..3]);
            var restored = await Dispatch(Input(), vendor, policy with { ReviewPin = Digest(bundle) });
            Assert.True(restored.S("state") == "design-approved", Encode(restored["events"]));
            Assert.Equal(3, vendor.Calls.Count);
            Assert.Equal(3, restored.A("events").Count(e => e.S("kind") == "restored-review"));
            Assert.Equal(Digest(plan["artifacts"]), Digest(restored["artifacts"]));
            bundle.A("reviews")[0]!["vote"]!["approve"] = false;
            File.WriteAllText(path, Encode(bundle));
            var invalid = await Dispatch(Input(), new Vendor(PlanResponses()), policy with { ReviewPin = Digest(bundle) });
            Assert.Equal("hold", invalid.S("state"));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task Adaptive_GivenPolicyFile_BindsConsultationToSeparateReceipt()
    {
        var policy = AdaptivePolicy.Parse("""
            {"Routing":{"Version":1,"Mode":"Consult","EscalateAfter":1,
            "Primary":{"Model":{"Value":"glm-5.3"},"Cached":10,"Fresh":200,"Output":900},
            "Expert":{"Model":{"Value":"kimi-k3.1-pro"},"Cached":15,"Fresh":300,"Output":1200}},
            "Context":"Cached","Schedule":"Adaptive","Workers":3}
            """);
        var vendor = new Vendor("""{"advice":"check recovery"}""", Edit, Approved);
        var input = Implementation();
        var result = await Dispatch(input, vendor, policy);
        Assert.True(result.S("state") == "build-pending", Encode(result["events"]));
        Assert.Single(result.A("events"), e => e.S("kind") == "consulted");
        Assert.Equal(2, result.A("events").Count(e => e.S("kind") == "generated"));
        Assert.Throws<System.Text.Json.JsonException>(() => AdaptivePolicy.Parse("""{"Routing":{},"endpoint":"override"}"""));
        if (Environment.GetEnvironmentVariable("WIP_EXPERIMENT_EXPORT") is { } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "adaptive-request.json"), Encode(input));
            File.WriteAllText(Path.Combine(folder, "adaptive-response.json"), Encode(result));
        }
    }

    [Fact]
    public async Task Adaptive_GivenSixArmPilot_IsolatesEachMechanism()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var plan = await WebProduction.ProduceAsync(Input(), Options, new Script(PlanResponses()), "base", "one");
            plan.O("artifacts")["reviews"] = new JsonArray();
            var request = Input();
            request["event"] = "design";
            request["planning"] = plan;
            request["dispatchCents"] = 45;
            var arms = AdaptiveExperiment.Arms(root.FullName).ToArray();
            Assert.Equal(6, arms.Length);
            foreach (var (arm, policy) in arms)
            {
                var script = new Script(PlanResponses()[2..]);
                var result = await WebProduction.ProduceAsync(request.DeepClone().AsObject(), Options,
                    script, "revision", arm, policy: policy);
                Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
                Assert.Equal(4, script.Requests.Count);
                Assert.Equal(24, (int)Read(result.S("ledger").Split('\n')[0])["data"]!["maxCalls"]!);
                Assert.Equal(arm is "memory" or "combined", Encode(script.Requests[0]).Contains("escape every literal"));
                Assert.Equal(arm is "router" or "combined", script.Requests[1]["thinking"].S("type") == "enabled");
                Assert.Equal(arm is "context" or "combined", policy.Context == ContextMode.Cached);
                Assert.Equal(arm is "scheduler" or "combined", result.A("events").Any(x => x.S("kind") == "schedule"));
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task Adaptive_GivenRepeatedFormatErrors_CompletesAllPanelsWithinComparisonCapacity()
    {
        const string no = """{"approve":false,"blockers":["missing state"],"evidence":["check route"]}""";
        var plan = await WebProduction.ProduceAsync(Input(), Options, new Script(PlanResponses()), "base", "one");
        Assert.Equal(14, (int)Read(plan.S("ledger").Split('\n')[0])["data"]!["maxCalls"]!);
        plan.O("artifacts")["reviews"] = new JsonArray();
        var request = Input();
        request["event"] = "design";
        request["planning"] = plan;
        request["dispatchCents"] = 45;
        var design = PlanResponses()[2];
        var script = new Script("{", "{}", "{", design, "{}", no, Yes, Yes,
            design, no, Yes, Yes, design, no, Yes, Yes);
        var policy = AdaptiveExperiment.Arms(Path.GetTempPath()).Single(a => a.Arm == "baseline").Policy;
        var output = await WebProduction.ProduceAsync(request, Options, script, "revision", "run", policy: policy);
        Assert.True(output.S("state") == "design-hold", Encode(output["events"]));
        Assert.Equal(16, script.Requests.Count);
        Assert.Equal(3, output.O("artifacts").A("reviews").Count);
        Assert.Equal(4, output.A("events").Count(e => e.S("kind") == "reformat"));
    }

    [Fact]
    public async Task Adaptive_GivenTransientReservations_WaitsForUsageWithoutOverspending()
    {
        var request = Input();
        request["dispatchCents"] = 5;
        var script = new Script(PlanResponses()) { DelayResponses = true };
        var policy = AdaptiveExperiment.Arms(Path.GetTempPath()).Single(a => a.Arm == "scheduler").Policy;
        Assert.Equal(2000, policy.DispatchSeconds);
        Assert.Equal(1000, AdaptivePolicy.Baseline.DispatchSeconds);
        var result = await WebProduction.ProduceAsync(request, Options, script, "revision", "run", policy: policy);
        Assert.True(result.S("state") == "design-approved", Encode(result["events"]));
        var entries = result.S("ledger").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => Read(line).O("data")).ToArray();
        Assert.Equal(6, script.Requests.Count);
        Assert.Equal(50_000_000, (int)entries[0]["budgetNano"]!);
        for (int i = 1; i < entries.Length; i += 2)
        {
            Assert.Equal("reserve", entries[i].S("event"));
            Assert.Equal("finish", entries[i+1].S("event"));
            Assert.Equal((int)entries[i]["id"]!, (int)entries[i+1]["id"]!);
        }
    }

    [Fact]
    public async Task Adaptive_GivenInvalidComparison_EntrypointRecognizesVerbAndRefusesInput()
    {
        Assert.Equal(FactoryCli.Refused, await Program.Main(["factory", "web-compare"]));
    }

    private static JsonObject Pairs(int count, bool regression = false)
    {
        var pairs = new JsonArray();
        for (int i = 0; i < count; i++)
        {
            JsonObject Arm(bool treated) => Obj(new
            {
                @case = "repair-" + i, revision = "same", conditions = "fixed-plan-and-model",
                intervention = treated ? "edit" : "none",
                evidence = Hash("run-" + i + "-" + treated),
                rework = treated ? 1 : 2, accepted = true, gates = !(regression && treated && i == 0)
            });
            pairs.Add(Obj(new
            {
                product = "training", domain = SupportedAppClass.RustWebLocal, role = "implementation",
                agent = WebProduction.Profile("implementation").DefinitionId.Value, rule = "edit",
                holdout = false, control = Arm(false), candidate = Arm(true)
            }));
        }
        return Obj(new { version = 1, pairs });
    }

    [Fact]
    public async Task Adaptive_GivenPairedEvidence_TransfersOnlyPinnedSupportedAdvice()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "pairs.json");
            AdaptivePolicy Save(JsonObject data)
            {
                File.WriteAllText(path, Encode(data));
                return new(new(1, RoutingMode.Economy, Glm), ContextMode.Cached,
                    Memory: MemoryScope.Domain, Store: folder.FullName, EvidencePin: Digest(data));
            }
            foreach (var unsupported in new[] { Pairs(2), Pairs(4, true) })
                Assert.Empty(new CausalMemory(Save(unsupported), "unseen").Resolve("implementation"));
            var policy = Save(Pairs(3));
            var agent = policy with { Memory = MemoryScope.Agent };
            Assert.Single(new CausalMemory(agent, "training").Resolve("implementation"));
            Assert.Empty(new CausalMemory(agent, "unseen").Resolve("implementation"));
            Assert.Empty(new CausalMemory(policy with { Memory = MemoryScope.Product }, "unseen").Resolve("implementation"));
            Assert.Empty(new CausalMemory(policy, "unseen").Resolve("delivery-review"));
            var vendor = new Vendor(Edit, Approved);
            var response = await Dispatch(Implementation(), vendor, policy);
            Assert.True(response.S("state") == "build-pending", Encode(response["events"]));
            Assert.Contains("search fragment", Encode(vendor.Calls[0].Body));
            Assert.DoesNotContain("search fragment", Encode(vendor.Calls[1].Body));
            var observations = Directory.GetFiles(Path.Combine(folder.FullName, "observations"));
            Assert.Equal(3, observations.Length);
            Assert.All(observations, file => Assert.DoesNotContain("missing entry", File.ReadAllText(file)));
            var invalid = Pairs(3);
            invalid.A("pairs")[0]!["holdout"] = true;
            var holdout = Save(invalid);
            Assert.Throws<InvalidDataException>(() => new CausalMemory(holdout, "training").Resolve("implementation"));
            Assert.Throws<InvalidDataException>(() => new CausalMemory(policy, "training").Resolve("implementation"));
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task Adaptive_GivenSameWorkload_MeasuresEachContextMode()
    {
        var bytes = new Dictionary<ContextMode, int>();
        string? expected = null;
        foreach (var mode in Enum.GetValues<ContextMode>())
        {
            var request = Implementation();
            request.O("files")["src/helper.rs"] = string.Concat(Enumerable.Repeat(
                "    let long_variable_name = read_configuration_value();\n", 800));
            request["base"] = Digest(request["files"]);
            var vendor = new Vendor("{", Edit, Approved);
            var result = await Dispatch(request, vendor, new(new(1, RoutingMode.Economy, Glm), mode));
            Assert.True(result.S("state") == "build-pending", Encode(result["events"]));
            expected ??= Digest(result["artifacts"]);
            Assert.Equal(expected, Digest(result["artifacts"]));
            bytes[mode] = vendor.Calls.Sum(c => Encoding.UTF8.GetByteCount(Encode(c.Body)));
            var reused = result.S("ledger").Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Sum(s => (int?)Read(s)["data"]!["reusedFrames"] ?? 0);
            log.WriteLine($"{mode} bytes={bytes[mode]} reusedFrames={reused}");
            Assert.Equal(mode >= ContextMode.Incremental, reused > 0);
        }
        Assert.True(bytes[ContextMode.Cached] < bytes[ContextMode.Baseline]);
    }

    [Fact]
    public async Task Adaptive_GivenAllFeatures_LeavesVetoAndBudgetIntact()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var pairs = Pairs(3);
            File.WriteAllText(Path.Combine(folder.FullName, "pairs.json"), Encode(pairs));
            var policy = new AdaptivePolicy(new(1, RoutingMode.Consult, Glm, Kimi, 1, true),
                ContextMode.Cached, ScheduleMode.Adaptive, 3, MemoryScope.Factory, folder.FullName,
                EvidencePin: Digest(pairs));
            var plan = new Vendor(PlanResponses()) { WaitForReviewers = 3 };
            var planned = await Dispatch(Input(), plan, policy);
            Assert.True(planned.S("state") == "design-approved", Encode(planned["events"]));
            Assert.Equal(3, Directory.GetFiles(Path.Combine(folder.FullName, "checkpoints")).Length);
            Assert.All(plan.Calls.Skip(3), x => Assert.Equal(Kimi.Model.Value, x.Body.S("model")));
            var input = Implementation();
            var vendor = new Vendor("""{"advice":"check recovery"}""", Edit,
                Approved.Replace("\"approve\":true,\"blockers\":[]", "\"approve\":false,\"blockers\":[\"defect\"]"));
            var result = await Dispatch(input, vendor, policy);
            Assert.True(result.S("state") == "review-veto", Encode(result["events"]));
            Assert.False((bool)result["accepted"]!);
            Assert.Contains("search fragment", Encode(vendor.Calls[1].Body));
            Assert.Contains("check recovery", Encode(vendor.Calls[1].Body));
            Assert.DoesNotContain("check recovery", Encode(vendor.Calls[2].Body));
            var restricted = new Vendor(Edit);
            input["dispatchCents"] = 1;
            var held = await Dispatch(input, restricted, policy with { Routing = new(1, RoutingMode.Economy, Glm) });
            Assert.Equal("hold", held.S("state"));
            Assert.Empty(restricted.Calls);
        }
        finally { folder.Delete(true); }
    }
}
