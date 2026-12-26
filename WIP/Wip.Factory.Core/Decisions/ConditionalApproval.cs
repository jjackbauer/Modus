using Wip.Factory.Contracts.Identifiers;
using Wip.Factory.Core.Fanout;

namespace Wip.Factory.Core.Decisions;

public enum ApprovalAction { Fresh, Retain, Renew, Reopen }

/// <summary>A prior vote has no authority without a current impact assessment from its reviewer.</summary>
public sealed record ConditionalApproval(AgentDefinitionId Reviewer, ArtifactIdVersion Snapshot,
    ArtifactIdVersion Register, ArtifactIdVersion Ballot)
{
    public ApprovalAction Assess(AgentDefinitionId reviewer, ArtifactIdVersion next, ArtifactIdVersion register,
        bool eligible, bool approves, bool premisesIntact, bool changedPremise, bool contradiction)
    {
        if (reviewer != Reviewer || next == Snapshot || Register != register || !eligible ||
            string.IsNullOrWhiteSpace(next.Value) || string.IsNullOrWhiteSpace(Reviewer.Value) ||
            string.IsNullOrWhiteSpace(Ballot.Value) || string.IsNullOrWhiteSpace(Snapshot.Value) ||
            string.IsNullOrWhiteSpace(Register.Value))
            throw new InvalidDataException("stale or ineligible approval");
        if (premisesIntact && approves && !changedPremise && !contradiction) return ApprovalAction.Retain;
        if (!premisesIntact && (changedPremise || contradiction))
            return approves ? ApprovalAction.Renew : ApprovalAction.Reopen;
        throw new InvalidDataException("unsupported impact assessment");
    }
}
