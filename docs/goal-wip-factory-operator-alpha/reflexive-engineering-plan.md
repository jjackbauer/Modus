# Reflexive Factory — reconsolidated engineering plan

Baseline for this branch: d35bff73, with historical 280 cases / 79 of 80 named requirements. Original blind pair failed and is spent; the known-input rerun cannot close independent PA-01/02.

## Executed increments (1–22 regression-tested at 9df55560; increment 23 pending CI)
1. Unconditional mandatory gates; immutable evidence references and profile identity/digest checks.
2. Profile registry: reuse existing cross-process lock, atomic same-directory writes, one profile per definition version, idempotent promotion preserving rollback target.
3. Remove unsupported confidence intervals derived from aggregate latency. Aggregate comparisons are descriptive only. Preserve the named test but report unavailable intervals honestly.
4. Introduce bounded matched-case lifecycle evaluation with independently specified case IDs, observed delivery, assurance and successor costs; require all hard gates and no per-case resource regression. Human minutes and USD compute costs remain distinct. No statistical generalization.
5. Trusted evaluator activation binds exact incumbent/candidate content digests and current pointer under the registry lock, and persists evaluation evidence. Legacy raw administrative promotion remains intentionally available for bootstrap/explicit authority; this increment does not prove that all runtime access paths enforce this trust boundary. D6 is explicitly synthetic.

6. Local telemetry and outcome ledgers share a cross-process lease, fresh reads, atomic snapshot replacement, and fail-closed handling of malformed records. Outcome id deduplication is serialized across independent instances. Free-text trace outcome and tool names are also redacted. This is a bounded local-file design with O(n) write amplification, not a claim of production-scale storage or a repair mechanism for legacy corruption.

## Remaining engineering
- Re-run regression and traceability gates after each increment. Review existing consumers of the changed descriptive aggregate API.
- Verify evaluator ownership of frozen protocol, actual evidence provenance, authorization of raw administrative APIs, and evidence-bound promotion recovery. Current evaluator consumes trusted observations; it does not generate or authenticate measurements. No real successor experiment yet.
- Introduce authorized nonproduction and requirement revision only after tracing existing work-state invariants; preserve all acceptance obligations. Evaluate a genuine no-production case.
- Investigate persistent hypotheses, telemetry cross-process integrity, controlled retirement, and capacity allocation. Do not create new agent runtime or mandatory stage absent evidence.
- Perform matched live-model lifecycle, successor, and harness-subtraction trials; use separate evidence from the synthetic D6 fixture.
- Freeze a new candidate and obtain a genuinely unseen evaluator-owned pair for PA-01/02; no relabeling spent tasks.

## CI investigation — run 49196795080 (2026-12-14 UTC)
At dd9a38eb the .NET host built with zero compilation errors. Regression totals: 289 passed, 4 failed (core 21/21, agents 80/82, host 169/171, workspace 14/14, architecture 5/5). Named inventory: 61 exact, 18 mapped, 1 missing, zero name-only. No PA acceptance.

Source inspection found two real-engine tests hardcoded to a developer's F: drive; the runner did not provision that binary. Both real proofs remain required. The new workflow builds the public RustLace repository at pinned source 4bb7f313 (v0.8.1) with the lockfile and passes the real binary path; compatibility must be demonstrated by CI. The compliance gate also ran before the architecture test assembly existed on the clean runner; all suites are now built before execution. That order defect is established, but the exact missing names from the failed assertion were not printed. The descendant-listener test had a release/rebind port race and insufficient diagnostic output; its fixture now binds port zero inside the actual child and reports the bound port before asserting both ownership and exact child PID. The prior failure's exact cause is not established; do not modify the production prover without new evidence. Normal test verbosity and TRX artifacts retain assertion failures. No failed tests removed, skipped, or weakened.

Run 49199969314 on 7046ea76 passed on 2026-12-14 UTC: 293/293 cases, all five suites green, real RustLace provisioned. Named coverage remains 61 exact + 18 mapped + 1 missing, zero name-only. The missing behavior is PA02_GivenDifferentBlindRequirement_UsesUnchangedFactoryBinary; it requires new evaluator-owned blind evidence, not a placeholder or synthetic test. The 79/80 traceability gap and independent PA-01/02 remain open. No measured live-model performance claim.

## CI investigation — run 49206011548 (2026-12-14 UTC)

