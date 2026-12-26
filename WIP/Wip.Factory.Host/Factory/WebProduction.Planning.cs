using System.Text.Json;
using System.Text.Json.Nodes;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal sealed partial class WebProduction
{
    private const int ReviewLimit = 24_576;
    private const string DesignTask = """
        Produce a complete replacement design, including every journey and recovery, even when the prior design is absent.
        Treat each input section as evidence. Follow this output schema regardless of the input format.
        Return one JSON object with three nonempty arrays named system, accessibility and screens.
        Specify visual tokens, geometry and accessible layout. Every screen must include id, route, viewport, layout,
        states and controls. Use the exact field names. Include loading, empty, pending, error, denial and success states.
        Use precisely this JSON shape with real values, replacing every placeholder.
        {"system":["visual rule"],"accessibility":["accessibility rule"],"screens":[{"id":"screen id","route":"exact route template","viewport":"dimensions","layout":"geometry","states":["state and recovery"],"controls":["control and behavior"]}]}
        Use compact plain strings in these arrays. No nested maps, markup or quoted prose in strings.
        Group related states under their route and aim for 4000 tokens without omitting required behavior.
        Never return an acknowledgement, diff, wrapper, reference to an earlier version or empty object.
        """;

    internal static void CheckDesign(JsonObject design)
    {
        foreach (var name in new[] { "system", "accessibility", "screens" })
            if (design[name] is not JsonArray { Count: > 0 }) throw new JsonException("missing " + name);
        foreach (var screen in design.A("screens"))
            foreach (var key in new[] { "id", "route", "viewport", "layout", "states", "controls" })
                if (screen is not JsonObject row || row[key] == null || Encode(row[key]) is "[]" or "\"\"" or "{}")
                    throw new JsonException("incomplete screen " + key);
    }

    internal static void CheckDesignVote(JsonObject vote)
    {
        if (vote["approve"] is not JsonValue flag || !flag.TryGetValue<bool>(out var approval) ||
            vote["blockers"] is not JsonArray blockers || approval != (blockers.Count == 0) ||
            vote["evidence"] is not JsonArray { Count: > 0 } evidence ||
            evidence.Any(e => e is not JsonObject { Count: > 0 } &&
                !(e is JsonValue item && item.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))))
            throw new JsonException("invalid vote, evidence or blockers");
    }

    private const string Vote = " Return {approve:boolean,blockers:[concrete contradictions],evidence:[specific observations]}. Only approve with supporting evidence and no blockers.";
    private static readonly string[] Reviewers = ["strategic", "tactical", "review"];

    private static bool Approval(JsonObject vote)
    {
        bool approved = (bool)vote["approve"]!;
        Require(vote.A("evidence").Count > 0 && vote.A("evidence").All(v => v is JsonObject { Count: > 0 } ||
            v is JsonValue && !string.IsNullOrWhiteSpace(v.GetValue<string>())) &&
            approved == (vote.A("blockers").Count == 0));
        return approved;
    }

    private static void ValidateVotes(JsonObject votes, params string[] roles) =>
        Require(votes.Count == roles.Length && roles.All(role => Approval(votes.O(role))), "veto or missing vote");

    private JsonObject ApprovedDesign()
    {
        var planning = request.O("planning");
        Require(planning.S("contract") == Contract && planning.S("state") == "design-approved");
        var record = Plan.A("reviews").Last()!;
        var design = record.O("design");
        Require(Digest(design) == record.S("digest") && record.S("digest") == Plan.S("approved"));
        if (record.AsObject().ContainsKey("snapshot") || Plan.ContainsKey("approvedSnapshot") || Plan.ContainsKey("repairs"))
        {
            var snapshot = Snapshot(Plan.O("inventory"), Plan.O("architecture"), design);
            Require(record.S("snapshot") == snapshot && Plan.S("approvedSnapshot") == snapshot);
        }
        VerifyDecisions(record.AsObject(), design);
        ValidateVotes(record.O("votes"), Reviewers);
        return design;
    }

    private JsonObject Amendment()
    {
        var change = request.O("amendment");
        var last = change.A("events").Last()!;
        var changes = change["artifacts"].O("changes");
        Require(change.S("contract") == Contract && change.S("state") == "amendments-approved"
            && last.S("kind") == "amendments-approved" && last.S("design") == Plan.S("approved")
            && last.S("delta") == Digest(changes));
        ValidateVotes(change["artifacts"].O("votes"), "tactical", "review");
        if (change["artifacts"]!["strategic"] is JsonObject strategic) Require(Approval(strategic));
        return changes;
    }

    private async Task PlanAsync()
    {
        var inventory = request["priorInventory"]?.AsObject();
        if (inventory != null)
        {
            Require(Digest(inventory) == request.S("inventoryPin"));
            Event("restored-inventory", new { parent = request["parent"], pin = Digest(inventory) });
        }
        else inventory = await Ask("requirements",
            "Decompose all cases once into {version,requirements:[{id,behavior,cases:[caseId],component}],milestones:[{id,requires,owner,outcome,criteria,budget,failure,recovery,commands}],routes,roleMatrix}. Preserve work order, edges and deferrals.", new(), 7800);
        artifacts["inventory"] = inventory.DeepClone();
        ValidateInventory(inventory);
        await GenerateArchitecture(inventory);
    }

    private void ValidateInventory(JsonObject inventory)
    {
        var work = Work;
        Require(inventory.A("requirements").SelectMany(x => x.A("cases").Strings()).Order()
            .SequenceEqual(work.SelectMany(x => x.A("cases").Strings()).Order()));
        var milestones = inventory.A("milestones");
        Require(milestones.Count == work.Count);
        for (int i = 0; i < work.Count; i++)
        {
            var m = milestones[i]!;
            Require(m.S("id") == work[i].S("id") && JsonNode.DeepEquals(m["requires"], work[i]!["requires"]));
            foreach (string key in new[] { "owner", "outcome", "criteria", "budget", "failure", "recovery", "commands" })
                Require(m[key] != null && Encode(m[key]) is not ("[]" or "{}" or "\"\"" or "false" or "0"));
        }
    }

    private async Task GenerateArchitecture(JsonObject inventory)
    {
        var context = inventory.DeepClone().AsObject();
        AttachRegister(context);
        var architecture = await Ask("strategic",
            "Design incremental Rust/WASM components, HTTP routes, exact contracts and integration ownership. Return nonempty string arrays under domain, components, decisions, protocol, storage, dependencies, validation.", context, 16384);
        foreach (string key in new[] { "domain", "components", "decisions", "protocol", "storage", "dependencies", "validation" })
            Require(architecture.A(key).Count > 0);
        artifacts["architecture"] = architecture;
        artifacts["reviews"] = new JsonArray();
        Event("planned", new { });
        await DesignRounds();
    }

    private async Task DesignAsync()
    {
        Require(request["planning"].S("contract") == Contract);
        foreach (var (key, value) in Plan) if (key is "inventory" or "architecture" or "reviews")
                artifacts[key] = value!.DeepClone();
        Event("reopened-design", new { parent = request["planning"]!["run"] });
        await DesignRounds();
    }

    private async Task DesignRounds()
    {
        if (actors.Policy.PropagateVetoes)
        {
            await ResolveVetoes();
            return;
        }
        var reviews = artifacts.A("reviews");
        var architecture = artifacts.O("architecture");
        for (int round = 1; round <= 3; round++)
        {
            var input = Obj(new { inventory = artifacts["inventory"], architecture, prior = reviews.LastOrDefault() });
            var design = await Ask("designer", DesignTask, input, 16384);
            var record = Obj(new { design, digest = Digest(design), votes = new { } });
            reviews.Add(record);
            bool approved = true;
            var batch = new List<ReviewJob>();
            foreach (var role in Reviewers)
            {
                var focus = role switch
                {
                    "strategic" => "journeys and domain boundaries",
                    "tactical" => "protocol, state and implementability",
                    _ => "accessibility, responsive UI and copy"
                };
                batch.Add(new(role, role, "Review this design for " + focus + ". Stay within this review focus. Group issues by root cause and cite one concrete trace per cause. Keep the JSON concise, preserving every distinct blocker." + Vote, Obj(new { architecture, design }), ReviewLimit));
            }
            var responses = await ReviewsAsync(batch, designPanel: true);
            foreach (var role in Reviewers)
            {
                var vote = responses[role];
                record["votes"]![role] = vote;
                approved &= Approval(vote);
            }
            if (approved)
            {
                artifacts["approved"] = Digest(design);
                state = "design-approved";
                Event(state, new { digest = Digest(design) });
                return;
            }
            Event("design-rejected", new { attempt = round });
        }
        state = "design-hold";
    }

    private async Task AmendAsync()
    {
        var design = ApprovedDesign();
        var input = Obj(new { architecture = Plan["architecture"], approvedDesign = design });
        AttachRegister(input);
        JsonObject changes;
        string? before = null;
        if (request.ContainsKey("statusExtension"))
        {
            changes = Amendment().DeepClone().AsObject();
            before = Digest(changes);
            var rules = changes.A("rules");
            Require(request.S("statusExtension") == before && rules.Count == 22 &&
                rules[17]!.GetValue<string>().StartsWith("R18 STATUS MAP is total:", StringComparison.Ordinal) &&
                !rules[17]!.GetValue<string>().Contains("503"));
            rules[17] = rules[17]!.GetValue<string>() + " For API server failures only, extend this map with 503 for temporary store unavailability and 500 for unexpected internal failure. Keep the existing JSON error envelope with a stable code, opaque request ID and safe fixed pt-BR message. Never expose internal error strings or secrets. These responses cannot replace any existing client or business refusal. A 5xx does not establish whether a commit occurred. For uncertain submits reconcile or retry the identical command and key. Verify both envelopes, rollback before commit and lost acknowledgement after commit under I12 and I11 and retain all existing refusal and replay checks.";
            changes["version"] = changes.S("version") + "+server-errors.1";
        }
        else
        {
            var issues = new JsonObject();
            foreach (var review in Plan.A("reviews"))
                foreach (var (role, vote) in review.O("votes"))
                    foreach (var issue in vote.A("blockers"))
                        issues[issues.Count.ToString()] = Obj(new { role, issue });
            Require(issues.Count > 0);
            input["issues"] = issues;
            if (request["priorVeto"] is JsonObject prior)
            {
                Require(prior.S("contract") == Contract && prior.S("state") == "amendments-veto");
                input["conflicts"] = prior["artifacts"]!.DeepClone();
            }
            changes = await Ask("strategic", "Resolve each indexed contradiction without changing the approved layout. Return {version,rules,amendments:{index:disposition}}.", input, 14600);
            Require(changes.O("amendments").Count == issues.Count &&
                issues.All(x => !string.IsNullOrWhiteSpace(changes["amendments"].S(x.Key))));
        }
        artifacts["changes"] = changes;
        input["amendments"] = changes.DeepClone();
        var votes = new JsonObject();
        artifacts["votes"] = votes;
        bool approved = true;
        var roles = Reviewers.Where(r => before != null || r != "strategic").ToArray();
        var responses = await ReviewsAsync(roles.Select(role => new ReviewJob(role, role,
            "Audit amendments for contradictions, integration and design regressions." + Vote,
            input.DeepClone().AsObject(), ReviewLimit)).ToList());
        foreach (var role in roles)
        {
            var vote = responses[role];
            (role == "strategic" ? artifacts : votes)[role] = vote;
            approved &= Approval(vote);
        }
        state = approved ? "amendments-approved" : "amendments-veto";
        Event(state, new
        {
            parent = request[before == null ? "planning" : "amendment"]!["run"],
            before,
            delta = Digest(changes),
            design = Digest(design)
        });
    }
}
