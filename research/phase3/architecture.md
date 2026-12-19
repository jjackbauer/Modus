# Phase III architecture review • 19 December 2026

**Research question from the assignment**

> Can Modus autonomously transform a substantial, previously unseen
> product specification into a usable, independently verified software
> system, while maintaining convergence, architectural integrity and
> economically defensible production costs?

**Baseline verdict** — At `43af8d0f9a0b13b34dd22f1ba2d4c9c854576d81`, the factory demonstrates repair of selected desktop defects. Its recorded runs establish neither generalization nor independent acceptance. New capabilities need direct proof before product dispatch. The diagrams describe the audited baseline. The final section specifies experiments for the web path. No diagram or proposed role earns execution credit.

## What actually runs

Modus supplies the plugin and scheduling vocabulary. WIP supplies the scoped model and tool loop. The factory persists work and conditions dispatch on the current state and event. The research workflow assembles independent measurements around the operator. An external experimenter staged follow-ups in Phase II. A successful workflow or a recorded release alone cannot confer independent acceptance.

```mermaid
flowchart TD
  Input["Operator and frozen inputs"] --> Host["Factory host"]
  Schedule["Scheduled occurrence, when configured"] --> Inbox["Durable event processing"]
  Host --> Inbox
  Inbox --> Stage["Stage and state checks"]
  Stage --> Dispatch["Profile and permission checks"]
  Dispatch --> WIP["WIP session"]
  WIP --> Model["DeepSeek"]
  WIP --> Tools["Scoped tools"]
  Tools --> Tree["Candidate worktree"]
  Stage --> Verify["Host validators and QA"]
  Tree --> Verify
  Verify --> Seal["Sealed source and artifact identities"]
  Seal --> External["Independent workers"]
  External --> Decision["Evidence and release decision"]
  WIP --> Trace["Session traces"]
  Decision --> Audit["Outcome reconciliation"]
  Trace --> Audit
  Audit --> Learn["Hypothesis ledger"]
```

The 0.3 integration proposal treats profiles as versioned definitions, the session store as operational memory and the blackboard as an index over owned evidence. [Operator Alpha v0.3](../../harness/requirements/Wip.Factory.Operator.Alpha.v0.3.md) separates contract approval, review and merge authority. D-04 allows deterministic architecture checks. D-06 puts control state outside the product tree. D-09 limits automatic contract approval to exact preapproved templates and parameters. It grants no merge authority.

[FactoryDispatchWorker](../../WIP/Wip.Factory.Core/Fanout/FactoryDispatchWorker.cs) claims outbox events, checks inbox acknowledgments and quarantines exhausted attempts. [WorkStates](../../WIP/Wip.Factory.Core/WorkStates.cs) rejects invalid transitions. [FactoryStagePipeline](../../WIP/Wip.Factory.Host/Factory/FactoryStagePipeline.cs) binds events to states and checks head, base, contract, review and policy identities before merge. A no-op dispatch is possible for an unmatched pair. Count actual state changes alongside consumed events.

```mermaid
flowchart TD
  Proposed["Requirement submitted"] --> Parsed["Proposal recorded"]
  Parsed -->|Contract approved| Aligned["Requirements aligned"]
  Aligned --> Gate["Architecture checks"]
  Gate --> Ready["Implementation ready"]
  Ready --> Work["Implementation requested"]
  Work -->|Attributable diff| Review["Review checks"]
  Work -->|Retryable failure| Repair["Bounded rework"]
  Review -->|Rejected| Repair
  Review -->|Accepted| Authority["Await merge authority"]
  Authority -->|Approved| Delivery["Pre-merge validation and QA"]
  Delivery -->|Veto or drift| Repair
  Repair -->|Budget remains| Work
  Repair -->|Exhausted| Failed["Failed"]
  Delivery -->|Ready| Merge["Record merge effect"]
  Merge --> Verify["Verify merged revision"]
  Verify -->|Failed| Correct["Compensation or new work"]
  Verify -->|Passed| Released["Release and observation"]
  Released --> Replay["External replay"]
  Replay -->|Confirmed defect| Correct
  Replay -->|Control or evidence gap| Hold["Evaluator review"]
```

D-08 permits delivery rework **before** merge. A merged revision that fails verification requires a separate corrective action. Phase II used an additional bridge through [decision.py](../phase2/decision.py), [feedback.py](../phase2/feedback.py) and [govern.py](../phase2/govern.py). It recomputes a verdict, bounds follow-up depth and passes only approved defect categories to production. The ordinary bridge requires complete evidence. [admit.py](../phase2/admit.py) rejects reruns. The prior dispatch was scoped to one already attempted repair.

