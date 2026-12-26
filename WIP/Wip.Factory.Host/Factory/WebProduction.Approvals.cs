using System.Text.Json;
using System.Text.Json.Nodes;
using Wip.Factory.Core.Decisions;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

internal sealed partial class WebProduction
{
    private bool Conditional => request["conditionalApprovals"]?.GetValue<bool>() == true;

    private const string ImpactInstructions = """
        You previously approved. Perform an impact review of that approval, including indirect effects.
        approval.before contains ONLY the previous values of changed rows, keyed by origin/field/zero-based index.
        Null means added. Look up their current values in the CURRENT full artifacts. Old rows are not normative.
        Test your prior evidence against these changes and the current requirements. Never overlook a concrete
        contradiction even in unchanged material. Keep the standard approve, blockers and evidence fields.
        Also return impact and quotes at top level. Explain which premises survive or fail in evidence.
        * impact "retain": all premises of your approval still hold. approve true, quotes [].
        * impact "renew": a premise changed but your full re-evaluation passes. approve true.
        * impact "reopen": a changed premise or demonstrated contradiction invalidates approval. approve false.
        For renew or reopen, put ONE exact changed row key from approval.before in quotes (preferred,
        e.g. ["architecture/protocol/0"] if it changed), or ONE verbatim substring of a CURRENT changed row,
        or TWO distinct verbatim passages from current artifacts or original documents demonstrating a conflict.
        Use short literal excerpts (at least 12 characters each), no ellipses or invented references.
        Explain the causal link and the counterexample. Never drop a blocker to satisfy this format.
        """;

    private sealed record PriorPanel(string Snapshot, JsonObject Source, JsonObject Votes, bool Eligible);

    private static JsonObject BeforeRows(JsonObject prior, JsonObject current)
    {
        var delta = new JsonObject();
        foreach (var origin in Origins)
        foreach (var (field, value) in prior.O(origin))
        {
            if (value is not JsonArray old) continue;
            var rows = current.O(origin).A(field);
            for (int i = 0; i < Math.Max(old.Count, rows.Count); i++)
            {
                var before = i < old.Count ? old[i] : null;
                var after = i < rows.Count ? rows[i] : null;
                if (!JsonNode.DeepEquals(before, after))
                    delta[$"{origin}/{field}/{i}"] = before?.DeepClone();
            }
        }
        return delta;
    }

    private static bool ContainsPassage(JsonNode? node, string quote) => node switch
    {
        JsonValue v => v.TryGetValue<string>(out var text) && text.Contains(quote, StringComparison.Ordinal),
        JsonArray rows => rows.Any(row => ContainsPassage(row, quote)),
        JsonObject obj => obj.Any(p => ContainsPassage(p.Value, quote)),
        _ => false
    };

    private ApprovalAction AssessImpact(string role, JsonObject context, JsonObject vote)
    {
        CheckSubmittedVote(vote);
        if (context["approval"] is not JsonObject prior) return ApprovalAction.Fresh;
        if (!Text(vote["impact"]) || vote["quotes"] is not JsonArray quotes || quotes.Count > 2 ||
            quotes.Any(q => !Text(q) || q!.GetValue<string>().Trim().Length < 12))
            throw new JsonException("supply impact and quotes as specified, preserving all blockers");
        var passages = quotes.Strings().Select(s => s.Trim()).ToArray();
        bool changed = passages.Length == 1 && prior.O("before").Any(p =>
        {
            var parts = p.Key.Split('/');
            var rows = context.O(parts[0]).A(parts[1]);
            int i = int.Parse(parts[2]);
            return p.Key == passages[0] || (i < rows.Count && ContainsPassage(rows[i], passages[0]));
        });
        bool conflict = passages.Length == 2 &&
            !passages[0].Contains(passages[1], StringComparison.Ordinal) &&
            !passages[1].Contains(passages[0], StringComparison.Ordinal) &&
            passages.All(q => Origins.Any(o => ContainsPassage(context[o], q)) || ContainsPassage(request["docs"], q));
        var saved = new ConditionalApproval(Profile(role).DefinitionId, new(prior.S("snapshot")),
            new(prior.S("register")), new(Digest(prior["vote"])));
        try
        {
            var action = saved.Assess(Profile(role).DefinitionId, new(context.S("snapshot")),
                new(actors.Policy.DecisionPin!), Eligible(context.O("decisions")), (bool)vote["approve"]!,
                passages.Length == 0, changed, conflict);
            if (action.ToString().ToLowerInvariant() == vote.S("impact")) return action;
        }
        catch (InvalidDataException) { }
        throw new JsonException("Use retain with empty quotes only for unchanged premises. For renew or reopen copy a single changed row key from approval.before into quotes or cite two current conflicting passages. Preserve every objection.");
    }

    private static bool Eligible(JsonObject decisions) =>
        decisions.O("evidence").A("decisions").All(d => !(bool)d!["reopened"]!);

    private static void BindAssessments(JsonObject record, JsonObject observation,
        List<ReviewJob> jobs, IReadOnlyDictionary<string, JsonObject> assessments)
    {
        var chain = new JsonObject();
        foreach (var job in jobs)
        {
            var assessment = assessments[job.Role];
            var prior = job.Context["approval"] as JsonObject;
            string action = prior == null ? "fresh" : assessment.S("impact");
            var effective = action == "retain" ? prior!.O("vote") : assessment;
            record.O("votes")[job.Role] = effective.DeepClone();
            chain[job.Role] = Obj(new { action, assessment = Digest(assessment),
                context = Digest(job.Context), effective = Digest(effective) });
        }
        observation["continuity"] = chain;
    }
}