At 397eafe4 the host and all test assemblies compiled. Core 21/21, agents 87/87 (all five new ledger cases passed), host 170/171, workspace 14/14, architecture 5/5: 297/298 total. Named coverage remains 79/80. The only failure is Candidate_GivenOwnedProcessTreeOnAllocatedPort_ProvesIdentity, at the 20-second stdout readiness wait, before any production prover assertion. This localizes the failure to child fixture startup/announcement; the precise reason PowerShell did not report readiness is unproven (stderr was not collected by the previous fixture). Do not treat this as evidence that the production identity prover failed.

Replace the positive test's shell-dependent listener startup with a small test-only .NET executable built through the project graph, declared in Wip.slnx. It binds a real OS TCP listener on port zero and announces the port only after binding. Retain the 20-second readiness limit, existing reachability check, exact child PID, process-tree and production prover assertions. Drain stderr and report exit code on startup failure. Add a negative case against the same real child listener using an unrelated launcher. No retries, test skipping, relaxed acceptance rules, or changes to the production prover. Full regression validation pending. Do not advance to new production capabilities until this gate is green.


## CI investigation — run 49213046901 (2026-12-14 UTC)

At efca1401 the full gate passed: 299/299 (core 21, agents 87, host 172, workspace 14, architecture 5). The new real TCP fixture and negative case passed. This is one clean run, not proof that all intermittent failures have disappeared. Traceability remains 79/80; independent PA-01/02 remain pending.

## Increment 7 — evaluation-bound recovery

The previous evaluated activation stored an evidence digest but active resolution did not read it; rollback discarded both the current and prior binding. A missing or changed evaluation could therefore survive a restart undetected, and repeated rollback could silently restore a previously evaluated profile as if it were administrative. Preserve both current and previous evaluation digests in the pointer, verify content digest, exact candidate and incumbent identity, and reproduce the recorded decision when resolving an evaluated profile or restoring it. Revalidate current policy on administrative activation and rollback. Recovery to a valid prior profile remains possible even if the current evaluation is damaged. Three new test cases cover missing/changed evidence, replay, and repeated rollback with two evaluated versions. Legacy pointers with null digests remain readable; the registry cannot reconstruct already-lost historical bindings, authenticate the evaluator, or prove the observations. The trusted administrative API remains available and is not a complete authorization boundary. No changes to hard gates or PA acceptance. CI pending.


## CI investigation — run 49220158670 (2026-12-14 UTC)

At 01708934 all five suites passed: 302/302 (core 21, agents 90, host 172, workspace 14, architecture 5). Build and real RustLace provisioning succeeded. Named inventory 61 exact, 18 mapped, 1 missing, zero name-only. PA-01/02 pending. Increment 7's three new cases passed.

## Increment 8 — freeze the corpus independently of submitted observations

The bounded evaluator previously accepted the expected case IDs and observations in the same submission; even a perfectly evaluated subset could omit difficult cases from the nominal corpus. Introduce a separate trusted-host protocol registration binding experiment ID, definition, exact profile versions/digests, protocol reference and canonical case set. Persist it under the registry lease, reject conflicting reuse of an experiment ID, and require an exact match before evaluated activation. Bind its digest into the stored evaluation and verify the frozen protocol on recovery. D6 registers the synthetic corpus before constructing synthetic observations, and remains explicitly a fixture. Three additional cases cover subset selection, immutable registration across instances, and missing/modified protocol recovery. Existing pre-protocol evaluations remain readable; they cannot retroactively prove a frozen protocol. The host API assumes a trusted caller; this is not authentication, measurement provenance, or proof that registration preceded real observations. Live-model evidence and explicit runtime authorization remain pending, as do nonproduction, investigation and independent acceptance. No changes to hard gates. CI pending.


## CI investigation — run 49227856924 (2026-12-14 UTC)

At 6d1ea4a1 the host, pinned real RustLace and all five suites passed: 305/305 (core 21, agents 93, host 172, workspace 14, architecture 5). Named inventory remains 61 exact + 18 mapped + 1 missing, zero name-only. The frozen protocol's three cases passed. Independent PA-01/02 remain pending.

## Increment 9 — immutable final results, including negative evidence