## Role accounting

I verified the execution and learning hash chains against their Git anchors and reproduced [the three-version comparison](../phase2/trajectory.json) from stored observations using `lineage.compare`. This was a replay of evidence, without rebuilding the executables. The accounting below sums [execution rows](../phase2/executions.jsonl) whose kind is `session`. Two duplicate-ID host postconditions carry no model traffic. A completed session can return a veto. Request counts are recorded model requests and exclude unobserved transport retries.

| Responsibility | Completed / failed sessions | Requests | Estimated USD | Recommended activation on the web path |
|---|---:|---:|---:|---|
| Requirements Analyst | 0 / 0 | 0 | 0 | Invoke for decomposition and ambiguity on a new contract. Validate coverage and cycles deterministically. |
| Strategic Architecture Analyst | 1 / 0 | 1 | 0.000422 | Review system boundaries, data ownership, design and cross-delivery drift when contracts change. |
| Tactical Architecture Analyst | 1 / 0 | 1 | 0.000397 | Review HTTP contracts, readiness, integration edges and testability before editing. |
| UI/UX Designer | 2 / 0 | 2 | 0.004395 | Produce concrete screen and state specifications before implementation. Revise on a cited rejection. |
| Implementations Analyst | 14 / 46 | 2,136 | 1.227282 | Permit scoped edits and checks only on dependency-ready work in a private workspace. |
| Review Analyst | 0 / 0 | 0 | 0 | Run mandatory validators per candidate. Use a separate reviewer for design and unresolved semantic issues. |
| Delivery Manager | 1 / 0 | 1 | 0.000383 | Validate approvals, dependency state and drift deterministically. Retain designated design review. |
| Delivery Analyst | 0 / 0 | 0 | 0 | Let a trusted launcher run preparation, readiness, clean integration and teardown on delivery events. |
| Delivery QA | 20 / 0 | 20 | 0.010598 | Exercise real browser journeys. Bind visual review to approved screens, viewports and observed states. |
| Release Manager | 1 / 0 | 1 | 0.000435 | Require independent replay, artifact reconciliation and mutation witnesses. Record design sign-off separately. |
| Operations Analyst | 0 / 0 | 0 | 0 | Outside the assignment. No infrastructure role or credential. |

The last column is a proposed allocation. [FactoryRolePack](../../WIP/Wip.Factory.Adaptation/FactoryRolePack.cs) declares nine base identities plus two desktop specialists. The four architecture and manager sessions were design votes. The designer supplied token choices to a host-defined layout in the pilot and participated in a rendering diagnosis later. [DeliveryQa](../../WIP/Wip.Factory.Host/Factory/DeliveryQa.cs) uses a model to choose an additional journey boundary and to assess captured evidence. The driver performs inputs. The pipeline's ordinary architecture gate checks the repository and frozen contract. This leaves a significant gap in domain modeling and interface design.

[RealModelImplementationRunner](../../WIP/Wip.Factory.Host/Factory/RealModelImplementationRunner.cs) provisions a worktree and registers list, read, search, patch, write and bounded command tools. Its implementation profile permits 40 steps and 900 seconds per invocation. The stage handler declares 10 rework and 30 implementation retry limits. These are distinct controls, with no aggregate expenditure guarantee. The runner constructs a permission resolver with no host evaluator argument. The definition ceiling still applies. Designers and QA use model-only profiles. The ceiling alone cannot contain build scripts or candidate code.

## Cost and context

Across 14 recorded production workflows, four imports stopped before inference. Ten invoked the model, one workflow was green and zero earned independent acceptance. The 86 sessions generated 2,162 requests, 60,400,000 cached and 5,069,085 uncached input tokens, and 503,914 output tokens. The historical [ledger](../integrity/ledger.py) applies USD 0.003, 0.15 and 0.60 respectively per million tokens. This gives **USD 1.24391115** for production and **USD 1.248259722** with four calibration calls and two supplemental reviews. Provider invoices and runner charges remain unknown. Cost per accepted delivery is undefined.

Implementation consumed 98.66% of production inference. Failed sessions cost USD 1.011989928 and later implementation attempts USD 0.964021410. The categories overlap. The production jobs used 12,088 summed seconds with 100 seconds of initial waiting across workflows. Summing 11,779 seconds of workflow duration double-counts parallel time. [Workflow history](../phase2/workflows.json) also includes separate evaluation and reporting jobs.

