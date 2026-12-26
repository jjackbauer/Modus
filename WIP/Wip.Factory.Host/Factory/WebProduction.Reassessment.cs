using System.Text.Json.Nodes;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal sealed partial class WebProduction
{
    private static JsonObject Select(JsonObject source, IEnumerable<string> keys)
    {
        var result = new JsonObject();
        foreach (var key in keys) result[key] = source[key]?.DeepClone();
        return result;
    }

    private static string Quote(JsonObject files, string path, int from, int to)
    {
        string[] lines = Lines(files.S(path));
        Require(from >= 1 && from <= to && to <= lines.Length, "bad excerpt range");
        return string.Join('\n', lines[(from - 1)..to].Select(x => x.TrimEnd('\n', '\r')));
    }

    private JsonObject ValidatePair(JsonObject scope)
    {
        var record = request.O("results");
        var observations = record.O("observations");
        foreach (var key in new[] { "source", "tree", "contract" }) Require(scope.S(key) == observations.S(key));
        Require((bool)observations["V01"]! && !(bool)observations["release"]!);
        var controls = observations.O("V02");
        Require(controls["stale"] != null && Encode(controls["stale"]) is not ("false" or "[]" or "{}" or "0" or "\"\""));
        var keys = controls["controls"] is JsonObject obj ? obj.Select(x => x.Key) : controls.A("controls").Strings();
        Require(keys.ToHashSet().SetEquals(["price", "write", "kitchen"]));
        var shards = observations.O("shards").Select(x => x.Value!).ToArray();
        var selected = record.A("selected").Select(x => x!.GetValue<long>()).ToArray();
        var successful = record.A("attempts").Where(x => x.S("conclusion") == "success").Select(x => x!["id"]!.GetValue<long>());
        var runs = shards.Select(x => x["run"]!.GetValue<long>()).ToHashSet();
        Require(runs.Count == 15 && selected.Length == 15 && runs.SetEquals(selected) && runs.IsSubsetOf(successful));
        var pair = scope.A("independentRuns");
        Require(pair.Count == 2 && pair.Select(x => x!["fixture"].S("id")).Distinct().Count() == 2);
        foreach (var test in pair)
        {
            var observed = shards.Where(x => x.S("fixture") == test!["fixture"].S("id"))
                .SelectMany(x => x["cases"]?.AsArray().Strings() ?? []).Order().ToArray();
            Require(observed.Length == 29 && observed.SequenceEqual(test.A("required").Strings().Order()));
        }
        return observations;
    }

    private static void Ballot(JsonObject vote, JsonObject claims)
    {
        var rows = vote.O("judgments");
        Require(rows.Count == claims.Count && claims.All(x => rows.ContainsKey(x.Key)));
        foreach (var (_, row) in rows)
            Require(row.S("status") is "resolved" or "refuted" or "open" or "outside"
                && !string.IsNullOrWhiteSpace(row.S("basis")));
        var blockers = vote.A("blockers").Strings();
        Require(blockers.All(s => !string.IsNullOrWhiteSpace(s)) && (bool)vote["approve"]! == (blockers.Length == 0)
            && (blockers.Length > 0 || rows.All(x => x.Value.S("status") != "open")));
    }

    private static void Reconcile(JsonObject vote)
    {
        var rows = vote.O("judgments");
        var openRows = rows.Where(x => x.Value.S("status") == "open").ToDictionary(x => x.Key, x => x.Value.S("basis"));
        var named = new Dictionary<string, List<string>>();
        var unassigned = new List<string>();
        foreach (var reason in vote.A("blockers").Strings())
        {
            var parts = reason.Trim().Split(':', 2);
            if (parts.Length != 2 || !rows.ContainsKey(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
                unassigned.Add(reason);
            else
            {
                named.TryAdd(parts[0], []);
                named[parts[0]].Add(reason);
            }
        }
        var ids = openRows.Keys.Union(named.Keys).Order().ToArray();
        var rowOnly = openRows.Keys.Except(named.Keys).Order().ToArray();
        vote["objections"] = Obj(new { ids, openRows, named, unassigned, rowOnly, summaryOnly = named.Keys.Except(openRows.Keys).Order() });
        foreach (var key in rowOnly) vote.A("blockers").Add(key + ": " + openRows[key]);
        Require((bool)vote["approve"]! == (ids.Length == 0 && unassigned.Count == 0));
    }

    private async Task ReassessAsync()
    {
        Require((int)request["reviewProtocol"]! == 2);
        var scope = request.O("scopePin");
        var design = ApprovedDesign();
        var amendment = Amendment();
        Require(scope.S("contract") == Contract && scope.S("design") == Digest(design) && scope.S("amendment") == Digest(amendment));
        var files = request.O("files");
        Files(files);
        Require(files.Count == scope.O("files").Count && files.All(x => scope["files"].S(x.Key) == Hash(files.S(x.Key))));
        var observations = ValidatePair(scope);
        var claims = new JsonObject();
        foreach (var (trial, prior) in request.O("prior"))
        {
            var review = prior.O("review");
            Require(prior.S("digest") == Digest(review) && !(bool)review["approve"]! && review.A("blockers").Count > 0);
            int i = 0;
            foreach (var objection in review.A("blockers")) claims[trial + "-" + (++i)] = objection!.DeepClone();
        }
        Require(claims.Count > 0 && request.O("prior").ContainsKey(scope["trial"]!.ToString()));
        var excerpts = new JsonObject();
        foreach (var (path, ranges) in request.O("ranges"))
            foreach (var range in ranges!.AsArray())
                excerpts[path + "#" + range![0]] = Quote(files, path, (int)range[0]!, (int)range[1]!);
        Require(Digest(excerpts) == request.S("excerptDigest"));
        var inspection = request.O("inspection");
        var exhibits = inspection.O("exhibits");
        string[] topics = ["lifecycle", "setup", "orders", "operations"];
        Require(exhibits.Count == claims.Count && exhibits.Select(x => x.Value.S("topic")).ToHashSet().SetEquals(topics));
        foreach (var (id, entry) in exhibits)
        {
            Require(claims.ContainsKey(id));
            foreach (var (label, value) in entry.O("exactCandidateLines"))
            {
                var parts = label.Split('#');
                var bounds = parts[1].Split('-');
                Require(parts.Length == 2 && bounds.Length == 2 &&
                    Quote(files, parts[0], int.Parse(bounds[0]), int.Parse(bounds[1])) == value!.GetValue<string>());
            }
        }
        var instructions = Obj(new
        {
            requiredJudgmentKeysInOrder = claims.Select(x => x.Key).Order(StringComparer.Ordinal),
            exactCount = claims.Count,
            allowedStatuses = new[] { "open", "resolved", "refuted", "outside" },
            check = "Return only these exact judgment keys, once each. No placeholder, suffix or extra ID. Give every open issue a matching blocker with ID and reason. Include new issues in blockers, never add a judgment key. Reconcile all statuses, blockers and approval before returning.",
            protocol = 2,
            objections = "Use one ID: reason per open finding and NEW: reason for additional defects. Any open row, named blocker or further objection vetoes clearance."
        });
        var full = Obj(new
        {
            design,
            rules = amendment["rules"],
            subject = scope["source"],
            tree = scope["tree"],
            sourceExcerpts = excerpts,
            pairedObservations = observations,
            inspection = Select(inspection, inspection.Select(x => x.Key).Where(x => x != "exhibits")),
            findings = claims,
            verificationExhibits = exhibits,
            voteInstructions = instructions
        });
        AttachRegister(full);
        Event("reconsideration", new
        {
            subject = scope["source"],
            tree = scope["tree"],
            scope = Digest(scope),
            prior = Digest(request["prior"]),
            results = Digest(request["results"]),
            context = Digest(full),
            count = claims.Count
        });
        bool clear = true;
        foreach (var role in new[] { "tactical", "delivery-review" })
        {
            var key = role.Replace('-', '_');
            var combined = Obj(new { approve = true, blockers = Array.Empty<string>(), judgments = new { } });
            var batch = new List<ReviewJob>();
            foreach (var topic in topics)
            {
                var ids = exhibits.Where(x => x.Value.S("topic") == topic).Select(x => x.Key).Order().ToArray();
                var subset = Select(exhibits, ids);
                var evidence = Select(inspection, ["limits", "comparison", "history", "evidence", "contractEvidence"]);
                evidence["measurements"] = Obj(inspection.O("screens").ToDictionary(x => x.Key, x => x.Value!["measurements"]));
                var reviews = inspection.O("reviewEvidence");
                evidence["reviewEvidence"] = Select(reviews, reviews.Select(x => x.Key).Where(x => x != "prior287"));
                foreach (var (reviewer, prior) in reviews.O("prior287"))
                {
                    var opened = prior.O("openFindings");
                    evidence[reviewer + "287"] = Select(opened, ids.Where(opened.ContainsKey));
                }
                var source = new JsonObject();
                foreach (var (_, entry) in subset)
                    foreach (var (name, body) in entry.O("exactCandidateLines")) source[name] = body!.DeepClone();
                foreach (var (name, body) in excerpts)
                    if ((topic == "operations" && (name.Contains("store/src/tracking.rs") || name.Contains("staff.rs#736"))) ||
                        (topic == "orders" && (name.Contains("pricing.rs") || name.Contains("store/src/checkout.rs#497"))))
                        source[name] = body!.DeepClone();
                var perTopic = instructions.DeepClone();
                perTopic["requiredJudgmentKeysInOrder"] = Arr(ids.Select(x => JsonValue.Create(x)));
                perTopic["exactCount"] = ids.Length;
                var view = Obj(new
                {
                    voteInstructions = perTopic,
                    topic,
                    design,
                    rules = amendment["rules"],
                    subject = scope["source"],
                    tree = scope["tree"],
                    pairedObservations = observations,
                    verificationExhibits = subset,
                    findings = Select(claims, ids),
                    inspection = evidence,
                    sourceExcerpts = source,
                    carryForward = subset.Where(x => x.Value!["priorObjections"] != null)
                        .ToDictionary(x => x.Key, x => x.Value!["priorObjections"])
                });
                batch.Add(new(topic, role, "Challenge all earlier claims and inspection notes against exact source, cases and observations. Return {approve:boolean,blockers:[ID: reason],judgments:{id:{status,basis}}}. Judge each supplied finding once. Status must be resolved, refuted, outside or open. Cite evidence. Every open or new issue must veto. No release authority.", view, ReviewLimit));
            }
            var responses = await ReviewsAsync(batch);
            foreach (var job in batch)
            {
                var topic = job.Key;
                var subset = job.Context.O("verificationExhibits");
                var vote = responses[topic];
                artifacts[key + "_" + topic] = vote;
                Ballot(vote, subset);
                foreach (var reason in vote.A("blockers").Strings()) combined.A("blockers").Add(reason);
                foreach (var (id, row) in vote.O("judgments")) combined["judgments"]![id] = row!.DeepClone();
                if (!(bool)vote["approve"]!) combined["approve"] = false;
            }
            Ballot(combined, claims);
            Reconcile(combined);
            clear &= (bool)combined["approve"]!;
            artifacts[key] = combined;
        }
        state = clear ? "reassessment-clear" : "reassessment-veto";
        Event(state, new { subject = scope["source"], votes = Digest(artifacts) });
    }
}