Freezing a corpus alone did not preserve rejected submissions. The prior path wrote only eligible decisions; a trusted caller could submit changed observations repeatedly for the same experiment or change an eligible outcome after rollback. Now an explicit final submission matching the registered protocol and current incumbent/candidate is recorded once under the same registry lease, even if the decision rejects it. Observations are ordered by case ID for stable replay; changing evidence for a finalized identifier is refused. A new experiment ID and protocol are required for a new trial. Identical eligible replay with the same active incumbent is permitted for recovery from interruption before pointer mutation, but is not new evidence. The finalized record is bound to content-addressed activation evidence and verified on active resolution/rollback. Historical pre-finalization records remain readable and cannot retroactively prove that negative results were preserved.

Four added cases (one theory with two inputs) cover rejected result preservation, refusal of a changed eligible result after rollback with canonical identical replay, and missing/changed result detection on recovery. This remains a trusted-host local ledger: it cannot authenticate observation origin or prevent a privileged filesystem writer from deleting history; registration of new identifiers still requires independent experimental discipline. No changes to hard gates, runtime acceptance or PA claims. Authority separation and genuine nonproduction remain open. CI pending.


## CI investigation — run 49236149237 (2026-12-14 UTC)

At e7095f4d all five suites passed: 309/309 (core 21, agents 97, host 172, workspace 14, architecture 5). The real pinned RustLace build passed; named coverage remains 61 exact + 18 mapped + 1 missing, zero name-only. The four final-result cases passed. Independent PA-01/02 remain pending.

## Increment 10 — explicit operator-authorized withdrawal before production

Request: "Continue a execução de engenharia autorizada pelo usuário: diagnostique falhas reais, implemente correções e próximos incrementos de forma mínima com testes adversariais, preserve Git e faça commits apenas nessa branch isolada, sem merge nem relaxamento de gates ou uso de resultados sintéticos como aceitação independente." Mechanism: authorized nonproduction, not simulated delivery. The existing state machine already permits Proposed -> Cancelled and dependency readiness treats only Released/OperationallyValidated as satisfying work-item prerequisites. Reuse that edge without adding states or a new runtime. The host CLI can withdraw an exact proposed contract before any approval (including a committed but not yet dispatched approval) with explicit reason and evidence reference. Commit cancellation and a distinct withdrawal event atomically with CAS; identical replay is idempotent, conflicting replay refused. Both approval paths check Proposed before committing, so a concurrent withdrawal cannot be followed by a new approval. Status exposes the reason, never a release or frozen acceptance. Three tests cover the actual CLI and durable state across instances, wrong digest/missing evidence/queued approval, and concurrent competing dispositions. This is operator attestation through the existing trusted local CLI, not authenticated authority, automatic detection of redundancy, verification of the cited evidence, or a genuine live-model no-production trial. The cancelled requirement does not satisfy dependencies and is not counted as delivered. An identical re-submission still deduplicates to the original work item; reopening/revision policy is a separate increment. No acceptance gates changed. CI pending.


## CI investigation — run 49245243177 (2026-12-14 UTC)

At e6d72f62 all five suites passed: 312/312 (core 21, agents 97, host 175, workspace 14, architecture 5). Build and pinned RustLace succeeded; named inventory remains 61 exact + 18 mapped + 1 missing, zero name-only. The three withdrawal cases passed. Independent PA-01/02 remain pending.

## Increment 11 — preserve hypotheses across reflection sessions

The existing HypothesisLedger enforces immutability only within its in-memory dictionary. A new ledger instance can publish a different statement under the same identity, losing the knowledge on which subsequent methodological trials should rest. Implement a local DurableHypothesisLedger in the existing adaptation module, reusing the core cross-process file lease and one atomic, non-overwriting record per hashed identity. Publication snapshots evidence refs, binds identity, statement, structured references and UTC publication time into the digest, verifies on read, and allows only exact replay. The original in-memory ledger shares artifact construction and remains available for fixtures; no persisted historical hypotheses existed in that ledger and their old digests cannot be upgraded retroactively. D6 uses the durable implementation and verifies the existing synthetic hypothesis on reuse. Six test cases cover reopening, snapshot immutability, competing publishers, three corruption variants and distinct identities. This is not verification of cited evidence, protection from privileged deletion/recomputation, a durable reflection budget, or integration with an autonomous live reflection scheduler. No change to acceptance gates. CI pending.


## CI investigation — run 49255335435 (2026-12-14 UTC)

