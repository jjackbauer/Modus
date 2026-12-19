# Phase II decisions and evidence boundaries

## 01   Recover the product before asking a model to edit it

The baseline stays at `472459951363baaa003f78dfe3e1c30edeecccaa`. The branch starts at `213eadfafa47cdd82f84b100aadf63044254406a`. The initial paid execution used that checkout with the branch trigger at `1eb44f3`. No commit, patch or source from the supervised reference enters the repair workspace. The earlier repository still contains evaluator research. This is a disclosure boundary for production tools, not secrecy from people who can read the repository.

`recover.py` imports a Git bundle on main, checks the tree and removes the remote. The one TAR input has the original Git archive PAX commit ID and a pinned tree. Its import creates a new commit, so compare tree identity. Approved design votes and the contract digest are pinned independently. The host can produce a missing target exclusion and refresh the exact earlier generated view's unconditional storage label. These are factory interventions. They confound any estimate of the effect of the model alone. The old product snapshots are never edited.

## 02   Keep an independent rejection actionable

```mermaid
flowchart TD
  F["Frozen input"] --> R["Restore and verify"]
  R --> G["Governed implementation"]
  G --> T["Locked build and tests"]
  T --> J["Review and delivery QA"]
  J -->|Veto| Q["Classify evidence"]
  J -->|Approved| B["Seal source and Windows binary"]
  B --> W["Windows replay"]
  B --> L["Isolated Linux rebuild and replay"]
  W --> D["Independent decision"]
  L --> D
  D -->|Unknown or failure| Q
  Q -->|Calibrated product defect| H["Bound findings to new source"]
  H --> R
  Q -->|Oracle or factory| A["Repair evaluator or host"]
  A -->|Replay exact input| R
  D -->|Complete and clean| E["Compare release hashes and mutation witnesses"]
  E --> V["Cross-platform visual review"]
  V --> P["Reconcile execution and receipts"]
  Q --> P
```

The independent reader does not edit or approve the application. For older runs the external harness triggered separate evaluations. New repair workflows call the evaluator before the paid visual release review. CI jobs have read-only repository permissions. The external research harness stages each bounded follow-up using `feedback.py`, recomputes the decision from stored receipts, then commits a new dispatch. GitHub Actions cannot push or recurse. Stage depth is limited to one follow-up from a direct repair. A new diagnostic, explicit review and another qualified configuration are needed for a deeper chain. An evaluator failure has no implicit permission to edit a product.

The current adapter has distinct product, factory, infrastructure, oracle, environment, requirements, design, agent, resource and provider routes. Only the product route can yield a bounded instruction built from fixed vocabulary. Some classifications still require research review. A stale editor warning from a discarded candidate is labeled as regression prevention on the original baseline. Incompatible schema writes are retained even when the rest of the positive control is unusable. A failed test or a screenshot veto cannot be erased by a subsequent favorable opinion.

## 03   Treat verification as partial information

`progress.py` separates defects D, verified properties V, hypotheses H, regressions R, unknowns U and cost C. It compares only matched blocks and contract identities. A failed control removes the platform from V. A strict frontier improvement must not add defects, increase unknowns or lose any verified property. Rejected hypotheses and additional measurements have separate fields from eliminated defects. Restoration creates a fresh detached Git worktree only after checking a strictly superior revision and its exact tree. The active branch and untracked files remain intact.

The host selects advice from observed diagnostics. The UI distinguishes named tests and fixed native steps from weak signals such as generic exit codes. Three consecutive sessions with a recorded failing check and no recorded successful check now prioritize isolating the conflicting interface over another patch retry. A trace can be truncated. This is a trigger for investigation, never proof of no progress. Rollback restoration was exercised on a controlled Git fixture. Automatic live frontier rollback and calibrated remaining-budget probabilities are open.

## 04   Refuse a mismatched release

The Windows process runs as a temporary nonadministrator with its own writable profile. An ACL denies it the evaluator tree. Linux uses a separate UID, empty group set, private mount, network and IPC namespaces, a restricted filesystem, no new privileges and a fresh profile. The desktop must be shared with the input driver. Neither approach makes a hostile desktop application safe. In particular, Windows still shares an interactive desktop, the Linux display is shared with its driver and build scripts run in a disposable worker. The Linux worker can influence what it compiles. Match its hash to the release executable. An incompatible hash is a hold. The research checks are visible to repository readers. A genuinely private evaluator repository, hardened build attestation and restricted desktop broker remain outstanding.

Linux probes include partial writes with ENOSPC, vanished temporary files, rejected replacement and process death during a write and immediately before and after replacement. Injection must be observed. A live stale writer is distinct from a blocked file. The Windows interrupted case is a leftover temporary file. It does not establish crash durability. Independent mid-serialization and power-loss tests, complete Windows injection parity and synchronized race windows remain outstanding.

The stricter workflow binds the actual Linux and Windows bytes to the evidence, requires a killed mutation on the production path and checks each visual verdict separately. An unmapped mutation provides no positive evidence. The additional publication operator tests an error reported as success on a disposable source copy. Unsupported shapes can still require an equivalent mutation. Candidate-only jobs test exact TAR snapshots after a QA veto, with no route to release.

## 05   Preserve the denominators

`executions.jsonl` is an append-only canonical hash chain anchored in Git. The learning chain is independent. Git anchors are tamper-evident within a trusted history, not external signatures. Keep delivery status, independent rejection, missing verification and calibrated disagreement separate. The dashboard derives later diagnostic overlays without rewriting prior records. Failed model sessions and later attempts overlap. Queue, billed runner charges, provider invoices, external reasoning time and developer labor have different units. Unknown money stays unknown.

## 06   Revise the evaluator without relabeling history

The producer manifest, verifier revision and verifier run are independent identities. The v3 Linux worker could lose the producer pin while switching identity. The mixed receipt failed at the decision boundary. v4 forwards that pin explicitly and calibrates focus and the conflict observation. A supplemental release requires the original delivery file digest, a current proof and byte equality between independently rebuilt and evaluated executables. Later workflows require a pin in the environment and stop if it is absent.

The v5 holdout is diagnostic only. v6 adds its three Linux checks to the original 22. v7 also requires two Windows cases and an extra positive control. On TSV inputs the JSON-only checks do not apply. The matched replays are kept separate from the original production target and the follow-up retains its own v6 protocol. A rejected model judgment stays in evidence even if it contradicts another review. A conflict is an evaluator issue until a design discrepancy is demonstrated.

The holdout path stages one additional, explicitly scoped experiment beyond the ordinary repair follow-up limit. It checks the exact archived product, OS, binary, contract, initial control, run, adapter revision and receipt digest. No inference is dispatched by the evaluator. The bounded guidance concerns external record preservation and ID capacity. The suite, reference implementation and payloads remain outside the production workspace. This extra study decision is a factory-developer intervention.

## 07   Separate record preservation from record ownership

An application can retain a source record perfectly and still copy another person's note into a newly created row. The v7 check established retention. The v8 check also rejects propagation to an unrelated new ID and recognizes additional explicit refusals when there is no free identifier. An unchanged file with no visible refusal still fails. Keep historical v7 runs scored under v7.

A failed review snapshot with later worktree edits needs two separate identities. The diagnostic uses the last committed TAR, verified by PAX commit, SHA-256 and the reconstructed Git tree. The worktree patch remains archived but never enters that diagnosis. A Linux rebuild matching another ELF does not establish Windows identity. Keep both Windows digests even when every difference can be localized to timestamps and debug metadata.