The DSH efficiency and reliability proposals emphasize explicit task state, bounded evidence retrieval, authority checks, transitive invalidation and full verification of integrated bytes. The v0.4 remediation proposal separates DSH changes from factory work. In Modus, [AgentExecutor](../../WIP/Wip.Runtime/Runtime/AgentExecutor.cs) commits tool transitions to the message ledger, preserves full tool batches and can project active history independently. The production records identify `deepseek-flash` and a configured 1,048,576-token ledger window. No independent DSF component version or separate DSF execution was established from these traces. Do not infer a provider build from an alias or equate a configured window with a measured model limit.

[Request telemetry](../phase2/fieldstudy.json) covers 22 implementation sessions under the immutable treatment. Median request inputs grew from 7,942 to 41,907 in 15 failed sessions and 7,699 to 32,878 in seven completed ones. The inputs and task difficulty vary. A 92.26% cache hit ratio leaves the effect of window size unidentified. Compare immutable prefixes with bounded projections on matched tasks under equal budget, recording first-pass acceptance, regressions, latency, misses and inclusive spend. No window change is supported yet.

## Adversarial findings and transfer tests

| Evidence | Failure mechanism | Discriminating check for the web class |
|---|---|---|
| [Matched replay](../phase2/trajectory.json) progressed from 16 to 21 to 23 of 27 | A passing workflow still lost concurrent writes. Two unchanged failures became more damaging on restart. | Measure state, persisted facts, client feedback and restart under contention. Preserve severity and unknowns alongside binary results. |
| [Unreleased candidate](../phase2/last-candidate.json) passed 25 of 27 under v7 and 23 under v8 | Preserving an existing field hid its propagation to an unrelated record. | Check identity and absence of unauthorized secondary effects independently after mutation and restart. |
| [Visual calibration](../phase2/calibration.json) and [supplemental replay](../phase2/reaudit-result.json) | Reviewers disagreed on identical imagery. A visual pass also missed storage defects. | Require a cited design rule and state-specific observation. Keep conflicting verdicts, repeat the same input under calibrated conditions and hold material divergence. |
| [Disclosure audit](../phase2/economics.json) | Six merged outputs matched 409 of 426 lines of the desktop template. | Exclude product-specific assets and evaluator access. Measure clean production separately from fixture qualification. |
| [Mixed producer identity](../phase2/evidence/50461939301-linux.json) | A worker dropped the current source pin. | Reconcile Git tree, execution, evaluator, container, running native image and served asset digests. Replay a deliberately mismatched receipt. |
| [Independent worker](../phase2/independent.py) and [Linux isolation](../phase2/jail.py) | A separate runtime user still shares a display. A build script can influence compilation. | Run untrusted builds without model credentials, engine socket, host home or evaluator storage. Use isolated browser contexts and separate verdict authority. Treat launcher and container definitions as executable inputs. |
| [Retry analysis](../phase2/audit.py) | Four of 50 adjacent attempts shared a compiler code. One flagged streak later repaired concurrent writes. | Record invariant, hypothesis, intervention, observed outcome and failure origin. Repeated evidence should change diagnosis. Automatic abandonment could discard a recoverable candidate. |

## Decision record

1. **Reuse roles conditionally.** A versioned dependency graph with ownership, prerequisites, contract digests, test plans and bounded recovery is the first intervention to evaluate. Require each changed interface to reopen affected consumers. Isolate shared lockfile changes and revalidate the integrated checkout. Add no permanent integration or test-engineering model role without a matched counterexample.
2. **Separate three verdicts.** Capability qualification, product verification and independent acceptance each need their own state. Missing positive controls, ineffective mutations, a missing browser run or unverifiable artifacts hold acceptance. Only a reproducible product defect authorizes a product repair. Route design, architecture, requirements, tooling, evaluator, provider, budget and orchestration findings to their owners.
3. **Preserve the best verified revision.** [progress.py](../phase2/progress.py) compares verified, defective and unknown sets within a common block. Its reducers are desktop-specific. Reuse the comparison principle on the same web contract, case universe and evaluator revision. Preserve incomparable candidates and restore a strictly superior one only into a separate worktree.
4. **Keep learning provisional.** The [learning ledger](../phase2/learning.jsonl) contains five proposals and no promoted lessons. The factory can schedule occurrences and reconcile pending reflection attempts. Neither facility proves a scheduled model invocation. Schedule evidence reconciliation and stale-work detection separately from event-triggered repair. Require independent matched transfer and counterexamples before promotion under [learning.py](../phase2/learning.py). Archive disputed or retired proposals. A successful fixture alone establishes no organizational learning.

The largest outstanding risk is mistaking a second implementation path for a general factory capability. Report the executor and entry point used, which authority checks actually ran, and which prior benchmarks were replayed. A separate research runner must establish its own evidence for each claimed capability.