At 1922c7da all five suites passed: 318/318 (core 21, agents 103, host 175, workspace 14, architecture 5). Build and real pinned RustLace succeeded; named inventory remains 61 exact + 18 mapped + 1 missing, zero name-only. The six durable hypothesis cases passed. Independent PA-01/02 remain pending.

## Increment 12 — durable reflection admission budget

The existing AgentReflectionPolicy stores cooldown, sliding-window admissions and signal deduplication in memory. A restart or a second independent policy instance can forget prior admissions. Introduce DurableAgentReflectionPolicy in the same module, reusing the existing policy's decision logic by replaying the persisted admissions under a core cross-process file lease. A positive decision reserves capacity before returning; atomic replacement, content digest and replay validation refuse malformed or inconsistent histories. Persist settings with the first successful reservation and refuse silent changes on reopening; refuse backward admission time and malformed/future signals. Only positive admissions consume capacity, including an admitted session interrupted before dispatch. Six new cases cover restart, exact time boundaries and UTC-equivalent duplicate signals, concurrent instances, invalid/insufficient signals, changed settings and clock rollback, and malformed or modified storage. This is bounded local storage with unbounded retained history and replay cost, not crash-proof accounting of completed sessions or tamper protection against privileged writers/deletion. No new scheduler or dispatcher: D6 remains an explicitly synthetic in-memory policy fixture; integrating durable admission with actual reflection dispatch and completion is still open. No changes to acceptance gates. CI pending.


## CI investigation — run 49266028336 (2026-12-14 UTC)

At 5843347c all five suites passed: 324/324 (core 21, agents 109, host 175, workspace 14, architecture 5). Host and pinned real RustLace built successfully. Named inventory remains 61 exact + 18 mapped + 1 missing. All six durable admission cases passed. Independent PA-01/02 remain pending.

## Increment 13 — admission derived from persisted observations

The trace store deliberately accepts multiple observations of a session, and its failure cluster Occurrences counts observations, not distinct sessions. Passing that number directly to the minimum-sample rule would inflate evidence. The existing host demo uses a synthetic signal and the operational dispatcher does not expose hypothesis content (its output artifact refs are empty); do not claim an autonomous model reflection from this seam. Connect the existing durable admission policy to the actual trace store contract: explicit work item, definition, pinned version, failure category and lookback; use distinct observed session identities and the first in-window matching timestamp per session, hash a canonical scoped cohort, return its actual session references and reserve through the existing durable policy. Three cases exercise the actual local ledger, including inflated counts, unrelated/out-of-window records, and restart/replay with an additional observation of the same session. The cohort is a bounded descriptive sample of failure observations, not proof of independent trials, diagnosis, frequency or causality; a changing window or late observations can change the cohort or timestamp. The policy still owns admission, not dispatch. No autonomous scheduler, actual hypothesis extraction, authenticated observations or live-model evidence added. No gate changed. CI pending.


## CI investigation — run 49276604440 (2026-12-14 UTC)

At 16104b65 all five suites passed: 327/327 (core 21, agents 112, host 175, workspace 14, architecture 5). Host and pinned RustLace built successfully; named inventory remains 61 exact + 18 equivalent + 1 missing, zero name-only. Acceptance remains pending, including PA-01/02.

## Increment 14 — explicit transient model output seam

FactoryAgentDispatcher previously verified that a successful WIP execution returned nonblank final content, then discarded it and returned empty artifact references. Introduce an explicit ExecuteWithOutputAsync seam using the identical pinned profile, authorization, capability and execution path. Existing ExecuteAsync delegates to it and still returns the original metadata-only result; failed/refused/blank executions expose no final content. A successful caller receives exact untrusted text, not a fabricated artifact reference or accepted evidence. Four added regression cases cover successful exact content and unchanged ordinary result, budget-exhausted partial content, blank successful content, and unpinned dispatch refusal. This does not persist raw output, validate a hypothesis, prove live model execution, authorize disclosure outside the trusted host, or schedule reflections. A consumer must validate and bind evidence before publication; do not log raw model text or treat it as an acceptance result. No gate changes. CI pending.


## CI investigation — run 49287022103 (2026-12-14 UTC)

At 1eeeb862 all five suites passed: 331/331 (core 21, agents 116, host 175, workspace 14, architecture 5). Host and pinned real RustLace built successfully; one named requirement remains missing and acceptance is pending. An existing CS8602 warning in RustLaceAnalysisCapability.cs remains; no build errors. PA-01/02 remain pending.

