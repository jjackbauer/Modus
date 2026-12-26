# Artifact ownership and veto propagation

> Implemente a propagação de vetos para o agente responsável pelo artefato de origem nas abstrações C# da WIP Factory e valide com o Fidelis até obter aprovação dos três revisores, dentro do orçamento restante.

The factory must identify the originating artifact, route objections to its registered producer, invalidate dependent decisions, and require fresh strategic, tactical and UX reviews of the same revision. Only a unanimous independent panel can approve a design. Product acceptance remains separate. The live Fidelis validation must use the remaining authorized inference balance and the existing provider. Scripted responses are regression fixtures only.

## Activation and authority

The trusted host policy can enable `PropagateVetoes` for a new plan or a design with an empty review history. The default comparison remains unchanged. A policy that restores pinned votes cannot enable this path. The sealed runner admits a single repair dispatch through `resolve-veto`, also with an empty history. The input pins the prior inventory, architecture and design together in `sourcePin`. Previous objections may be submitted as untrusted text under `priorFindings`. By default the first group is a fresh panel. To resume an interrupted repair, the trusted sealed controller can instead provide a rejected panel with a matching snapshot digest and three validated votes. Only objections can be resumed. No old vote contributes to approval. The controller must verify the prior receipt before submitting it. In this mode owners receive all findings and the immediate upstream artifact. The new panel always sees the complete current snapshot, plus affected case IDs instead of historical prose.

The host binds producers to the existing role profiles. Reviewers report the origin of each objection and its concrete failure trace. They cannot select a profile, endpoint, file or tool.

| Origin | Responsible role | Downstream reconciliation |
|---|---|---|
| Inventory | Requirements analyst | Architecture, design |
| Architecture | Strategic architecture analyst | Design |
| Design | UI/UX designer | None |
| Frozen contract | No agent | Stop with a conflict |

The generic router accepts an ordered producer graph and versioned objections. The host batches findings by owner, applies validated row changes to a private working copy and passes updated dependencies to the next owner. Direct findings require an actual change. Descendants can report compatibility with a rationale. Each repair has an input digest, output digest and proposal. A failed owner batch leaves its proposed changes in the evidence and keeps the last published snapshot unchanged.

The decision binds the contract, inventory, architecture and design. Each panel uses separate WIP sessions for the strategic, tactical and UX review roles. A role can own an artifact and review a later snapshot in a different session. Unanimity needs supporting evidence, zero blockers and three votes over that exact snapshot. Changed inputs invalidate approval even when the design itself is unchanged. Product release and runtime tests are separate gates.

## Limits and replay

Ordinary production retains its existing 14-call and three-round ceilings. The sealed repair pilot uses up to eight rounds, 48 paid calls and 2,000 seconds per dispatch. Below 50 cents it caps at four rounds. When resuming a veto below 25 cents it applies one repair batch followed by one fresh panel. A sealed design dispatch of at most 12 cents without a resumed veto is review-only. It requests 6,144 output tokens per reviewer and retains the same unanimity, completeness and evidence checks. Incomplete panels retain returned votes for diagnosis but cannot approve. Other design reviews start at 24,576. There is no parallel six-arm multiplier. The private controller reserves one dispatch before sending the request and retains the full reservation for missing usage. Its running balance includes prior attempts.

From the checkout, run the following in a private environment. The operator provides the independently recorded execution ID, factory revision and opening balance in USD. The auditor verifies usage and ledger ordering, replays the patches and checks the context digest, output and session of every owner and reviewer. A technical hold cannot establish approval. The verifier can recover a fully decided prefix when no new proposal was generated after the last veto. Scripts must check the returned `approved` flag.

```sh
dotnet test WIP/Wip.Factory.Host.Tests -c Release --filter 'FullyQualifiedName~Web|FullyQualifiedName~Adaptive'
python3 -B -m unittest discover -s research/phase4
python3 -B research/phase4/audit_veto.py "$REQUEST" "$REPLY" "$RUN_ID" "$FACTORY_REVISION" "$OPENING_USD"
```
