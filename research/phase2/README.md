# Can Modus repair what it rejects?

Phase II qualification, 19 December 2026. The production denominator is ten model-driven runs, including one clean pilot and nine repairs. Four additional imports stopped before any inference. There was one green production workflow and zero independently accepted deliveries during those runs. No original Phase I benchmark has an accepted repair. A subsequent evaluation of an unchanged product is accounted for separately below.

**The strongest result is the change in behavior along a single lineage.** A clean production pilot on the combined Phase I checkout failed six native checks. The first repair eliminated five on the common scope, including denied writes on both systems. It cleared the earlier workflow and still lost another instance's committed data. That finding triggered a focused second repair. The product agent added snapshot validation under a file lock. The distinguishing question is whether the old binary still loses data where the new one refuses the stale save.

### The same 27 observations on each version

[Run 50464655817](https://github.com/jjackbauer/Modus/actions/runs/50464655817) replayed the original Windows executables and the stored Linux builds. All six platform controls worked, including the supplementary Windows controls. The source, contract, parent, binary and evaluator identities are checked by lineage.py. This was a retrospective comparison, selected after discovering two extra failure modes.

| Version | Verified / 27 | Checks newly passing | Outstanding problems | Cumulative production USD in this lineage |
|---|---:|---|---|---:|
| 0ce659d | 16 | Baseline | Refused saves, three Linux injection cases, lost updates, field loss and ID collisions | 0.08337 |
| 71a4ba2 | 21 | Five save and recovery cases | Lost updates, field loss and ID collisions | 0.09586 |
| 6727e8a | 23 | Concurrent writers on both systems | Field loss and ID collisions | 0.21771 |

No binary pass turned into a failure. **A failure still became more damaging.** The first product wrote duplicate IDs and reopened the invalid store. Both later products wrote duplicate IDs and refused to load those records on restart. Recording only the check result hides that change. Replaying identical inputs also shows that the final two defects predated the lock. A later evaluation can expose previously unknown defects even as the known failure count decreases.

[Supplemental run 50463774404](https://github.com/jjackbauer/Modus/actions/runs/50463774404) passed the previous 22 native checks, the two binary hash comparisons and 14 Rust executable tests. A mutation on the actual publication call caused five previously passing tests to fail. [Negative control 50463907293](https://github.com/jjackbauer/Modus/actions/runs/50463907293) still lost both concurrent edits on 71a4ba2. Linux passed visual review. Windows received a veto for an active caret on an image identical to the one approved at delivery. The design explicitly preserves focus in this state. I classify this as an unsupported veto and retain it in the record. A future reviewer must cite a conflicting design rule. The two reviews added $0.001930836 in inference.

[Linux 50464280871](https://github.com/jjackbauer/Modus/actions/runs/50464280871) and [Windows 50464532388](https://github.com/jjackbauer/Modus/actions/runs/50464532388) independently rejected the same 6727e8a binaries. Appending a task removed the existing record's notes and version metadata. With the largest unsigned 64-bit identifier already present, the new row reused its ID. Both operating systems produced identical hashes in both cases. The Linux read-only startup experiment observed a permission error, preservation of the store and recovery after write access was restored and the app restarted. The product remains unsafe for real user data regardless of visual adjudication.

### Follow-up under the expanded gate

[Run 50464466525](https://github.com/jjackbauer/Modus/actions/runs/50464466525) attempted both repairs on the preserved source. Nine implementation sessions included six failures. The run lasted 981 seconds and cost $0.15935586. It stopped in implementation after three failed desktop reviews, a switch to a rendering audit and a terminal tool-failure limit. No merged artifact exists. The committed candidate ab5b410 and an unfinished 8,444-byte patch are separate evidence objects. Only the committed snapshot was rebuilt for diagnosis.

The first review rejected AC-2 step 12. Two later binary hashes produced identical AC-5 step 2 screenshots and OCR. The empty editor had neither the Required badge nor the corrective message. The reducer recorded the rejection, then the view received a blank render before the message. The adapter consumes validation on its first render after Save. Later calls suppress the error. The versioned Daymark adapter now explicitly requires one render per action. This change has regression coverage for evidence and asset identity. Its effect on the model is unmeasured.

[Rebuild and replay under v7](https://github.com/jjackbauer/Modus/actions/runs/50465994998) passed 25 of 27 checks. The two ID-limit cases preserved bytes, avoided duplicates and reopened the data, but a visible failure indication was missing. Keeping the original metadata made the preservation tests pass. The generated code also copied extra fields from other records into new rows. [The v8 ownership check](https://github.com/jjackbauer/Modus/actions/runs/50466134332) rejected this on both systems. It passed 23 of 27 in total. The hashes of all four observed stores match a reconstructed file containing the private note on both rows. This is a new defect hidden by the earlier pass criterion. Refusing to commit a duplicate ID is genuine partial progress. Silent refusal still violates the feedback requirement.

The Linux binary matched across the two rebuilds. The two Windows images differed at 20 bytes in the PE timestamp, three debug directory timestamps and the CodeView GUID. These builds share a verified source tree. The evidence keeps distinct Windows identities. Neither rebuild is an approved release. See [comparison](last-candidate.json) and [review evidence](evidence/50464466525-rejection.json). The last repair exhausted its configured retries. No additional automatic production run is queued.

The outstanding control problem is preserving the strongest candidate without selecting on a weak oracle. Record ownership, the visibility of save failures and the full event-to-screen path must remain independently verified. Restore the last committed candidate in an isolated worktree, leave unfinished edits out, challenge it with distinct metadata on multiple existing records and rerun the earlier desktop scenarios before considering a new merge.

## Production evidence

Each number in the second column is a GitHub Actions run ID under [jjackbauer/Modus](https://github.com/jjackbauer/Modus/actions). Counts give implementation sessions and failed sessions. The USD estimates include all measured roles in each run. These are related trials selected for diagnosis. Repeated attempts on the same lineage are dependent.

| Input | Run | Output | Attempts / failed | USD | Outcome at qualification |
|---|---|---|---:|---:|---|
| Combined clean pilot | 50458402377 | 0ce659d | 3 / 2 | 0.08337 | Windows denied save failed. Separate run 50460010035 reproduced that failure on both systems and four further Linux failures. |
| 0ce659d | 50459891960 | 71a4ba2 | 1 / 0 | 0.01249 | Workflow approved. Run 50461555974 passed 20 of 22 and lost updates on both systems. |
| 71a4ba2 | 50461939301 | 6727e8a | 5 / 3 | 0.12185 | Windows passed. Ordinary Linux denied-write check failed. The joint reader refused a mismatched Linux identity. |
| 6727e8a | 50464466525 | ab5b410 | 9 / 6 | 0.15936 | Repeated UI failures and a final tool limit. Diagnostic candidate only. |
| f3b9546 | 50459888986 | 146a1d5 | 17 / 15 | 0.34514 | Parallel Cargo library and incompatible object write on both platforms. Both controls invalidated the remaining 22 observations. |
| e8f432b | 50459884022 | 5f51368 | 13 / 12 | 0.29236 | QA veto. Unreleased diagnostic 50462786771 failed both denied-save cases even though the prior bytes survived. |
| ac3da4f | 50459874109 | 498033e | 2 / 1 | 0.03355 | QA found an obsolete warning after correction. No release. |
| ac3da4f reset | 50461225182 | 69b2af6 | 4 / 3 | 0.08669 | Cleared delivery QA. Only 7 of 22 independent checks passed. Stale writes lost data. Eight failed read cases preserved bytes, so their visual failures cannot establish overwrite. |
| 1785762 | 50459877947 | 6592f2a | 2 / 1 | 0.04060 | Linux test reached the wrong fault phase. Independent replay 50460987074 found stale-writer loss. |
| 6592f2a | 50461436440 | 9c3b077 | 4 / 3 | 0.06851 | QA veto and one failing Linux test out of 13. Diagnostic Windows passed 8/8. After conflict calibration, Linux passed 14/14 on the same ELF. It remains unreleased. |

The four original Phase I inputs cost approximately $0.86685 over six paid attempts including follow-ups. They used 42 implementation sessions. No manual edit was applied to a benchmark product. The factory did refresh an exact generated status label and a missing build exclusion. Researcher interventions include implementing the adapters and gates, adjudicating ambiguous evidence, choosing the follow-ups and committing dispatches. The process is supervised at the experiment boundary. The reference implementation was withheld from product agents. The single-implementer Phase I pilot cost approximately $0.08843 with no independent acceptance. It lacked equivalent starting assets and scope for the repair comparison.

## What the controls changed

- The first four imports failed on the same JavaScript assertion scope before model dispatch. Fixing the helper and retrying all four recovered the intended experiment. These are factory failures. Charging their elapsed time while assigning zero inference preserves both denominators.
- The cleaner UI hypothesis alone failed. Replaying nine fixed screenshots in ABBA order yielded opposite decisions with the old wording and two approvals with clarified wording. Four calls cost $0.002417736. This exposes judgment instability. The trial cannot estimate error rates or overturn a veto. The separate native findings on 5f51368 remain.
- An earlier stale-writer observation preserved bytes but missed the explicit conflict message. The revised predicate recognizes conflict language and additionally requires identical first-writer bytes on refusal or a confirmed merged record after restart. On 9c3b077 the first revised attempt lacked focus. Run 50463357154 passed with explicit PID-based activation. The two interventions confound attribution to OCR alone.
- An object write initially crashed the reader. Run 50462945763 classified the writes on both platforms while leaving all dependent checks unknown. A new host guard rejects parallel library targets in this profile. Its effect on repair success still needs a matched production retry.
- The ordinary Linux save-denial adapter made the directory read-only before opening the product. The second repair creates a lock on load. This can block startup and invalidate the intended save experiment. The revised probe verifies that the seeded task is visible, then denies the save. Read-only startup remains a separate unresolved compatibility question.
- The elevated Linux worker lost its current pin and inherited a stale file identity. The decision gate caught the mismatch in 50461939301. The original receipt remains quarantined. Explicit pin transfer and a regression against the mixed reports prevent that fallback. The standalone mutation job 50463433374 lacked the isolated Python parser dependency. The requalification uses a managed Python install and a fresh disposable clone.

## Economics and organizational necessity

Production estimates sum to **$1.24391115** across 86 sessions, 60 implementations and 46 failures. The cost per accepted production delivery is **undefined**. The recorded jobs consumed 201.47 summed runner minutes. Adding elapsed times across workflows gives 196.32 minutes including 100 seconds of initial waiting. Jobs ran in parallel. Neither sum is elapsed research time. Provider invoices, CI charges, developer labor, historical asset creation and unobserved provider retries are unknown. Four calibration calls and two supplemental reviews bring total measured inference to **$1.248259722**. The 90 workflows through the last candidate diagnosis consumed 417.00 summed job minutes, including 139.18 in separate evaluation and 76.35 in regression and report generation. This cutoff excludes subsequent publication checks.

| Mechanism | Evidence in these runs | Decision for the next controlled block |
|---|---|---|
| Implementer and retries | $1.227282, including $1.011990 in failed sessions. Attempts beyond each first cost $0.964021 and overlap with failures. | Preserve implementation. Require a new discriminating observation before repeating a strategy. Test earlier escalation against identical failures. |
| Delivery QA and visual judgment | $0.010598 for 20 sessions. Detected a stale warning, disagreed on identical evidence and missed data loss. | Retain behavioral gates. Check objective UI states deterministically and reserve model review for unresolved visual decisions. |
| UI designer, tactical and strategic architects | One session each on the clean pilot plus a designer consultation during the last repair. Reused design approvals confound the other runs. | Price upstream creation separately. Compare blinded review of changed contracts with cached review for unchanged assets. |
| Delivery and release managers | One session each. Hash, build and contract checks already detect mismatches. | Test a deterministic handoff against separate model votes. No measured quality contribution yet. |
| History, consultation and new specialist roles | No validated lessons or equivalent absence controls. | Add no new role. Keep proposed lessons outside production retrieval until controlled evidence supports promotion. |

A retrospective rule flagged three consecutive implementation sessions containing nonzero checks and no recorded pass. Across the first nine paid runs, it triggered on e8f432b, f3b9546 and 71a4ba2. The remaining implementation sessions cost $0.451017 combined. The third case eventually fixed concurrent writers, so treating this whole amount as avoidable waste would be wrong. Across all ten paid runs only 4 of 50 adjacent implementation pairs shared a reported compiler code. Compiler codes are a weak signal for repeated hypotheses and logs can truncate intermediate checks. There is no causal savings estimate.

The first pilot repair spent about $0.00250 per newly passing platform check on the 21-check intersection. Two platforms can expose the same defect, so this cannot estimate cost per distinct root cause. The follow-up cost about 9.8 times as much as the first repair. There is no justified probability of future acceptance or estimate of expected cost per migration. A denominator built from selected retries would be misleading.

The ledger records 65,469,085 input tokens, 60,400,000 cache hits (92.26%) and 503,914 output tokens. Among 22 implementation sessions with request telemetry, 15 failed sessions grew from a median 7,942 to 41,907 input tokens per request. Seven completed sessions grew from 7,699 to 32,878. Median endpoints are descriptive. Longer failed sessions may reflect harder tasks. The instrumented implementation sessions all used the immutable treatment. Evidence utilization, independent context latency, retrieval precision and the causal effect of window size remain unmeasured. Legacy advice was already active. All 60 implementation sessions received legacy guidance. The first 51 received the same four entries. In the final run the mix changed. Across all runs the locator matched 51 of 53 delivery entries and 28 of 55 shutdown entries. It returned zero locations for edit and layout, although each supplied 60 historical scripts. These are exposure indicators. No evidence demonstrates that a cited script caused a fix. Unmatched source locations alone cannot establish irrelevant advice. The two new storage proposals and the three earlier proposals have no authority to influence retrieval.

The observed diagnosis timer covers local evidence parsing only and often rounded to zero. It cannot measure time to the first correct diagnosis.

## Constraints on interpretation and prioritized backlog

1. Keep the experiment at qualification scale while the access boundary and oracle gaps remain unresolved. Establish protected evaluator storage, build provenance, independent desktop boundaries, Windows fault injection parity, explicit serialization faults, simultaneous writer scheduling and retained read-only startup checks. Test malformed controls against every reader. Treat unsupported mutations as a hold.
2. Reset the originals with the new guards. Check the actual Cargo target and serialized shape before lengthy model work on f3b9546. Diagnose the Linux fault setup on 1785762. Separate storage preservation from visible error reporting for ac3da4f and e8f432b. Replay all existing regressions after each intervention. Restore only verified frontier points.
3. All six merged products match 409 of 426 Daymark template lines. The capability manifest and admission checks expose leakage. Template-free clean production, maintenance, unseen log analysis and migration still lack comparable live deliveries. The family probes are evaluator fixtures. They cannot substitute for production evidence.
4. Freeze a qualified revision, then counterbalance equal-budget arms in design.py. Separate template availability, context treatments, conditional role activation and retrieval. Validate learning against independent transfer and counterexamples. Five proposals remain unpromoted. No paired effect, uncertainty interval for an architectural comparison or transfer benefit is currently estimable.
5. Retain the original goals of 90% repeatability and 80% unseen-domain acceptance, no known critical integrity defect or disconnected critical verification in accepted software, explicit accounting, data preservation and economic justification. None of the observed runs establishes general superiority.

## Benchmark calibration

The maintenance evaluator accepted nine reference transitions. It caught duplicate-ID imports and edits applied by title to more than one record. The log evaluator accepted 15 assertions on normal, reversed and empty inputs, including 100,000 generated events plus boundary cases. It caught an inclusive time endpoint and accidental sorting. The frozen legacy executable reproduced five preserved behaviors and dropped its final unterminated line. The migration must correct only that declared defect within this scope. The evaluator controls are isolated from agent workspaces and provide zero production credit. See family-controls.json.

## Reproduction and evidence

See [architecture and interaction diagram](architecture.md), [frozen inputs](fixtures.json), [production accounting](economics.json), [study directive](goal.md) and [Phase I](../integrity/). The execution and lesson hash chains have separate anchors. Each run's trial digest, artifacts, implementation counts, session costs and available telemetry live in executions.jsonl. The accompanying archive preserves source bundles, PAX snapshots, pending patches and evaluation receipts. Verify SHA256SUMS before importing anything. The archive is research material. Use isolated disposable build workers.

From the repository root, use Python 3.12 or later. The following commands perform offline checks and regenerate the dashboard without dispatching a model.

```sh
python3 -m unittest discover -s research/phase2
python3 -m unittest discover -s research/integrity
python3 -I docs/goal-wip-factory-operator-alpha/linux-native-verify-negative.py
python3 research/phase2/report.py Modus-Phase-II.html
python3 research/phase2/learning.py
python3 research/phase2/family_controls.py
```

To recover a source, use the archived inputs directory and a new empty destination as specified by recover.py. Clone each delivered.bundle on main, compare HEAD and HEAD^{tree} to the appropriate delivery.json, and compare the two executable hashes to the platform proofs. For the original 1785762 archive use its PAX commit and tree identity. A new import commit will differ. Source recovery does not guarantee byte-reproducible future toolchains. The workflow index records the qualification window, including failed diagnostic jobs. CI artifacts have finite retention.