## Increment 15 — bounded reflection invocation and hypothesis publication

Connect the actual evidence admission, existing dispatcher output seam and durable hypothesis ledger in a trusted-host one-shot entry point, scoped to the dispatch's work item and pinned profile. No new runtime, tool definitions, scheduler or promotion route. A skipped admission never dispatches; a failed dispatch never publishes. The returned model text must be a bounded JSON object containing only a nonblank statement and the exact admitted trace reference set, without duplicate or fabricated refs. The host assigns the reflection-session identity, canonical refs and publication time; raw output and unsupported acceptance fields are not persisted. Nine regression cases use the real local trace, budget and hypothesis ledgers with the existing recording execution port: valid canonical publication/reopen/replay, six malformed or inconsistent outputs, insufficient evidence and failed partial output. This is structural validation and cohort binding, not verification of the conjecture or live model behavior. The trusted caller must provision a distinct WIP session; no autonomous scheduler, reliable session completion journal, semantic evidence verification, secret-detection guarantee or independent evaluator added. Failed or interrupted admissions consume their budget; the existing policy governs retries. No acceptance gates changed. CI pending.


## CI investigation — run 49298224924 (2026-12-14 UTC)

At 4caa7bdd all five suites passed: 340/340 (core 21, agents 125, host 175, workspace 14, architecture 5). The host and real pinned RustLace built; named inventory 61 exact, 18 mapped, 1 missing, zero name-only. Report explicitly records both PA-01 and PA-02 as not-run and acceptance pending. Existing compiler warnings remain. No live-model claim.

## Increment 16 — supply the actual admitted observations to reflection

The one-shot reflection invocation previously supplied only opaque trace identifiers and a failure category, despite requiring a testable conjecture about observed experience. With tools disabled, the model could not inspect even the recorded token counters or observation times. Carry a read-only projection of the first matching row per admitted session from the same trace query into the prompt, preserving the cohort identity, sample count and observed-time semantics. Equal-time rows retain query order. Include reference, observation time, input/output token counts; do not expose free-text summaries, tool names or outcomes, and do not imply complete session totals or causal diagnosis. Refuse a serialized evidence scope over 32,768 characters rather than truncate or silently select a subset. An oversized admitted cohort consumes its reservation, as with interrupted admissions. Two new adversarial cases cover duplicate and unrelated rows and oversized scope; the successful existing dispatch case now checks actual counters and omission of free text. This character bound is not a model token-budget guarantee. The exact observation projection is not yet persisted in a completion journal; the existing hypothesis references still identify sessions, not immutable observation rows. No scheduler, live-model validation, completion/recovery or independent evaluator added. No hard gates changed. CI pending.

## CI investigation — run 49310217883 (2026-12-14 UTC)

At b186e43b all five suites passed: 342/342 (core 21, agents 127, host 175, workspace 14, architecture 5). Real RustLace and host built, zero failed cases, one named requirement missing, acceptance pending. Existing compiler/analyzer warnings remain. No independent PA-01/02 or live-model claim.

## Increment 17 — durable dispatch attempt and exact evidence scope

The reflection cycle previously reserved budget and then invoked the runtime without a durable session claim or terminal record. If execution threw, a later changed cohort could admit the same session again, and the exact counters presented to the model were not recoverable. Add a local journal in adaptation, using the existing cross-process lease, atomic file replacement and content digest. Before dispatch, reserve the reflection session identity once and persist the exact bounded serialized scope (including work item, definition and version); record terminal failure category or published hypothesis digest after the corresponding operation. A thrown/interrupted execution leaves an unknown pending outcome, not an automatically replayable session. No raw model output, task or free-text telemetry is stored. Existing success and invalid-output cases now inspect the journal; three new adversarial cases cover interruption with a changed cohort, competing starts and immutable finalization, and modified storage. This is intentionally not an atomic transaction across budget, journal, runtime and hypothesis publication: a crash before the journal may leave only a consumed budget, a crash after hypothesis publication may leave an unknown journal entry with a published hypothesis, and a fresh admission for an already-recorded session may consume budget before refusal. Pre-dispatch refusals (oversize/self-source) still consume budget without a dispatch journal. Recovery reconciliation, scheduler integration and measured live-model behavior remain open. No hard gates changed; CI pending.


## CI investigation — run 49323141300 (2026-12-14 UTC)

