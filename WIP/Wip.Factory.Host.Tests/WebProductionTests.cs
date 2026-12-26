using System.Net;
using System.Text.Json.Nodes;
using Wip.Factory.Host.Factory;
using Wip.Runtime.Runtime;
using Xunit;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Tests;

public partial class WebProductionTests
{
    private const string Yes = """{"approve":true,"blockers":[],"evidence":["covered"]}""";
    private const string Approved = """{"approve":true,"blockers":[],"unverified":["runtime"],"evidence":[{"path":"src/main.rs","line":1,"trace":"entry","negative":"missing main"}]}""";
    private const string Edit = """{"files":{"src/main.rs":"@@SEARCH\nold\n@@REPLACE\nnew\n"}}""";
    private static readonly DeepSeekModelProviderOptions Options = new(new Uri("https://api.deepseek.com/"), "offline", TimeSpan.FromSeconds(20), 0);

    // Stub HTTP only. Profiles, permissions, dispatcher, runtime, provider serializer and usage ledger are real.
    private sealed class Script(params string[] responses) : HttpMessageHandler
    {
        public bool DelayResponses { get; init; }
        public List<JsonObject> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = Read(await request.Content!.ReadAsStringAsync(token));
            string content;
            lock (Requests)
            {
                Requests.Add(payload);
                content = responses[Requests.Count - 1];
            }
            if (DelayResponses) await Task.Delay(40, token);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Encode(Obj(new
                {
                    model = "deepseek-flash",
                    choices = new[] { new { finish_reason = "stop", message = new { role = "assistant", content } } },
                    usage = new { prompt_tokens = 100, prompt_cache_hit_tokens = 70, prompt_cache_miss_tokens = 30, completion_tokens = 20 }
                })))
            };
        }
    }

    private static JsonObject Input()
    {
        var docs = new JsonObject();
        foreach (var path in WebIntake.Inputs) docs[path] = "cardápio";
        docs["contracts/work.json"] = """{"localOnly":true,"proposedClass":"rust-web-local","work":[{"id":"a","cases":["C"],"requires":[]},{"id":"b","cases":["B"],"requires":["a"]},{"id":"c","cases":["D"],"requires":["b"]}]}""";
        docs["contracts/cases.json"] = """{"cases":[{"id":"C","work":"a"},{"id":"B","work":"b"},{"id":"D","work":"c"}]}""";
        return Obj(new
        {
            docs,
            digest = Hash(string.Concat(WebIntake.Inputs.Select(docs.S))),
            @event = "plan",
            proof = new { fixture = "e6b7c86dd64f62eb6effdfa26094501d1ec48840", controls = new[] { "C01", "C02" } }
        });
    }

    private static JsonObject Implementation()
    {
        var r = Input();
        var vote = Read(Yes);
        var design = Obj(new { system = "blue" });
        var digest = Digest(design);
        r["event"] = "implement";
        r["work"] = "b";
        r["verified"] = new JsonArray("a");
        r["files"] = Read("""{"src/main.rs":"old\n"}""");
        r["scope"] = Obj(new { owned = new[] { "src/main.rs" } });
        r["base"] = Digest(r["files"]);
        r["exactEdits"] = true;
        r["findings"] = new JsonArray(Obj(new { origin = "product", proof = "cold run", hypothesis = "missing entry" }));
        r["planning"] = Obj(new
        {
            contract = r["digest"],
            state = "design-approved",
            artifacts = new
            {
                inventory = new { roleMatrix = new { } },
                architecture = new { },
                approved = digest,
                reviews = new[] { new { design, digest, votes = new { strategic = vote, tactical = vote, review = vote } } }
            }
        });
        return r;
    }

    [Fact]
    public async Task Produce_GivenFrozenPlan_UsesSixIndependentToolFreeSessions()
    {
        var handler = new Script(PlanResponses());
        var output = await WebProduction.ProduceAsync(Input(), Options, handler, "commit", "1");
        Assert.True(output.S("state") == "design-approved", Encode(output["events"]));
        Assert.Equal(6, handler.Requests.Count);
        Assert.All(handler.Requests, x => Assert.Null(x["tools"]));
        Assert.Equal(6, (int)output["usage"]!["sessions"]!);
        Assert.False((bool)output["accepted"]!);
    }

    private static string[] PlanResponses()
    {
        var inventory = Obj(new
        {
            requirements = new[] { new { cases = new[] { "C", "B", "D" } } },
            roleMatrix = new { },
            milestones = Read(Input()["docs"].S("contracts/work.json")).A("work").Select(x => new
            {
                id = x!["id"],
                requires = x["requires"],
                owner = "engineer",
                outcome = "ok",
                criteria = "proof",
                budget = 1,
                failure = "hold",
                recovery = "retry",
                commands = new[] { "check" }
            })
        });
        return [Encode(inventory),
            """{"domain":["a"],"components":["a"],"decisions":["a"],"protocol":["a"],"storage":["a"],"dependencies":["a"],"validation":["a"]}""",
            """{"system":["blue"],"accessibility":["labels"],"screens":[{"id":"home","route":"/","viewport":"mobile","layout":"column","states":"ready","controls":"go"}]}""",
            Yes, Yes, Yes];
    }

    [Fact]
    public async Task Produce_GivenScopedEdit_SeparatesReviewAndBindsSource()
    {
        var handler = new Script(Edit, Approved);
        var r = Implementation();
        var output = await WebProduction.ProduceAsync(r, Options, handler, "commit", "2");
        Assert.True(output.S("state") == "build-pending", Encode(output["events"]));
        Assert.Equal("new\n", output["artifacts"]!["proposal"]!["files"].S("src/main.rs"));
        Assert.Contains("missing entry", Encode(handler.Requests[0]));
        Assert.DoesNotContain("missing entry", Encode(handler.Requests[1]));
        Assert.False((bool)output["accepted"]!);
        var head = new string('0', 64);
        foreach (var line in output.S("ledger").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var row = Read(line);
            Assert.Equal(head, row.S("previous"));
            head = Digest(Arr([JsonValue.Create(head), row["data"]]));
            Assert.Equal(head, row.S("digest"));
        }
        Assert.Equal(head, output["usage"].S("head"));
    }

    [Theory]
    [InlineData("unverified")]
    [InlineData("budget")]
    [InlineData("wrong path")]
    [InlineData("stale")]
    [InlineData("coverage")]
    public async Task Produce_GivenUntrustedProposal_HoldsWithoutAuthority(string issue)
    {
        var r = Implementation();
        if (issue == "unverified") r["verified"] = new JsonArray();
        if (issue == "budget") r["dispatchCents"] = 1;
        if (issue == "wrong path") r["scope"]!["owned"] = new JsonArray("other");
        if (issue == "stale") r["base"] = "changed";
        var handler = new Script(Edit, Approved.Replace("main.rs", "other.rs"));
        var output = await WebProduction.ProduceAsync(r, Options, handler, "commit", "3");
        Assert.Equal("hold", output.S("state"));
        Assert.Equal(issue switch { "coverage" => 2, "wrong path" => 1, _ => 0 }, handler.Requests.Count);
    }

    [Fact]
    public async Task Produce_GivenReviewVeto_TraceCannotAuthorizeBuild()
    {
        var handler = new Script(Edit, """{"approve":false,"blockers":["failure"],"evidence":["missing"],"unverified":[]}""",
            """{"evidence":[{"path":"src/main.rs","line":1,"trace":"entry","negative":"missing"}]}""");
        var output = await WebProduction.ProduceAsync(Implementation(), Options, handler, "commit", "4");
        Assert.Equal("review-veto", output.S("state"));
        Assert.NotNull(output["artifacts"]!["supplement"]);
        Assert.False((bool)output["accepted"]!);
    }

    [Fact]
    public void Pack_GivenRepeatedSource_PreservesEveryByteAndLiteralMarkers()
    {
        var source = string.Concat(Enumerable.Repeat("            let entrada = valor_inicial; // ação\r\n", 120)) + "    fim";
        var (data, symbols) = FactorySourceFrames.Pack(source);
        Assert.NotNull(symbols);
        Assert.Equal(source, FactorySourceFrames.Unpack(data, symbols));
        Assert.Equal(source + "@S1", FactorySourceFrames.Pack(source + "@S1").Data);
    }

    [Fact]
    public async Task Produce_GivenProviderFailure_KeepsWholeReservation()
    {
        var handler = new Script();
        var output = await WebProduction.ProduceAsync(Implementation(), Options, handler, "commit", "5");
        Assert.Single(handler.Requests);
        Assert.Equal("hold", output.S("state"));
        Assert.Equal(1, (int)output["usage"]!["unpriced"]!);
        var reserved = Read(output.S("ledger").Split('\n')[1]).O("data");
        Assert.Equal((long)reserved["reservedNano"]! / 1_000_000_000m,
            decimal.Parse(output["usage"].S("heldUSD"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task Produce_GivenMalformedResponse_RetryHasIndependentReservation()
    {
        var handler = new Script("{", Edit, Approved);
        var result = await WebProduction.ProduceAsync(Implementation(), Options, handler, "commit", "6");
        Assert.Equal("build-pending", result.S("state"));
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(1, (int)Read(result.S("ledger").Split('\n')[3])["data"]!["retryOf"]!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Produce_GivenTopicDispute_PreservesVetoAndRejectsDrift(bool drift)
    {
        var r = Implementation();
        r["event"] = "reassess";
        r["reviewProtocol"] = 2;
        var changes = Obj(new { rules = new[] { "rule" } });
        string design = r["planning"]!["artifacts"].S("approved");
        var vote = Read(Yes);
        r["amendment"] = Obj(new
        {
            contract = r["digest"],
            state = "amendments-approved",
            artifacts = new { changes, votes = new { tactical = vote, review = vote } },
            events = new[] { new { kind = "amendments-approved", design, delta = Digest(changes) } }
        });
        var cases = Enumerable.Range(1, 29).Select(x => "C" + x).ToArray();
        var runs = Enumerable.Range(1, 15).Select(x => (long)x).ToArray();
        var binding = new { source = "sha", tree = "tree", contract = r["digest"] };
        var scope = Obj(binding);
        scope["files"] = Obj(new Dictionary<string, string> { { "src/main.rs", Hash("old\n") } });
        scope["design"] = design;
        scope["amendment"] = Digest(changes);
        scope["trial"] = 1;
        scope["independentRuns"] = Arr(new[] { "A", "B" }.Select(id => Obj(new { fixture = new { id }, required = cases })));
        r["scopePin"] = scope;
        var observations = Obj(binding);
        observations["V01"] = true;
        observations["V02"] = Obj(new { controls = new[] { "price", "write", "kitchen" }, stale = true });
        observations["release"] = false;
        observations["shards"] = Obj(runs.ToDictionary(n => n.ToString(), n => new { run = n, fixture = n == 1 ? "A" : "B", cases = n <= 2 ? cases : [] }));
        r["results"] = Obj(new { observations, attempts = runs.Select(id => new { id, conclusion = "success" }), selected = runs });
        var prior = Obj(new { approve = false, blockers = new[] { "a", "b", "c", "d" } });
        r["prior"] = new JsonObject { ["1"] = Obj(new { digest = Digest(prior), review = prior }) };
        var topics = new[] { "lifecycle", "setup", "orders", "operations" };
        r["inspection"] = Obj(new
        {
            screens = new { },
            reviewEvidence = new { prior287 = new { } },
            exhibits = topics.Select((topic, i) => (topic, i)).ToDictionary(t => "1-" + (t.i + 1), t => new
            {
                t.topic,
                exactCandidateLines = new Dictionary<string, string> { { "src/main.rs#1-1", drift ? "wrong" : "old" } }
            })
        });
        r["ranges"] = new JsonObject();
        r["excerptDigest"] = Hash("{}");
        var handler = new Script(Enumerable.Range(0, 8).Select(i => Encode(Obj(new
        {
            approve = i != 0,
            blockers = i == 0 ? new[] { "NEW: other finding" } : Array.Empty<string>(),
            judgments = new Dictionary<string, object> { { "1-" + (i % 4 + 1), new { status = i == 0 ? "open" : "resolved", basis = "line 1" } } }
        }))).ToArray());
        var output = await WebProduction.ProduceAsync(r, Options, handler, "commit", "7");
        Assert.Equal(drift ? "hold" : "reassessment-veto", output.S("state"));
        Assert.Equal(drift ? 0 : 8, handler.Requests.Count);
        Assert.False((bool)output["accepted"]!);
        if (!drift) Assert.Equal("1-1", output["artifacts"]!["tactical"]!["objections"].A("rowOnly").Single()!.ToString());
    }
}
