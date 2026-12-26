using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal sealed partial class WebProduction
{
    private JsonObject Milestone()
    {
        var work = Work;
        var item = work.Skip(1).SkipLast(1).Single(n => n.S("id") == request.S("work"))!.AsObject();
        var verified = request.A("verified").Strings();
        var known = new HashSet<string>();
        Require(!verified.Contains(item.S("id")));
        foreach (var node in work)
        {
            var id = node.S("id");
            if (verified.Contains(id) || node == item)
                Require(node.A("requires").Strings().All(known.Contains), "missing prerequisite");
            if (verified.Contains(id)) known.Add(id);
        }
        Require(known.Count == verified.Length);
        return item;
    }

    private async Task CorrectPlan()
    {
        var commands = request.A("interfaces").Strings();
        Require(commands.Length > 0 && commands.All(c => Regex.IsMatch(c, @"\A\./[\w-]+(?: [\w-]+)+\z",
            RegexOptions.ECMAScript) && request["docs"].S("GOAL.md").Contains(c, StringComparison.Ordinal)));
        var inventory = Plan.O("inventory").DeepClone().AsObject();
        var milestones = inventory.A("milestones");
        var result = await Ask("requirements", "Return {commands:{workId:[zero-based indices]}} using only authorized commands, including full verification.",
            Obj(new { milestones = Arr(milestones.Skip(1).SkipLast(1)), interfaces = commands.Select((c, i) => new object[] { i, c }) }), 2500);
        for (int i = 0; i < milestones.Count; i++)
        {
            var row = milestones[i]!;
            if (i == 0 || i == milestones.Count - 1) { row["commands"] = new JsonArray(); row["external"] = true; }
            else
            {
                var selected = result["commands"].A(row.S("id"));
                Require(selected.Count > 0);
                row["commands"] = Arr(selected.Select(x => JsonValue.Create(commands[(int)x!])));
            }
        }
        artifacts["selections"] = result;
        artifacts["inventory"] = inventory;
        Event("plan-corrected", new { digest = Digest(milestones) });
    }

    private JsonObject Dependencies(JsonObject item, JsonObject gate)
    {
        var command = gate.S("command");
        var cases = gate.A("cases").Strings();
        var commands = Plan["inventory"].A("milestones").Single(x => x.S("id") == item.S("id")).A("commands").Strings();
        Require(gate.Count == 2 && commands.Contains(command) && request["docs"].S("GOAL.md").Split('\n')
            .SelectMany(x => x.Split('|')).Any(x => x.Trim() == command) && cases.Length > 0 && cases.Distinct().Count() == cases.Length);
        var downstream = new HashSet<string> { item.S("id") };
        var dependencies = new JsonArray();
        foreach (var node in Work.SkipLast(1))
        {
            if (!node.A("requires").Strings().Any(downstream.Contains)) continue;
            downstream.Add(node.S("id"));
            var matches = node.A("cases").Strings().Intersect(cases).Order().ToArray();
            if (matches.Length > 0) dependencies.Add(Obj(new { owner = node!["id"], cases = matches }));
        }
        Require(dependencies.Sum(d => d.A("cases").Count) == cases.Length);
        return Obj(new
        {
            command,
            work = item["id"],
            dependencies,
            policy = "Implement prerequisites within current path ownership only. Preserve every full gate. No skips, placeholder passes or reassignment. Owners still require independent verification."
        });
    }

    private string Target(JsonObject context)
    {
        if (request["findings"] is not JsonArray { Count: > 0 } history)
        {
            Require(context.O("files").Count == 0 || request.S("work") != Work[1].S("id"));
            return "implementation";
        }
        var last = history.Last()!;
        Require(last["proof"] != null && Encode(last["proof"]) is not ("null" or "false" or "[]" or "{}" or "\"\"")
            && !string.IsNullOrWhiteSpace(last.S("hypothesis")));
        var previous = history.SkipLast(1).Where(x => x.S("case") == last.S("case") &&
            x.S("invariant") == last.S("invariant")).ToArray();
        if (previous.Length > 0)
            Require(last.S("refutes") == previous[^1].S("hypothesis") &&
                previous.All(x => x.S("hypothesis") != last.S("hypothesis")) &&
                !JsonNode.DeepEquals(last["intervention"], previous[^1]!["intervention"]), "stagnation");
        context["diagnosis"] = last.DeepClone();
        return last.S("origin") switch
        {
            "product" => "implementation",
            "test" => "test-engineering",
            _ => throw new InvalidDataException("misrouted failure")
        };
    }

    private JsonObject Resume(JsonObject parent, JsonObject context)
    {
        Require(parent.S("run") != run && parent.S("contract") == Contract && parent.S("state") == "hold" &&
            !(bool)parent["accepted"]! && JsonNode.DeepEquals(parent["scope"], request["scope"]));
        var prior = parent.A("events");
        var last = prior.Last()!;
        Require(last.S("kind") == "fault" && last.S("message") is "context bound exceeded" or "budget exhausted"
            && !prior.Any(e => e.S("kind") == "review-resumed" || e.S("kind") == "generated" && e.S("role") != "implementation"));
        string head = new('0', 64);
        var rows = parent.S("ledger").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(Read).ToArray();
        foreach (var row in rows)
        {
            Require(row.S("previous") == head && Digest(Arr([JsonValue.Create(head), row["data"]])) == row.S("digest"));
            head = row.S("digest");
        }
        var generation = prior.Single(x => x.S("kind") == "generated")!;
        int id = (int)generation["session"]!;
        Require(head == parent.S("head") && rows.Length is 3 or 5 && id is 1 or 2 &&
            rows[1]["data"].S("role") == "implementation");
        if (rows.Length == 5)
        {
            var retry = rows[3].O("data");
            var finish = rows[4].O("data");
            if (id == 2)
                Require(retry.S("prefix") == rows[1]["data"].S("prefix") && (int)retry["retryOf"]! == 1 &&
                    rows[2]["data"].S("status") == "failed" && rows[2]["data"].S("error").StartsWith("record-format", StringComparison.Ordinal));
            else Require(last.S("message") == "budget exhausted" && retry.S("role") == "delivery-review" &&
                retry.S("event") == "reserve" && (int)retry["id"]! == 2 && retry["retryOf"] == null &&
                finish.S("event") == "finish" && (int)finish["id"]! == 2 && finish.S("status") == "failed" &&
                finish["result"] == null && Regex.IsMatch(finish.S("error"), @"^json-syntax-at-[0-9]+$") &&
                (long)finish["estimateHighNano"]! > 0 && (long)finish["estimateHighNano"]! <= (long)retry["reservedNano"]! &&
                prior[^2].S("kind") == "reformat" && (int)prior[^2]!["session"]! == 2 &&
                prior[^2].S("reason") == "session 2 failed (" + finish.S("error") + ")");
        }
        var start = rows[2 * id - 1].O("data");
        var done = rows[2 * id].O("data");
        var edits = parent.O("edits");
        Require(start.S("event") == "reserve" && start.S("role") == "implementation" && (int)start["id"]! == id &&
            done.S("event") == "finish" && done.S("status") == "succeeded" && (int)done["id"]! == id &&
            done.S("result") == Digest(edits) && generation.S("artifact") == Digest(edits));
        Require(prior.Single(x => x.S("kind") == "requested" && x.S("role") == "implementation").S("context") == Digest(context));
        Event("review-resumed", new { parent = parent["run"], receipt = Digest(parent) });
        return edits;
    }

    private async Task ImplementAsync()
    {
        var item = Milestone();
        var design = ApprovedDesign();
        var files = request.O("files");
        if (files.Count > 0) Files(files);
        Require(Digest(files) == request.S("base"));
        if (request["replan"]?.GetValue<bool>() == true) await CorrectPlan();
        var context = Obj(new
        {
            item,
            architecture = Plan["architecture"],
            approvedDesign = design,
            matrix = Plan["inventory"]!["roleMatrix"],
            files
        });
        AttachRegister(context);
        if (request["gateDependencies"] is JsonObject gate)
        {
            context["gateDependencies"] = Dependencies(item, gate);
            Event("gate-dependencies", new
            {
                work = item["id"],
                projection = Digest(context["gateDependencies"]),
                owners = context["gateDependencies"].A("dependencies").Select(x => x.S("owner"))
            });
        }
        if (request["amendment"] != null)
        {
            context["bindingSupersedingRules"] = Amendment().DeepClone();
            Event("contract-update", new { parent = request["amendment"]!["run"], digest = Digest(context["bindingSupersedingRules"]) });
        }
        string role = Target(context);
        string[]? owned = null;
        if (request["scope"] is JsonObject scope)
        {
            owned = scope.A("owned").Strings();
            Require(owned.Length > 0);
            context["scope"] = scope.DeepClone();
        }
        Event("implementation-requested", new { @base = request["base"], work = item["id"], design = Digest(design) });
        bool exact = request["exactEdits"]?.GetValue<bool>() == true;
        var parent = request["resumeReview"]?.AsObject();
        Require(!exact || role == "implementation" && owned != null);
        Require(parent == null || exact);
        string task = "Implement only the scoped milestone or diagnosis, including required tests. Preserve unrelated behavior, gates and dependencies. Return {files:{relativePath:string}} for changed files only. Never edit Cargo.lock or paths outside scope. ";
        if (role == "test-engineering") task += "Repair only defective Rust test witnesses. No weakened assertions, ignored tests or altered case IDs. ";
        task += exact ? "Each value is one or more exact @@SEARCH\\nold lines\\n@@REPLACE\\nnew lines\\n blocks against the original file. Use @@CREATE\\n then full content only for explicitly owned new paths." : "Return complete file contents.";
        void ValidateExact(JsonObject reply)
        {
            if (reply["files"] is not JsonObject { Count: > 0 } delta)
                throw new System.Text.Json.JsonException("provide changed files as a non-empty files object");
            foreach (var (path, value) in delta)
            {
                if (!Text(value) || !owned!.Any(p => p == path || p.EndsWith('/') && path.StartsWith(p, StringComparison.Ordinal)))
                    throw new System.Text.Json.JsonException("each edit needs a literal owned path and string value");
                try { Expand(files[path]?.GetValue<string>(), value!.GetValue<string>()); }
                catch (InvalidDataException ex)
                {
                    int block = 0;
                    foreach (var edit in value!.GetValue<string>().Split("@@SEARCH\n").Skip(1))
                    {
                        block++;
                        var before = edit.Split("@@REPLACE\n")[0];
                        if (files[path] is JsonValue file && !before.Contains("@@UNTIL\n", StringComparison.Ordinal)
                            && file.GetValue<string>().Split(before).Length != 2)
                            throw new System.Text.Json.JsonException($"SEARCH {block} of {path} must match exactly once including indentation. Use a short unique complete line from the original. Return ALL edits.");
                    }
                    throw new System.Text.Json.JsonException($"invalid edit in {path}: {ex.Message}. Use disjoint, complete, unique lines from the original.");
                }
            }
        }
        var raw = parent == null ? await Ask(role, task, context, exact ? 12000 : 40000,
            validate: exact && register != null && request.ContainsKey("designPin") ? ValidateExact : null) : Resume(parent, context);
        var changes = raw.O("files").DeepClone().AsObject();
        Files(changes);
        foreach (var path in changes.Select(x => x.Key).ToArray())
        {
            Require(!Path.GetFileName(path).Equals("Cargo.lock", StringComparison.OrdinalIgnoreCase));
            Require(owned == null || owned.Any(p => p == path || p.EndsWith('/') && path.StartsWith(p, StringComparison.Ordinal)), "ownership conflict");
            if (exact)
            {
                Require(files.ContainsKey(path) || owned!.Contains(path));
                changes[path] = Expand(files[path]?.GetValue<string>(), changes.S(path));
            }
            if (role == "test-engineering")
                Require(files.ContainsKey(path) && path.Split('/').Contains("tests") && path.EndsWith(".rs", StringComparison.Ordinal)
                    && !changes.S(path).Contains("#[ignore") && changes.S(path).Split("#[test]").Length >= files.S(path).Split("#[test]").Length);
        }
        var candidate = Overlay(files, changes);
        var coordinates = Coordinates(files, changes);
        var proposal = Obj(new { files = changes });
        if (exact)
        {
            artifacts["edits"] = raw.DeepClone();
            Event("expanded", new { edits = Digest(raw), proposal = Digest(proposal) });
        }
        else Require(JsonNode.DeepEquals(raw, proposal));
        artifacts["proposal"] = proposal;
        Event("source-proposed", new { @base = request["base"], files = Digest(candidate), work = item["id"] });
        var review = Obj(new
        {
            item,
            files = candidate,
            design,
            amendments = context["bindingSupersedingRules"],
            changedPaths = coordinates.Select(p => p.Key).Order(StringComparer.Ordinal),
            changedLines = coordinates,
            caseOwners = Work.SelectMany(w => w.A("cases").Strings().Select(c => (c, w.S("id")))).ToDictionary(x => x.c, x => x.Item2)
        });
        if (register != null && request.ContainsKey("designPin"))
        {
            review["scope"] = request["scope"]!.DeepClone();
            AttachRegister(review);
            Event("implementation-bound", new { snapshot = Plan.S("approvedSnapshot"),
                approval = Plan.S("approvedDecisions"), scope = Digest(request["scope"]), candidate = Digest(candidate) });
        }
        if (context["gateDependencies"] != null) review["gateDependencies"] = context["gateDependencies"]!.DeepClone();
        if (parent != null)
        {
            var prior = parent.A("events");
            var source = prior.Single(x => x.S("kind") == "source-proposed");
            var decision = prior.Single(x => x.S("kind") == "requested" && x.S("role") == "delivery-review");
            Require(source.S("files") == Digest(candidate) && decision.S("context") == Digest(review) &&
                prior.IndexOf(source) < prior.IndexOf(decision) && prior.IndexOf(prior.Single(x => x.S("kind") == "generated")) < prior.IndexOf(source));
        }
        void ValidateDelivery(JsonObject candidateVote)
        {
            CheckDesignVote(candidateVote);
            if (candidateVote["unverified"] is not JsonArray)
                throw new System.Text.Json.JsonException("include unverified as an array of pending runtime checks");
            if (!(bool)candidateVote["approve"]!) return;
            foreach (var (path, info) in coordinates)
                if (!candidateVote.A("evidence").OfType<JsonObject>().Any(row =>
                        Text(row["path"]) && row.S("path") == path && Text(row["trace"]) && Text(row["negative"]) &&
                        Covers(new JsonArray(row.DeepClone()), path, info)))
                    throw new System.Text.Json.JsonException("missing changed-line trace and negative for " + path +
                        ". Cite an integer line inside changedLines. Keep all objections.");
        }
        var verdict = await Ask("delivery-review", (review.ContainsKey("scope") ? "Assess this scoped increment. Distinguish unrelated pending milestone work from regressions and unmet obligations of this change. " : "") + "Inspect actual changes, unchanged callers, lifecycle, storage, integration, clean startup and false passes against milestone obligations. Never infer execution. Return {approve:boolean,blockers:[{path,defect,requirement}],unverified:[],evidence:[{path,line,trace,negative}]}. Give each changed file a concrete trace and counterexample on a changed line. List missing runtime evidence under unverified. No release authority.", review, ReviewLimit,
            validate: review.ContainsKey("scope") ? ValidateDelivery : null);
        artifacts["review"] = verdict;
        bool pass = Approval(verdict);
        Require(verdict["unverified"] is JsonArray);
        var gaps = coordinates.Where(p => !Covers(verdict.A("evidence"), p.Key, p.Value)).Select(p => p.Key).ToArray();
        if (gaps.Length > 0)
        {
            Event("review-coverage-gap", new { paths = gaps, veto = !pass });
            Require(!pass, "approval missing changed-path evidence");
            if (coordinates.Count == 1)
            {
                try
                {
                    artifacts["supplement"] = await Trace(files, changes);
                    Event("trace-supplement", new { artifact = Digest(artifacts["supplement"]) });
                }
                catch (Exception) { Event("trace-unavailable", new { }); }
            }
        }
        state = pass ? "build-pending" : "review-veto";
        Event(state, new { work = item["id"] });
    }
}