At bdc63cdc all five suites passed: 345/345 (core 21, agents 130, host 175, workspace 14, architecture 5). The host and pinned real RustLace built; the measured report records one missing named requirement and acceptance pending. Existing compiler/analyzer warnings remain. No independent PA-01/02 or live-model claim.

## Increment 18 — reconcile a published hypothesis without replay

Source inspection confirms a crash after immutable hypothesis publication but before journal completion leaves a pending attempt; RunAsync refuses an already-published session and cannot repair it. Add an explicit trusted-host ReconcileAsync entry point to the existing cycle. Read both verified ledgers, require exact ordered distinct admitted evidence references and matching terminal digest, refuse orphan publications, missing success artifacts and conflicting terminal outcomes. If an immutable matching publication already exists, complete the pending journal using its publication timestamp; normal successful completion now uses the same timestamp so concurrent completion and reconciliation converge. Already completed matching records retain their historical timestamps. Without a publication a pending outcome remains unknown: no redispatch, new admission, fabricated failure or claim of execution completion. Eight new regression cases exercise concurrent recovery/reopen, absence of publication, and six conflict variants through the local ledgers with zero model calls. No automatic scheduler or cross-ledger transaction; a crash before journal creation can still lose admission linkage and repeated admission can consume budget before refusal. Matching refs are not independent provenance or authentication of a trusted writer. CI pending; no hard gates or acceptance criteria changed.


## CI investigation — run 49336121640 (2026-12-14 UTC)

At c1bef1ed all five suites passed: 353/353 (core 21, agents 138, host 175, workspace 14, architecture 5). Host and pinned real RustLace built; named inventory remains 79/80 and acceptance pending. Existing compiler/analyzer warnings remain. No independent PA-01/02 or live-model claim.

## Increment 19 — reserve reflection budget once per attempt identity

The cycle previously reserved capacity before discovering that the journal already held a dispatch identity; a changed cohort after the window could consume another slot for an unreplayable attempt. A journal precheck now refuses historical attempts before admission. To close the concurrent check/reservation race for new attempts, the existing durable budget supports a separate keyed admission method, serializes each admitted attempt identity under its existing lease, and rejects duplicate identities even when cohorts or windows change. Existing unkeyed callers retain their API and serialized digest shape (null keys omitted); replay validates uniqueness of non-null keys. The cycle uses the keyed path. Three new regression cases cover competing changed cohorts with spare capacity, reuse after restart and window expiry while preserving legacy unkeyed entries, and a legacy journal without a keyed budget. The existing interrupted-dispatch case now checks byte-for-byte budget preservation on refusal. A reservation interrupted before journal creation remains consumed and cannot automatically retry under the same identity; no refund or cross-ledger transaction is introduced. Pre-dispatch oversize/self-source refusals still consume the keyed reservation. Historical unkeyed reservations without a journal cannot be retroactively linked. All instances participating in keyed dispatch must use the same budget directory. No scheduler, independent provenance, live-model evidence, or gate changes. CI pending.


## CI investigation — run 49349124846 (2026-12-14 UTC)

At 54a2cbe5 all five suites passed: 356/356 (core 21, agents 141, host 175, workspace 14, architecture 5). Host and pinned real RustLace built; named inventory 61 exact, 18 mapped, 1 missing. Measured report explicitly records PA-01/02 not-run, acceptance pending. Existing warnings remain.

## Increment 20 — discover and reconcile pending reflection attempts after restart

The existing recovery API requires an exact attempt ID, but the journal filenames are hashes and the journal had no discovery operation. A restarted host without remembered IDs cannot perform recovery. Add a verified pending snapshot under the existing journal lease, including filename-to-identity validation and refusal of malformed records before any reconciliation. Release the journal lease before touching other ledgers, then reuse ReconcileAsync for each discovered identity. Unknown outcomes remain unchanged, published hypotheses are reconciled without dispatch or budget mutation, and conflicts propagate. Three added cases cover concurrent restart sweeps with mixed terminal/pending outcomes and corrupt or misplaced records. This is an explicit recovery entry point, not yet a scheduled invocation; scanning is linear in retained journal size, new attempts after the snapshot wait for another sweep, cross-ledger conflicts may stop a sweep after earlier repairs, and orphan hypotheses without journal records are not discovered by it. No automatic replay, refund, live-model evidence, independent acceptance or gate changes. CI pending.

