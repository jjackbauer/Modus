# Architectural decision register

> Implemente o registro estruturado de decisões arquiteturais com invariantes verificáveis e critérios de reabertura nas abstrações C# da WIP Factory. siga enquanto você conseguir apurar na avanço, só pare se houver duas sessões sem progresso

Mechanisms: structured versioned C# decisions, executable invariants over source artifacts, explicit reopening triggers, owner-directed repair, evidence per snapshot, two consecutive sessions without measurable progress.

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

The first observation establishes a baseline. Only a strict superset of the best verified invariant IDs advances it. Replacing a passing check with a different one, regressing, or recovering to the previous best counts as stagnation. The second consecutive such observation stops that series. The host uses one snapshot per review round inside a dispatch. Duplicate snapshots in the live loop remain a cycle error. Existing safety, budget, contract and dispatch limits still apply. This metric measures predicate coverage only. It cannot establish fewer human objections, cheaper inference or better runtime behavior.

## Verification

Run the Web and Adaptive host tests with WIP_EXPERIMENT_EXPORT set to a temporary directory, then run `python3 -B -m unittest discover -s research/phase4` in the same environment. The detached auditor recomputes the decisions from source, compares model contexts to their receipts, checks routing and replays scoped edits. Public fixtures use scripted HTTP responses.
