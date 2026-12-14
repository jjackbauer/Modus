# Reflexive engineering — first implementation increment

Baseline d35bff73; no change to the frozen Operator Alpha candidate or its existing acceptance rules.

The historical v0.4 closure map records 280 cases, 79/80 named tests accounted for and a failed/spent independent pair. Both spent tasks passed in a subsequent non-blind run. Fresh independent tasks and a new freeze remain mandatory. These historical observations are not results of this branch.

This increment addresses two directly inspected problems in the existing improvement plane, not a replacement runtime:
- A candidate must pass every mandatory gate, even if the incumbent fails. Invalid/nonfinite measurements cannot authorize promotion.
- A published hypothesis must retain the exact evidence references it was based on. Snapshot the caller's collection and encode references structurally before hashing.

Four adversarial tests added. Build and tests are NOT RUN locally; this environment lacks .NET 10 and direct clone connectivity. No acceptance or measured performance claim is made.

Remaining investigation: the current evaluator's interval derives from the mean difference rather than measured dispersion; it cannot be interpreted as a calibrated confidence interval. The profile registry's pointer promotion is not bound to an evaluator verdict, and its process-local synchronization and unverified profile reads require further review. The demonstration uses supplied synthetic values rather than independent trials. Do not treat it as evidence of actual autonomous improvement.

Next experiment candidates: independently authorized justified nonproduction; successor recovery under a held-out change; retirement of an existing method with retained obligations and independent comparison; explicit allocation of released resources; direct inquiry versus harness-mediated inquiry. Compare against the existing factory and avoid introducing mandatory orchestration layers. These remain proposed investigations, not implemented capabilities.
