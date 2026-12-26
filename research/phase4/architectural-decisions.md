# Architectural decision register

> Implemente o registro estruturado de decisões arquiteturais com invariantes verificáveis e critérios de reabertura nas abstrações C# da WIP Factory. siga enquanto você conseguir apurar na avanço, só pare se houver duas sessões sem progresso

Mechanisms: structured versioned C# decisions, executable invariants over source artifacts, explicit reopening triggers, owner-directed repair, evidence per snapshot, two consecutive sessions without measurable progress.

## Panel convergence

> Implemente a nova métrica de convergência em C#, separando invariantes de progresso, e continue as execuções reais do Fidelis até a aprovação dos três revisores ou duas sessões consecutivas sem progresso, dentro do orçamento restante.

Mechanisms include a hard invariant gate, comparison of simultaneous votes and open objections, auditable panel evidence, and a stopping rule after two completed revisions without improvement.

## Individual reviewer convergence

> só continue até alguém convergir, então dê mais chances para quem não convergir também.

The sealed controller can opt into individual reviewer streaks with individualConvergence set to true. Each reviewer needs two consecutive favorable ballots over distinct eligible snapshots. An ineligible revision or dissent breaks the streak. A resumed verified rejection can provide the first observation. Only simultaneous fresh unanimous approval can pass the design.

Before the first streak, two unproductive rounds alone cannot terminate this mode. The first streak for each reviewer starts a fresh window of at least two additional complete rounds for the other reviewers. An improvement against the best panel also resets the window. Repeating the same streak cannot extend it indefinitely. Stop on unanimity, two consecutive rounds without progress after that milestone, or the existing hard limits. Continue interrupted windows from their verified panel history. No approval carries forward.

In individual mode a new claim of irreconcilable contract clauses must carry two distinct verbatim excerpts from the frozen inputs in the clauses array. This is a provenance check. It cannot establish a semantic contradiction. Conflicting generated specifications remain correctable by their producers. A proposal that loses an already verified invariant is returned to its owner for correction before a new panel is opened.

The sealed client can compress the read-only convergence prefix separately using XZ. The authenticated worker accepts one complete stream, checks its expansion limit of 32,000,000 bytes and restores it before the existing input digest and panel replay checks. The wire limit and ordinary request limit remain unchanged.

## Controller boundary

The register is an additional artifact. Existing architecture prose remains readable. For web-produce, set PropagateVetoes and DecisionPin on AdaptivePolicy, then include decisionRegister in every request that creates or consumes this plan. DecisionPin is the SHA-256 of the canonical register computed by FactoryEnvelope.Digest. For web-compare, only the sealed resolve-veto job derives that pin from the input already covered by WIP_TRIAL_INPUT_SHA256. Keep the original policy or sealed input outside model control. A hash alone cannot authenticate a rewritten history.

The controller authors and versions each choice. Order prerequisites first, assign globally distinct invariant IDs, and use case IDs from the frozen work list. A change of choice or predicate requires a new revision, a newly authorized pin and fresh review. This is an operator convention for numbering revisions. The host enforces a positive revision and the exact pin. It does not maintain a global revision counter.

```json
{
  "version": 1,
  "contract": "<frozen input digest>",
  "decisions": [
    {
      "id": "home",
      "revision": 1,
      "choice": "Keep home reachable at the root path",
      "rationale": "Previously saved links must remain valid",
      "cases": ["C"],
      "dependsOn": [],
      "invariants": [
        {"id":"home-route","origin":"design","field":"screens","kind":"RowEquals","args":["id","home","route","/"]}
      ]
    }
  ]
}
```

## Reopening criteria

A failed check reopens its decision and transitively invalidates its dependents. A missing or empty section always fails. Each observation records the section digest, outcome, cause, producer identity and invalidated prerequisites. Matching is ordinal and case sensitive.

| Kind | Arguments | Reopen when |
| --- | --- | --- |
| RowEquals | key, ID, property, expected string | Zero or multiple matches, or a different value |
| Unique | key | Missing, blank or repeated string key |
| RowText | key, ID, property, required literal, forbidden literal | Ambiguous or missing row, absent clause or conflicting clause |
| SameRow | two or more distinct literals | No individual string row contains them all |
| PinnedSection | canonical SHA-256 of the array | Any section change, including order |

Use literal checks as documentation checks only. They cannot establish semantic agreement or execution behavior. A reviewer can still veto a contradiction that the predicates miss. Passing checks make a decision eligible for review. The host never supplies a favorable vote.

The factory resolves the owner from the artifact graph. Only direct violations become deterministic findings. The normal repair router also reconciles downstream artifacts. A new snapshot requires all three reviewers again. Approval binds the complete observation history and final votes. Consumption checks the current pin, source snapshot, evidence and votes. Prior receipts remain auditable with audit_veto.py. An unregistered legacy run uses the existing path.

