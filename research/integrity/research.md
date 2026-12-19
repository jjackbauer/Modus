# Evidence and remaining work

## Prior evidence

The original branch head and the audited SHA matched. The audit, Git bundle and GitHub artifact receipts were checked independently. The application tree is 35f51ed4124473d22ad8b8fefcaeb0cbb968fc61. The historical workflow was downloaded from run 50426756911. SHA-256 of its shared corpus ZIP was 682a59c7b6d070e077cfc3efa379aa09ca1e07cb83274531ca2a40dfdad39acd. One of 26 metric files belonged to a different contract. The 25 execution times come from the original audit, not fresh clock measurements. Revisions and treatments differ.

| Historical observation | Recovered value |
|---|---:|
| Legacy approvals | 4/25 |
| Trace rows / session identities scoped by run | 424 / 423 |
| Implementation rows / distinct sessions | 109 / 108 |
| Failed session outcomes / additional host rejection | 49 / 1 |
| Failed implementations reaching 40 steps | 36 |
| Input / cached / uncached | 89,620,971 / 82,777,328 / 6,843,643 |
| Output | 1,145,133 |
| Cache fraction | 92.36% |
| Sum of run durations | 316 min 59 s |
| Median / nearest rank P90 / P95 | 684 / 1,515 / 1,609 s |
| Estimated inference / legacy approval | $1.961958 total / $0.490490 per approval |
| Failed workflows / failed implementation sessions | $1.820693 / $1.159187 |
| All implementation / after first implementation per run | $1.812185 / $1.324144 |
| Four-round design failures | 7 runs, 2,524 s, $0.052554 |

Run 50415924780 has a completed model session followed by a zero-token validation failure with the same ID. The dispatcher explicitly records this host observation separately. Retain both facts. Five runs report zero outer remediations despite multiple implementation sessions. Two approvals had one implementation session and no outer retry. Every historical approval still included at least one failing Cargo invocation. Strict zero-failed-check yield among the 25 workflows was 0/25. A failed intermediate test may be productive exploration.

The historical price basis per million tokens was $0.003 cached, $0.15 uncached and $0.60 output. The model name is a requested alias. Estimates do not establish billing. The historical cost per independent acceptance, active working time, human interventions, hidden provider retries, electricity, runner fees and amortized development costs cannot be inferred. Missing counters remain null. The dispatcher now meters non-streaming model-interface requests, invocations and elapsed loop/tool milliseconds. Traces that never reach the dispatcher, including abrupt process death, remain incomplete.

## Convergence and organizational memory

The median failed implementation processed 1,168,186 input tokens over 40 steps. The completed median was 559,939 over 23 steps. A high cache hit ratio can coexist with expensive repetition. There is no causal evidence that trimming context improves diagnosis.

| Prefix of numeric Cargo exits equal to 101 | Failed and flagged | Completed and flagged | Failed and missed | Completed and unflagged |
|---|---:|---:|---:|---:|
| 2 | 38 | 14 | 11 | 45 |
| 3 | 35 | 10 | 14 | 49 |
| 5 | 24 | 2 | 25 | 57 |
| 8 | 13 | 0 | 36 | 59 |

These are retrospective associations with session failure, not labeled stagnation. Non-numeric checks are absent from this projection. No prefix is used to terminate work. Preserve exploration, allowlisted diagnostic categories and independent native diagnosis. RecoveryAdvice uses current error evidence ahead of ordinal hints, with prior summary data excluded from the prompt. The richer state reducer and lesson lifecycle remain offline. They have synthetic coverage only. The current per-run SessionStore uses a dictionary. Worktrees, operation records, redacted traces, design decisions, hypothesis ledgers and selected lesson receipts provide continuity. Durable mid-turn restoration has not been established.

The blackboard resolves reviewed capability entries under a fixed budget using receipt-derived rankings. The host can now withhold historical retrieval while continuing to record outcomes. Retrieval is a treatment, not learning. The replay reducer requires scoped evidence and a paired improvement before considering a lesson, and demotes on regression. Independent approval is modeled as an input and is not an authenticated production promotion path. No corpus promotion follows from this study.

## Design and specialization

Of 28 rejected rounds in the seven exhausted runs, three had no votes and 25 had four each. Those 100 votes included 39 dissents, 30 of which approved the system but requested screen changes. Strategic architecture supplied 15, delivery 13, tactical architecture 7 and release 4. Examples include real focus inconsistencies, a disagreement about restart selection, and an incorrect demand for the list filter inside the editor. One reviewer explicitly misread Ctrl+F as Ctrl+B F. The frozen revision already avoids double escaping. The six-choice designer cannot correct hardwired interaction semantics. The absence of votes does not prove provider failure.

Three other runs gained approval on identical previously rejected design bytes (50384367626, 50421298212, 50424135186). The new review loop preserves a valid veto on identical bytes, separates malformed responses and forwards mandatory findings. It avoids paying for a new vote on unchanged bytes. It cannot yet adjudicate contradictory findings or prove a token change fixed a behavior. Strict veto retention may increase failures and needs measurement.

| Scope | Examples | Interpretation |
|---|---|---|
| General | Locking, worktree isolation, evidence binding, immutable prompt history, capability policy | Reusable mechanisms, unproven external validity |
| Ecosystem | Cargo metadata, dep-info, locked Rust tests, Windows resource controls, X11 | Adapter-specific |
| Domain | Local file replacement, stale temporary file, restart and rollback | Requires a storage model |
| Product | Daymark module, mandatory view layout, palette choices, JSON paths, desktop command semantics | Explicit production asset |
| Leakage risk | Six fixed AC identities, hardcoded priority and focus rules, thumbnail coordinates, task-specific guidance within rust-desktop | Exclude this profile from held-out generalization |

The archived view had 409 identical lines out of 426 compared with board.rs.in. The remaining 17 lines contained substitutions. The frozen factory's Rust desktop class is a Daymark-specific producer. No unrelated product should enter that class by default. The independent visual layer also uses product geometry. The revised deterministic checker rejected all ten perturbations per platform after three escapes per platform. On four later frozen-pilot frame sets the original missed 12/40 and the revised missed 0/40, with all 36 unmodified frames accepted. These repeated transformations are correlated. This does not measure the multimodal model, accessibility, arbitrary content, native resizing or large datasets.

## Research backlog in priority order

1. Verify Windows handoff on a new passing product, test Windows replacement interruptions, process death at write boundaries, disk exhaustion, unsupported schemas, multi-writer races and actual serializer failures. Enforce verification isolation outside the candidate UID. Route late rejections to a new governed production attempt.
2. Add an externally controlled behavioral contract and capture execution-sensitive target coverage on shared libraries. Preserve evidence for invalid mutants separately from survivors. Disable generic admission of product-only templates.
3. Label genuine stagnation per step, capture declined interventions, durable state diffs and elapsed/model/provider costs. Test best-state restoration without discarding user changes. Audit the evidence behind profile promotion.
4. Freeze genuinely independent tasks. Calibrate the migration, schema and log-query oracles with private seeds before agent access. Never recycle the public fixtures as blind tasks. Complete paired production runs across five families, retrieval off/on, template-free and existing-codebase arms. Report paired uncertainty and observed negative transfer. Stop on new critical escapes.
