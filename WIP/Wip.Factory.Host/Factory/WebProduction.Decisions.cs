using System.Text.Json.Nodes;
using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Core.Decisions;
using Wip.Factory.Core.Fanout;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal sealed partial class WebProduction
{
    private static readonly AgentDefinitionId DecisionVerifier = new("factory.decision-verifier");
    private DecisionRegister? register;
    private PanelConvergence progress = NewPanel();

    private static PanelConvergence NewPanel(bool individual = false) =>
        new(Reviewers.Select(r => Profile(r).DefinitionId).ToArray(), individual);

    private static void ScorePanel(PanelConvergence tracker, JsonObject observation, JsonObject votes)
    {
        var evidence = observation.O("evidence");
        Require(votes.Count == Reviewers.Length);
        var panel = Reviewers.Select(role =>
        {
            var vote = votes.O(role);
            CheckOriginVote(vote);
            var ids = vote.A("blockers").Select(b => new PanelFindingId(Digest(Obj(new
            {
                reviewer = role, origin = b.S("origin"),
                issue = string.Join(" ", b.S("issue").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            })))).ToArray();
            return new PanelVote(Profile(role).DefinitionId, (bool)vote["approve"]!, ids);
        }).ToArray();
        bool eligible = evidence.A("decisions").All(d => !(bool)d!["reopened"]!);
        var step = tracker.Observe(new(evidence.S("snapshot")), panel, eligible);
        observation["advanced"] = step.Advanced;
        observation["stagnant"] = step.Stagnant;
        observation["stopped"] = step.Stopped;
        observation["panel"] = Obj(new
        {
            votes = Digest(votes), eligible, approvals = step.Current.Approvals, open = step.Current.Open,
            bestApprovals = step.Best.Approvals, bestOpen = step.Best.Open, removed = step.Removed,
            added = step.Added, reappeared = step.Reappeared, lostApprovals = step.LostApprovals,
            unanimous = step.Unanimous
        });
        if (tracker.Individual)
            observation["individual"] = Obj(new
            {
                waiting = step.AwaitingFirstStreak,
                consecutive = Reviewers.Where(r => tracker.Consecutive(Profile(r).DefinitionId)),
                reached = Reviewers.Where(r => tracker.Reached(Profile(r).DefinitionId))
            });
    }

    // The sealed controller can carry completed, rejected snapshots across a transport boundary.
    // Rebuild the score from the original sources and ballots. Never import counters or approvals.
    private void RestoreProgress(HashSet<string> seen)
    {
        if (!request.ContainsKey("convergencePrefix")) return;
        var prefix = request.A("convergencePrefix");
        Require(register != null && actors.Policy.Comparison && request.S("event") == "resolve-veto" &&
            prefix.Count > 0 && request.S("prefixPin") == Digest(prefix), "invalid convergence prefix");
        foreach (var item in prefix)
        {
            var source = item.O("source");
            var snapshot = Snapshot(source.O("inventory"), source.O("architecture"), source.O("design"));
            Require(source.Count == 3 && snapshot == item.S("snapshot") && seen.Add(snapshot), "stale prior panel");
            var evidence = Evidence(actors.Policy.DecisionPin!, snapshot, register!.Evaluate(source, Digest));
            var observation = Obj(new { evidence });
            ScorePanel(progress, observation, item.O("votes"));
            Require(!progress.Unanimous && !progress.Stopped, "terminal prior panel");
        }
        Event("convergence-restored", new { count = prefix.Count, pin = Digest(prefix), stagnant = progress.Stagnant });
    }

    private static DecisionRegister Compile(JsonObject spec, string pin, string contract, JsonArray work)
    {
        Require(Digest(spec) == pin && spec.Count == 3 && (int)spec["version"]! == 1 &&
            spec.S("contract") == contract, "decision register or contract drift");
        var producers = Origins.ToDictionary(o => new WorkItemId(o), o => Profile(Producer(o)).DefinitionId);
        var cases = work.SelectMany(w => w.A("cases").Strings()).Select(id => new CaseId(id)).ToHashSet();
        DecisionInvariant Rule(JsonNode? rule)
        {
            Require(rule!.AsObject().Count == 5, "invalid rule schema");
            var kind = Enum.Parse<InvariantKind>(rule.S("kind"));
            string origin = rule.S("origin"), field = rule.S("field");
            Require(kind.ToString() == rule.S("kind") && (origin switch
            {
                "architecture" => ArchitectureFields.Contains(field),
                "design" => field is "screens" or "system" or "accessibility",
                "inventory" => field is "requirements" or "routes" or "roleMatrix" or "milestones",
                _ => false
            }), "invalid decision predicate");
            return new(new(rule.S("id")), new(origin), field, kind, rule.A("args").Strings());
        }
        return new DecisionRegister(spec.A("decisions").Select(d =>
        {
            Require(d!.AsObject().Count == 7, "invalid decision schema");
            return new ArchitecturalDecision(new(d.S("id")), (int)d["revision"]!, d.S("choice"), d.S("rationale"),
                d.A("cases").Strings().Select(id => new CaseId(id)).ToArray(),
                d.A("dependsOn").Strings().Select(id => new DecisionId(id)).ToArray(),
                d.A("invariants").Select(Rule).ToArray());
        }), producers, cases);
    }

    private void LoadRegister()
    {
        var pin = actors.Policy.DecisionPin;
        if (Conditional) Require(actors.Policy.Comparison && request.S("event") == "resolve-veto" && pin != null);
        if (request["individualConvergence"]?.GetValue<bool>() == true)
        {
            Require(actors.Policy.Comparison && request.S("event") == "resolve-veto" && pin != null);
            progress = NewPanel(true);
        }
        if (pin == null)
        {
            Require(!request.ContainsKey("decisionRegister") &&
                request["planning"]?["artifacts"]?["decisionRegister"] == null, "decision policy required");
            return;
        }
        Require(actors.Policy.PropagateVetoes && actors.Policy.ReviewPin == null, "fresh decision review required");
        register = Compile(request.O("decisionRegister"), pin, Contract, Work);
    }

    private static JsonObject Evidence(string pin, string snapshot, IReadOnlyList<DecisionEvidence> items) =>
        Obj(new { pin, snapshot, decisions = items.Select(d => new
        {
            id = d.Id.Value, revision = d.Revision, reopened = d.Reopened,
            invalidatedBy = d.InvalidatedBy.Select(x => x.Value),
            checks = d.Checks.Select(c => new { id = c.Id.Value, origin = c.Origin.Value,
                owner = c.Owner.Value, section = c.SectionDigest, passed = c.Passed, reason = c.Reason })
        }) });

    private static JsonObject Observe(DecisionRegister rules, DecisionProgress tracker, string session,
        string pin, string snapshot, JsonObject source)
    {
        var items = rules.Evaluate(source, Digest);
        bool advanced = tracker.Observe(session, items);
        var evidence = Evidence(pin, snapshot, items);
        return Obj(new { session, evidence, advanced, stagnant = tracker.Stagnant, stopped = tracker.Stopped });
    }

    private JsonObject? InspectDecisions(JsonObject current, string snapshot, int round)
    {
        if (register == null) return null;
        var spec = request.O("decisionRegister");
        if (!artifacts.ContainsKey("decisionHistory"))
        {
            artifacts["convergenceVersion"] = 2;
            artifacts["decisionRegister"] = spec.DeepClone();
            artifacts["decisionHistory"] = new JsonArray();
        }
        var evidence = Evidence(actors.Policy.DecisionPin!, snapshot, register.Evaluate(current, Digest));
        var observation = Obj(new { session = $"{run}/{round}", evidence });
        artifacts.A("decisionHistory").Add(observation);
        Event("decisions-checked", new { round, snapshot, receipt = Digest(observation) });
        return Obj(new { register = spec, evidence });
    }

    private static void RouteDecisions(JsonObject evidence, JsonObject current, JsonArray findings, List<ArtifactVeto> vetoes)
    {
        foreach (var decision in evidence.A("decisions"))
        foreach (var check in decision.A("checks").Where(c => !(bool)c!["passed"]!))
        {
            string origin = check.S("origin");
            var finding = Obj(new { reviewer = DecisionVerifier.Value, origin,
                issue = decision.S("id") + "/" + check.S("id") + ": " + check.S("reason") });
            findings.Add(finding);
            vetoes.Add(new(new(origin), new(Digest(current[origin])), DecisionVerifier, new(Digest(finding))));
        }
    }

    private void AttachRegister(JsonObject context)
    {
        if (register != null) context["decisionRegister"] = request["decisionRegister"]!.DeepClone();
    }

    private static string DecisionApproval(JsonObject plan, JsonObject record) =>
        Digest(Obj(new { history = plan["decisionHistory"], votes = record["votes"] }));

    private void VerifyDecisions(JsonObject record, JsonObject design)
    {
        if (register == null)
        {
            Require(!record.ContainsKey("decisionEvidence") && !Plan.ContainsKey("approvedDecisions") &&
                !Plan.ContainsKey("decisionHistory"), "missing decision register");
            return;
        }
        var pin = actors.Policy.DecisionPin!;
        Require(Digest(Plan["decisionRegister"]) == pin && JsonNode.DeepEquals(design, Plan["design"]) &&
            Plan.S("approvedSnapshot") == Snapshot(Plan.O("inventory"), Plan.O("architecture"), design) &&
            record.S("snapshot") == Plan.S("approvedSnapshot"));
        var source = Obj(new { inventory = Plan["inventory"], architecture = Plan["architecture"], design });
        var checks = register.Evaluate(source, Digest);
        var evidence = Evidence(pin, record.S("snapshot"), checks);
        var last = Plan.A("decisionHistory").Last()!.AsObject();
        if (last.ContainsKey("continuity") || record.ContainsKey("assessments"))
            foreach (var role in Reviewers)
            {
                var receipt = last.O("continuity").O(role);
                var assessment = record.O("assessments").O(role);
                Require(Approval(assessment) && receipt.S("assessment") == Digest(assessment) &&
                    receipt.S("effective") == Digest(record.O("votes")[role]), "approval lineage drift");
            }
        Require(checks.All(d => !d.Reopened) && JsonNode.DeepEquals(Plan.A("decisionHistory").Last()!["evidence"], evidence)
            && record.S("decisionEvidence") == Digest(evidence) &&
            Plan.S("approvedDecisions") == DecisionApproval(Plan, record),
            "decision approval drift");
    }

    // Offline inspection never instantiates an actor or infers an approval from historical votes.
    internal static async Task<int> ReplayDecisions(TextReader input, TextWriter output, TextWriter error)
    {
        try
        {
            var batch = Read(await input.ReadToEndAsync());
            string contract = batch.S("contract"), pin = batch.S("pin");
            var rules = Compile(batch.O("register"), pin, contract, batch.A("work"));
            // Legacy, evidence-only datasets have no votes. Never apply their coverage statistic to production.
            var tracker = new DecisionProgress();
            var convergence = NewPanel(batch["individualConvergence"]?.GetValue<bool>() == true);
            bool reviewed = batch.A("sessions").Any(s => s!.AsObject().ContainsKey("votes"));
            var sessions = new HashSet<string>();
            var history = new JsonArray();
            foreach (var item in batch.A("sessions"))
            {
                var source = item.O("source");
                var snapshot = Digest(Obj(new { contract, inventory = source.O("inventory"),
                    architecture = source.O("architecture"), design = source.O("design") }));
                Require(source.Count == 3 && snapshot == item.S("snapshot"), "stale decision source");
                string session = item.S("session");
                Require(!string.IsNullOrWhiteSpace(session) && sessions.Add(session));
                if (reviewed)
                {
                    var observation = Obj(new { session, evidence = Evidence(pin, snapshot, rules.Evaluate(source, Digest)) });
                    ScorePanel(convergence, observation, item.O("votes"));
                    history.Add(observation);
                    if (convergence.Stopped || convergence.Unanimous) break;
                }
                else
                {
                    history.Add(Observe(rules, tracker, session, pin, snapshot, source));
                    if (tracker.Stopped) break;
                }
            }
            Require(history.Count > 0);
            await output.WriteAsync(Encode(Obj(new { pin, history, stopped = reviewed ? convergence.Stopped : tracker.Stopped, approved = false })));
            return FactoryCli.Ok;
        }
        catch (Exception)
        {
            await error.WriteLineAsync("decision-replay-refused");
            return FactoryCli.Refused;
        }
    }
}
