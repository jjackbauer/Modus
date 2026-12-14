# Reflexive Factory — reconsolidated engineering plan

Baseline for this branch: d35bff73, with historical 280 cases / 79 of 80 named requirements. Original blind pair failed and is spent; the known-input rerun cannot close independent PA-01/02.

## Executed increments (source changes; build/test not yet measured)
1. Unconditional mandatory gates; immutable evidence references and profile identity/digest checks.
2. Profile registry: reuse existing cross-process lock, atomic same-directory writes, one profile per definition version, idempotent promotion preserving rollback target.
3. Remove unsupported confidence intervals derived from aggregate latency. Aggregate comparisons are descriptive only. Preserve the named test but report unavailable intervals honestly.
4. Introduce bounded matched-case lifecycle evaluation with independently specified case IDs, observed delivery, assurance and successor costs; require all hard gates and no per-case resource regression. Human minutes and USD compute costs remain distinct. No statistical generalization.
5. Trusted evaluator activation binds exact incumbent/candidate content digests and current pointer under the registry lock, and persists evaluation evidence. Legacy raw administrative promotion remains intentionally available for bootstrap/explicit authority; this increment does not prove that all runtime access paths enforce this trust boundary. D6 is explicitly synthetic.

## Remaining engineering
- Run .NET 10 build, full factory regressions, named-test traceability and original failure matrix. Review existing consumers of the changed descriptive aggregate API.
- Verify evaluator ownership of frozen protocol, actual evidence provenance, authorization of raw administrative APIs, and evidence-bound promotion recovery. Current evaluator consumes trusted observations; it does not generate or authenticate measurements. No real successor experiment yet.
- Introduce authorized nonproduction and requirement revision only after tracing existing work-state invariants; preserve all acceptance obligations. Evaluate a genuine no-production case.
- Investigate persistent hypotheses, telemetry cross-process integrity, controlled retirement, and capacity allocation. Do not create new agent runtime or mandatory stage absent evidence.
- Perform matched live-model lifecycle, successor, and harness-subtraction trials; use separate evidence from the synthetic D6 fixture.
- Freeze a new candidate and obtain a genuinely unseen evaluator-owned pair for PA-01/02; no relabeling spent tasks.

All new tests are authored, not executed in this environment. No independent acceptance or measured performance claim.
