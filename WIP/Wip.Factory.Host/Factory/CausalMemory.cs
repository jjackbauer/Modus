using System.Text.Json.Nodes;
using static Wip.Factory.Host.Factory.FactoryEnvelope;

namespace Wip.Factory.Host.Factory;

/// <summary>Only a host-pinned evaluation can activate guidance. Never import arbitrary model prose.</summary>
internal sealed class CausalMemory(AdaptivePolicy policy, string product)
{
    private static readonly Dictionary<string, string> Rules = new()
    {
        ["format"] = "Check JSON field types and escape every literal newline in strings.",
        ["edit"] = "Verify that each search fragment occurs exactly once in the original source.",
        ["coverage"] = "Trace each changed path to a concrete behavior and a negative example.",
        ["replay"] = "Check retries and lost acknowledgements against the same persistent state."
    };

    internal void Record(string role, string work, string result, string evidence, IEnumerable<string> lessons)
    {
        if (policy.Store == null) return;
        var data = Obj(new { product, domain = SupportedAppClass.RustWebLocal, role, work = Hash(work),
            observation = result, evidence, interventions = lessons.Order().ToArray() });
        Store("observations", data);
    }

    internal void Store(string folder, JsonObject record)
    {
        var dir = Directory.CreateDirectory(Path.Combine(policy.Store!, folder));
        var target = Path.Combine(dir.FullName, Digest(record) + ".json");
        if (File.Exists(target)) return;
        var temp = target + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, Encode(record));
            try { File.Move(temp, target); }
            catch (IOException) when (File.Exists(target)) { }
        }
        finally { File.Delete(temp); }
    }

    internal Dictionary<string, string> Resolve(string role)
    {
        var selected = new Dictionary<string, string>();
        // Experimental intervention for a previously observed designer serialization failure.
        // This never promotes a rule into the persistent, evidence-backed set.
        if (policy.TrialFormatLesson && role == "designer") selected["format"] = Rules["format"];
        if (policy.Memory == MemoryScope.Off || policy.EvidencePin == null) return selected;
        var data = Read(File.ReadAllText(Path.Combine(policy.Store!, "pairs.json")));
        Require(Digest(data) == policy.EvidencePin && (int)data["version"]! == 1, "memory pin mismatch");
        var seen = new HashSet<string>();
        var pairs = data.A("pairs");
        foreach (var pair in pairs)
        {
            var a = pair.O("control");
            var b = pair.O("candidate");
            Require(a.S("case") == b.S("case") && a.S("revision") == b.S("revision") &&
                a.S("conditions") == b.S("conditions") && a.S("conditions").Length > 0 &&
                a.S("case").Length > 0 && a.S("revision").Length > 0 &&
                a.S("intervention") == "none" && b.S("intervention") == pair.S("rule") &&
                Rules.ContainsKey(pair.S("rule")) && (bool)pair!["holdout"]! == false);
            foreach (var arm in new[] { a, b })
                Require(arm.S("evidence").Length == 64 && arm.S("evidence").All(char.IsAsciiHexDigit)
                    && seen.Add(arm.S("evidence").ToLowerInvariant()) && (int)arm["rework"]! >= 0);
        }
        var applicable = pairs.Where(p => p.S("role") == role && (policy.Memory switch
        {
            MemoryScope.Agent => p.S("product") == product && p.S("domain") == SupportedAppClass.RustWebLocal
                && p.S("agent") == WebProduction.Profile(role).DefinitionId.Value,
            MemoryScope.Product => p.S("product") == product && p.S("domain") == SupportedAppClass.RustWebLocal,
            MemoryScope.Domain => p.S("domain") == SupportedAppClass.RustWebLocal,
            MemoryScope.Factory => true,
            _ => false
        }));
        foreach (var group in applicable.GroupBy(p => p.S("rule")))
        {
            int wins = 0, losses = 0;
            var cases = new HashSet<(string, string)>();
            foreach (var pair in group)
            {
                Require(cases.Add((pair.S("product"), pair!["control"].S("case"))), "duplicate comparison");
                var a = pair.O("control");
                var b = pair.O("candidate");
                if (!(bool)b["accepted"]! || !(bool)b["gates"]! || (int)b["rework"]! > (int)a["rework"]!) losses++;
                else if (!(bool)a["accepted"]! || !(bool)a["gates"]! || (int)b["rework"]! < (int)a["rework"]!) wins++;
            }
            // A conservative promotion rule, not a statistical significance claim.
            var status = losses > 0 ? "rejected" : wins >= 3 ? "supported" : "inconclusive";
            Store("decisions", Obj(new { product, role, policy.EvidencePin, scope = policy.Memory.ToString(),
                rule = group.Key, wins, losses, samples = cases.Count, status }));
            if (status == "supported") selected[group.Key] = Rules[group.Key];
        }
        return selected;
    }
}
