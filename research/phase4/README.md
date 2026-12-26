# Phase IV | Adaptive production

See the [architectural decision register](architectural-decisions.md) for controller policy, reopening rules and offline replay.

## Intent

> Faça um plano para os items 1,2,3 e 4

> Go for it. Implemente o plano completo na branch do Fidelis, utilizando as abstrações existentes da WIP Factory em C# e validando cada fase experimentalmente.

> adicione suporte para o GLM 5.3 e o Kimi K3.1 pro, acho que são bons variantes com grande capacidade. deixe também o stub do dsv4.1 pro

> Agora valide experimentalmente os 4 itens com execuções reais do Fidelis, comparando cada um isoladamente e em conjunto contra o baseline. Quero ver custo, qualidade, tempo e retrabalho.

## Boundaries

The production entry point remains `factory web-produce`. Without configuration it uses the original Flash policy and serial scheduling. A trusted operator can select a policy using the absolute file path in `WIP_ADAPTIVE_POLICY`. The sealed product request cannot select a host, credential, policy or tool. Reviewers run in separate WIP sessions. The detached controller still owns the global budget, materialization and acceptance. Generated text and votes have no release authority.

The test-only rate cards in the host tests exercise arithmetic. Use current contract rates for a paid deployment. A tariff contains `Model` with a single `Value`, plus positive integers `Cached`, `Fresh` and `Output` in nanodollars per token. The upper estimate doubles those rates. The meter reserves the full upper bound before each call. Missing usage retains the reservation. A real invoice supersedes estimates only after independent reconciliation.

| Mechanism | Control | Treatment | Limits |
|---|---|---|---|
| Context | Existing role projection and shared contract | Scoped graph over blackboard references, dependency closure, frame reuse and lossless packing | The byte bound is conservative. Local reuse cannot establish provider cache savings. |
| Routing | Flash with thinking disabled | Consult once on failure, bounded escalation, independent review and reset at each decision | In this pilot the expert uses thinking on the same Flash endpoint. No cross-provider quality conclusion is possible. |
| Scheduling | Serial reviews | Up to three independent reviewers, write conflicts and prerequisite checks, critical path priority and checkpoint receipts | The controller retains milestone authority. Only an independently pinned bundle can restore votes. Every vote passes its original validator again. |
| Memory | No advice | One preselected serialization lesson for the designer following a documented failure | This is a trial intervention, with no automatic promotion or cross-product learning claim. |

The routing modes are Economy, Expert, Sticky and Consult. Provider bindings are `deepseek-flash` with `DEEPSEEK_API_KEY`, `glm-5.3` with `ZAI_API_KEY` and `kimi-k3.1-pro` with `MOONSHOT_API_KEY`. The last two use separate, fixed vendor endpoints. `deepseek-v4.1-pro` is a disabled stub. A change of provider requires independent data authorization. The comparison workflow uses only the original DeepSeek credential.

Persistent observations and checkpoints require an operator-owned private store. A memory promotion requires an external pin over canonical `pairs.json` v1 with matched case, revision and conditions, different evidence digests, a control and a candidate, accepted and gate outcomes, and rework counts. Duplicate evidence, evaluation holdouts and unknown lessons fail closed. Three wins with no regression are the minimum for advice. This policy is a conservative heuristic. No output from the current run supplies its own promotion evidence. A review bundle uses `ReviewPin` over canonical `reviews.json` with version 1 and a reviews array of receipt and vote objects. Do not reuse old votes in a comparison.

## Design-stage pilot

The C# `AdaptiveExperiment` entry point binds one sealed, digest-checked request to six isolated dispatches. The revised protocol caps each arm at 45 cents. Archived 60-cent receipts remain replayable. A single reservation covers all six per-arm ceilings. The order is context, memory, baseline, scheduler, router and combined. Each starts from the same prior inventory, architecture, contract and empty review history. Each may attempt three design rounds with three independent roles, subject to a common 2,000-second deadline per arm and a 6,000-second deadline for the series. Ordinary dispatches keep 1,000 seconds. The sealed comparison waits for concurrent usage receipts before refusing a reservation that would otherwise exceed the ceiling. No waiting caller can spend until the meter admits it under the original financial bound. Only this sealed comparison allows 24 calls per arm, providing room for up to 12 extra calls beyond three complete rounds. Ordinary dispatches retain their 14-call cap. The private input cannot increase either limit. Use the audit flag `--legacy` for earlier 14-call comparisons. Unpriced usage stops the sequence. A lost reply remains fully reserved until reconciled. Never reuse a relay key or resubmit an old ciphertext. The authenticated private controller must reconcile every prior attempt before issuing another dispatch.

Measure the following from the private reply.

- Recompute ledger hashes, tariff arithmetic and reservations in causal order, allowing interleaved finishes. Compare low and high estimates separately. Preserve unresolved holds and never label estimates as invoices.
- Use host wall time for elapsed time. Provider elapsed time is a sum across calls and can exceed wall time. Exclude the shared CI build and transport from arm timings.
- Count rejected designs, additional rounds, JSON repair attempts, consultations and incomplete runs separately. Keep censored failures in the results.
- Check the unanimous vote gate, screen-state evidence and viewport requirements independently of spend. Approval is a design decision. It cannot prove delivered software, accessibility or behavior in a running browser.
- A single run per arm leaves model variance and provider cache carryover uncontrolled. Repeat with counterbalanced order and independent tasks before promoting a default. Report an untriggered intervention as such.

## Offline reproduction

From the repository root run the following with .NET 10 and the Phase III transport dependencies.

```sh
dotnet test WIP/Wip.Factory.Host.Tests -c Release --filter 'FullyQualifiedName~Web|FullyQualifiedName~Adaptive'
python3 -B -m unittest discover -s research/phase3
```

The branch CI additionally checks the public scripted fixture with the independent materializer. These checks exercise protocol and implementation behavior. They are excluded from all live measurements. Keep private input, replies, evidence, keys and metrics outside this repository.

## Recovery and comparison criteria

The designer must provide a complete replacement with nonempty system, accessibility and screens arrays and a complete set of fields per screen. An incomplete design consumes its recorded usage and fails before publication. A bounded correction receives the missing field name. The comparison allows five designer retries and two reviewer retries per request, subject to the aggregate limits. Invalid design votes are rejected before ledger success. Valid vetoes are never retried for approval. Reviews start with 24,576 output tokens (49,152 on the first retry after truncation). A length stop is a failed call and can double the next attempt's output allowance, subject to the same session, wall and spend limits. Completed negative decisions remain vetoes. If a parallel review fails, the scheduler stops admitting new jobs and lets the in-flight requests settle unless the caller cancels.

The detached audit checks identity, all hash-chain links, tariff arithmetic, call ownership, round attribution and the three-role gate. It accepts a unanimous approval at any round or three complete rejected rounds as a comparable observation. A generic hold, missing usage, missing vote or partial round cannot demonstrate a saving. Report priced estimates and unresolved reservations separately. Route checks look for literal route templates in screen route fields, excluding prefixes. Viewport checks look for explicit dimensions. These are documentation coverage indicators only. A third rejection counts as a rejection but produces no fourth design, so it is not a third revision.

Run the audit outside the public checkout with the unsealed private material and identities pinned by the operator. The report is private.

```sh
python3 -B research/phase4/audit.py "$REQUEST" "$REPLY" "$RUN_ID" "$FACTORY_REVISION"
python3 -B -m unittest discover -s research/phase4
```
