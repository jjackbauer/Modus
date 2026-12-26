using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Core.Fanout;

namespace Wip.Factory.Core.Decisions;

public readonly record struct PanelFindingId(string Value);
public sealed record PanelVote(AgentDefinitionId Reviewer, bool Approved, IReadOnlyList<PanelFindingId> Findings);
public sealed record PanelScore(int Approvals, int Open);
public sealed record PanelTransition(PanelScore Current, PanelScore Best, bool Eligible, bool Advanced,
    int Stagnant, int Removed, int Added, int Reappeared, int LostApprovals, bool Unanimous)
{
    public bool AwaitingFirstStreak { get; init; }
    public bool Stopped => !Unanimous && !AwaitingFirstStreak && Stagnant >= 2;
}

/// <summary>Only a complete panel over a new revision consumes a step. The invariant gate never adds points.</summary>
public sealed class PanelConvergence
{
    private readonly HashSet<AgentDefinitionId> reviewers;
    private readonly HashSet<ArtifactIdVersion> revisions = [];
    private readonly HashSet<PanelFindingId> encountered = [];
    private HashSet<PanelFindingId>? previous;
    private HashSet<AgentDefinitionId> approvals = [];
    private PanelScore? best;
    private readonly HashSet<AgentDefinitionId> reached = [];
    private HashSet<AgentDefinitionId> consecutive = [];
    private bool previousEligible;
    public bool Individual { get; }
    public bool Consecutive(AgentDefinitionId reviewer) => consecutive.Contains(reviewer);
    public bool Reached(AgentDefinitionId reviewer) => reached.Contains(reviewer);
    public int Stagnant { get; private set; }
    public bool Stopped { get; private set; }
    public bool Unanimous { get; private set; }

    public PanelConvergence(IReadOnlyCollection<AgentDefinitionId> panel, bool individual = false)
    {
        Individual = individual;
        reviewers = panel.ToHashSet();
        if (panel.Count == 0 || reviewers.Count != panel.Count || panel.Any(r => string.IsNullOrWhiteSpace(r.Value)))
            throw new InvalidDataException("invalid review panel");
    }

    public PanelTransition Observe(ArtifactIdVersion snapshot, IReadOnlyList<PanelVote> votes, bool eligible)
    {
        if (Stopped || Unanimous || string.IsNullOrWhiteSpace(snapshot.Value) ||
            votes.Count != reviewers.Count || !reviewers.SetEquals(votes.Select(v => v.Reviewer)) ||
            votes.Any(v => v.Approved != (v.Findings.Count == 0) ||
                v.Findings.Any(f => string.IsNullOrWhiteSpace(f.Value))) || !revisions.Add(snapshot))
            throw new InvalidDataException("incomplete, duplicate or terminal review");

        var open = votes.SelectMany(v => v.Findings).ToHashSet();
        var yes = votes.Where(v => v.Approved).Select(v => v.Reviewer).ToHashSet();
        var score = new PanelScore(yes.Count, open.Count);
        int removed = previous?.Except(open).Count() ?? 0;
        var added = previous == null ? new HashSet<PanelFindingId>() : open.Except(previous).ToHashSet();
        int returned = added.Count(encountered.Contains);
        int lost = approvals.Except(yes).Count();
        bool advanced = eligible && best != null && score.Approvals >= best.Approvals &&
            score.Open <= best.Open && score != best;
        Unanimous = eligible && yes.Count == reviewers.Count;
        if (best == null || advanced || Unanimous)
        {
            best = score;
            Stagnant = 0;
        }
        else Stagnant++;
        if (Individual)
        {
            consecutive = eligible && previousEligible ? approvals.Intersect(yes).ToHashSet() : [];
            if (consecutive.Any(r => !reached.Contains(r))) Stagnant = 0;
            reached.UnionWith(consecutive);
            previousEligible = eligible;
        }
        bool awaiting = Individual && reached.Count == 0 && !Unanimous;
        Stopped = !awaiting && Stagnant >= 2;
        encountered.UnionWith(open);
        previous = open;
        approvals = yes;
        return new(score, best, eligible, advanced, Stagnant, removed, added.Count, returned, lost, Unanimous)
        {
            AwaitingFirstStreak = awaiting
        };
    }
}