## Offline inspection

Run `dotnet run --project WIP/Wip.Factory.Host -c Release -- factory decision-replay < batch.json` with .NET 10. Input has contract, register, pin, work (the frozen work array), and sessions. Each session supplies a distinct session ID in the session property, source with inventory, architecture and design, and snapshot computed over the three fields plus contract. Use the canonical digest described above. Supply the history in order when continuing an offline campaign. The command reads no credentials, calls no models, and always reports approved=false. The caller must verify archive provenance separately.

With version 2, every complete panel gets a score after its votes are validated. The initial panel or a sealed prior rejection establishes the reference. A new revision must satisfy every invariant, retain at least as many simultaneous approvals and have at most as many distinct objections as the best panel. At least one of those two counts must strictly improve. A tie, a tradeoff, a regression or a return to the old best consumes one step. An improvement resets the counter. Two consecutive misses stop the dispatch. All roles must affirm the current revision and every invariant must pass. Incomplete panels, technical errors and retries cannot consume a step. Existing budget, cycle, contract and dispatch guards still apply.

Objections are distinct by reviewer, artifact of origin and whitespace-normalized issue. The receipt also compares the last two panels and records disappeared, added and reappearing objections and lost approvals. A rewording can look like one disappearance and one addition. These are observations about text, not proof of semantic resolution. Exchanging one objection for another does not improve the count. By default every revision requires three entirely new votes.

To replay the panel metric, include the three original votes in the votes property of every session. Supply the same register throughout and distinct snapshot IDs. The verifier reconstructs the historical session from its snapshot and requires all three votes. The old replay format without votes retains its separate invariant coverage statistic for historical comparisons. Live registered panels never use that statistic. The detached auditor checks both receipt versions.

For a sealed continuation after an interruption, the controller may supply convergencePrefix with the complete previous rejected session sources, snapshots and votes, plus prefixPin over that array. Verify provenance using the original ledgers before sealing the request. The host recomputes eligibility and the streak from those panels, refuses terminal or repeated snapshots, and never gives the previous ballots to the new reviewers. When resuming a rejectedPanel for repair, omit that panel from the prefix because round zero scores it once. An unresolved conflict of the frozen inputs still blocks the current dispatch.

## Conditional approval

Set `conditionalApprovals` to true on a sealed registered `resolve-veto` comparison with an independently verified `rejectedPanel`. Set `approvalPin` to the canonical digest of an object with three properties. Use the complete rejected panel for `panel`, the decision register digest for `register`, and the original planning run ID for `run`. The controller must verify the source run and ledger before sealing. The digest binds the input and cannot authenticate the original run by itself. Leave `individualConvergence` off to stop after two consecutive misses against the best panel.

When both revisions are eligible, a previously approving reviewer sees their own effective vote, the complete current snapshot and the previous values of all changed rows. All roles still make a real assessment each round. A missing or malformed assessment cannot pass. The reviewer judges whether the change matters to their reasoning. The host verifies the cited text and the consistency of the decision.

| Action | Current assessment | Effective ballot |
| --- | --- | --- |
| fresh | No eligible prior approval | Current full review |
| retain | Approve with previous premises intact and empty quotes | Exact previous affirmative ballot |
| renew | Approve after reassessing an affected premise | New affirmative ballot |
| reopen | Veto with a counterexample and an owned finding | New negative ballot |

Renewal and reopening require the exact key of a changed row, a verbatim passage from a changed current row or two distinct passages from current material describing a conflict. The host cannot establish semantic contradiction from literal matches alone. A prior veto always receives a full review. Any loss of invariant eligibility prevents retention. A new register requires new review evidence.

After an interrupted panel, the controller can send its audited ordered producer receipts in `pendingRepairs` with their digest as `pendingPin`. The host replays those edits against the last complete rejection, checks owners and before/after digests, and collects a completely new panel on the recovered version. Partial votes never enter the score.

Each review stores raw model outputs in `assessments` and effective ballots in `votes`. The decision history binds both digests, role, action and contextual input. Replay the raw ledger and the seed with `audit_veto.py` to verify continuity. Use the effective ballots with `decision-replay` to independently verify scores and stopping. Design approval is separate from product qualification.

## Verification

Run the Web and Adaptive host tests with WIP_EXPERIMENT_EXPORT set to a temporary directory, then run `python3 -B -m unittest discover -s research/phase4` in the same environment. The detached auditor recomputes the decisions from source, compares model contexts to their receipts, checks routing and replays scoped edits. Public fixtures use scripted HTTP responses.