## CI investigation — run 49361425526 (2026-12-14 UTC)

At 20631532 all five suites passed: 359/359 (core 21, agents 144, host 175, workspace 14, architecture 5). Host and pinned real RustLace built; measured acceptance remains pending, named inventory 79/80. Existing warnings remain.

## Increment 21 — persist actual returned dispatch observations in the production path

The production RealModelImplementationRunner constructs a dispatcher but never writes the session trace store consumed by EvidenceBoundReflectionAdmission. Connecting a scheduler to that empty evidence source would not yield operational reflection. Add an opt-in trace-store dependency to the existing dispatcher and wire the production implementation runner to the control-root telemetry directory. Persist one metadata observation for each returned port result, including exhausted budgets and completed-but-empty responses, before returning to the caller; never invent observations for pre-execution refusals or exceptions with unknown outcomes. No prompt, model content or tool arguments are recorded; the model ID is explicitly the requested model, tool names remain empty because actual invocations are not observed here. Existing callers without the store retain their behavior. Five regression cases exercise the real local ledger after reopening, successful/failed/empty output, no invented evidence for refusals or exceptions, and refusal to return success when the configured ledger is corrupt. Persistence failure propagates; a model execution may already have occurred and no transaction with model execution is claimed. The current production runner reuses a session identity per work item; repeated implementation attempts therefore do not become independent samples. The scheduled source currently emits WorkReady for an existing work item, not an operational reflection callback; a proper host composition and distinct session lifecycle remain necessary. No model invocation in these tests, no live evidence, no gate changes, and no PA-01/02 acceptance. CI pending.

## CI investigation — run 49373939074 (2026-12-14 UTC)

At 1199817c all five suites passed: 364/364 (core 21, agents 149, host 175, workspace 14, architecture 5). Host and pinned real RustLace built. Named inventory 61 exact, 18 mapped, 1 missing; measured PA-01/02 both not-run, acceptance pending. Existing compiler/analyzer warnings remain.

## Increment 22 — distinguish productive runtime sessions from reusable workspaces

RealModelImplementationRunner used the stable work-item-derived worktree identity for every model dispatch. Consequently distinct returned invocations collapsed to one session in the reflexive cohort. Preserve the existing worktree/branch identity for rework and its prior content; assign a new runtime SessionId to each actual invocation before saving the in-memory snapshot and dispatching, with the same explicit worktree path. A core cross-process lease keyed by the stable workspace identity is acquired before baseline/provisioning and held until the runner returns or throws, so cooperating instances under the same control root cannot concurrently edit that mutable workspace. Two regression cases exercise the actual production runner against a local HTTP response fixture (two distinct returned sessions, one retained worktree, no attributable diff or acceptance), and cancellation while another owner holds the workspace lease. Invocation IDs distinguish observed attempts, not independent experiments; replay may still perform a new real invocation, and a crash with unknown outcome has no fabricated trace. The lock does not coordinate different control roots, other Git writers, or concurrent initialization of different work items in the same repository. Existing worktree ownership is preserved, no new branches for repeated attempts, no changes to gates, no live model/PA evidence. CI pending.

## CI investigation — run 49386333966 (2026-12-14 UTC)

At 9df55560 all five suites passed: 366/366 (core 21, agents 149, host 177, workspace 14, architecture 5). Host and pinned real RustLace built; named inventory 61 exact, 18 mapped, 1 missing. Regression gates passed, independent acceptance pending. Existing warnings remain.

## Increment 23 — reconcile pending reflections in the exclusive host run

Recovery was callable only through a cycle that requires a dispatcher and admission policy; the operator's actual exclusive run never invoked it. Extract the existing unchanged reconciliation logic into the adaptation recovery component, preserving the cycle's public methods. Under the existing exclusive run lock, recover from control-root reflection/attempts and reflection/hypotheses before draining work. No credentials, model execution, budget mutation or new acceptance artifact is needed. An integrity conflict returns a distinct refusal without dispatch; unknown attempts stay unknown. Two host regression cases exercise real ledgers, lock ownership, restart and idempotence, unknown outcomes, a conflicting publication, refusal before event drain and lock release. This is a recovery hook, not autonomous admission or live-model reflection; the next producer must use the same directories. No background scheduling or discovery of orphan publications, no new acceptance evidence, no changes to mandatory gates. CI pending.
