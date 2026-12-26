using System.Text.Json.Nodes;
using Wip.Factory.Contracts.Identifiers;

namespace Wip.Factory.Core.Decisions;

public readonly record struct DecisionId(string Value);
public readonly record struct InvariantId(string Value);
public readonly record struct CaseId(string Value);
public enum InvariantKind { RowEquals, RowText, Unique, SameRow, PinnedSection }

public sealed record DecisionInvariant(InvariantId Id, WorkItemId Origin, string Field,
    InvariantKind Kind, IReadOnlyList<string> Arguments);
public sealed record ArchitecturalDecision(DecisionId Id, int Revision, string Choice, string Rationale,
    IReadOnlyList<CaseId> Cases, IReadOnlyList<DecisionId> DependsOn, IReadOnlyList<DecisionInvariant> Invariants);
public sealed record InvariantEvidence(InvariantId Id, WorkItemId Origin, AgentDefinitionId Owner,
    string SectionDigest, bool Passed, string Reason);
public sealed record DecisionEvidence(DecisionId Id, int Revision, IReadOnlyList<InvariantEvidence> Checks,
    IReadOnlyList<DecisionId> InvalidatedBy)
{
    public bool Reopened => InvalidatedBy.Count != 0 || Checks.Any(c => !c.Passed);
}

/// <summary>Registered by the controller, in prerequisite order. The reviewer cannot edit the predicates.</summary>
public sealed class DecisionRegister
{
    private readonly ArchitecturalDecision[] decisions;
    private readonly Dictionary<WorkItemId, AgentDefinitionId> owners;

    public DecisionRegister(IEnumerable<ArchitecturalDecision> entries,
        IReadOnlyDictionary<WorkItemId, AgentDefinitionId> producers, IReadOnlySet<CaseId> cases)
    {
        owners = new(producers);
        decisions = entries.Select(d => d with
        {
            Cases = d.Cases.ToArray(), DependsOn = d.DependsOn.ToArray(),
            Invariants = d.Invariants.Select(c => c with { Arguments = c.Arguments.ToArray() }).ToArray()
        }).ToArray();
        if (decisions.Length == 0) throw new InvalidDataException("empty decision register");
        var known = new HashSet<DecisionId>();
        var checks = new HashSet<InvariantId>();
        foreach (var d in decisions)
        {
            if (string.IsNullOrWhiteSpace(d.Id.Value) || d.Revision < 1 || string.IsNullOrWhiteSpace(d.Choice) ||
                string.IsNullOrWhiteSpace(d.Rationale) || d.Cases.Count == 0 || d.Cases.Any(c => !cases.Contains(c)) ||
                d.Cases.Distinct().Count() != d.Cases.Count || d.DependsOn.Distinct().Count() != d.DependsOn.Count ||
                !d.DependsOn.All(known.Contains) || !known.Add(d.Id) || d.Invariants.Count == 0)
                throw new InvalidDataException("invalid decision or dependency order");
            foreach (var c in d.Invariants)
            {
                var args = c.Arguments;
                bool valid = c.Kind switch
                {
                    InvariantKind.RowEquals => args.Count == 4,
                    InvariantKind.RowText => args.Count == 5 && !args[3].Contains(args[4], StringComparison.Ordinal),
                    InvariantKind.Unique => args.Count == 1,
                    InvariantKind.SameRow => args.Count >= 2 && args.Distinct().Count() == args.Count,
                    InvariantKind.PinnedSection => args.Count == 1 && args[0] is { Length: 64 } &&
                        args[0].All(char.IsAsciiHexDigitLower),
                    _ => false
                };
                if (!valid || args.Any(string.IsNullOrWhiteSpace) || string.IsNullOrWhiteSpace(c.Id.Value) ||
                    !checks.Add(c.Id) || string.IsNullOrWhiteSpace(c.Field) ||
                    !owners.TryGetValue(c.Origin, out var owner) || string.IsNullOrWhiteSpace(owner.Value))
                    throw new InvalidDataException("invalid or unowned invariant");
            }
        }
    }

    public IReadOnlyList<DecisionEvidence> Evaluate(JsonObject source, Func<JsonNode?, string> digest)
    {
        var reopened = new HashSet<DecisionId>();
        var result = new List<DecisionEvidence>();
        foreach (var d in decisions)
        {
            var checks = d.Invariants.Select(c =>
            {
                var rows = (source[c.Origin.Value] as JsonObject)?[c.Field] as JsonArray;
                string hash = digest(rows);
                string reason = rows is not { Count: > 0 } ? "missing-section" : Check(c, rows, hash);
                return new InvariantEvidence(c.Id, c.Origin, owners[c.Origin], hash, reason == "verified", reason);
            }).ToArray();
            var item = new DecisionEvidence(d.Id, d.Revision, checks, d.DependsOn.Where(reopened.Contains).ToArray());
            if (item.Reopened) reopened.Add(d.Id);
            result.Add(item);
        }
        return result;
    }

    private static string? Text(JsonNode? n) =>
        n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Check(DecisionInvariant c, JsonArray rows, string hash)
    {
        var args = c.Arguments;
        switch (c.Kind)
        {
            case InvariantKind.RowText:
            case InvariantKind.RowEquals:
                var matches = rows.OfType<JsonObject>().Where(r => Text(r[args[0]]) == args[1]).Take(2).ToArray();
                if (matches.Length != 1) return matches.Length == 0 ? "missing-row" : "ambiguous-row";
                string? value = Text(matches[0][args[2]]);
                if (c.Kind == InvariantKind.RowEquals) return value == args[3] ? "verified" : "different-value";
                if (value == null || !value.Contains(args[3], StringComparison.Ordinal)) return "missing-clause";
                return value.Contains(args[4], StringComparison.Ordinal) ? "conflicting-clause" : "verified";
            case InvariantKind.Unique:
                var seen = new HashSet<string>();
                foreach (var row in rows)
                    if (row is not JsonObject obj || Text(obj[args[0]]) is not { } key ||
                        string.IsNullOrWhiteSpace(key) || !seen.Add(key)) return "missing-or-duplicate-key";
                return "verified";
            case InvariantKind.SameRow:
                return rows.Any(r => Text(r) is { } s && args.All(a => s.Contains(a, StringComparison.Ordinal)))
                    ? "verified" : "missing-cooccurrence";
            case InvariantKind.PinnedSection:
                return hash == args[0] ? "verified" : "section-changed";
            default: throw new InvalidDataException("unknown invariant");
        }
    }
}

/// <summary>Compare with the best verified set. Churn and recovery to a previous best do not count.</summary>
public sealed class DecisionProgress
{
    private readonly HashSet<string> sessions = new(StringComparer.Ordinal);
    private HashSet<InvariantId>? best;
    public int Stagnant { get; private set; }
    public bool Stopped => Stagnant >= 2;

    public bool Observe(string session, IReadOnlyList<DecisionEvidence> evidence)
    {
        if (Stopped || evidence.Count == 0 || string.IsNullOrWhiteSpace(session) || !sessions.Add(session))
            throw new InvalidDataException("invalid, duplicate or stopped session");
        var verified = evidence.SelectMany(d => d.Checks).Where(c => c.Passed).Select(c => c.Id).ToHashSet();
        bool advanced = best != null && verified.IsProperSupersetOf(best);
        if (best == null || advanced)
        {
            best = verified;
            Stagnant = 0;
        }
        else Stagnant++;
        return advanced;
    }
}
