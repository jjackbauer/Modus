# Reproduction

For the original factory, check out 472459951363baaa003f78dfe3e1c30edeecccaa. For these tools, check out this research branch and pin the revision in the experiment report. Do not push a trigger file just to inspect results. Live production uses provider credentials and costs money. Use isolated disposable machines without secrets for any candidate binary or Cargo build.

## Local offline checks

From repository root with Python 3.12 and Node installed, run

```sh
python3 -m unittest discover -s research/integrity
python3 -I docs/goal-wip-factory-operator-alpha/test_factory_retrospective.py
python3 -I docs/goal-wip-factory-operator-alpha/linux-native-verify-negative.py
node docs/goal-wip-factory-operator-alpha/rust-todo-remediation.test.cjs
node docs/goal-wip-factory-operator-alpha/rust-todo-operator-decision.test.cjs
python3 research/integrity/dashboard.py Modus-integrity.html research/integrity/pilots/*.json
```

The baseline ledger is a chain of canonical JSON envelopes. Verify the last digest against c2885a7baeb24541c5b06c858c9e209d81800603b553bce60ed66ff071d9a78c from the original research commit fa3fcd8. The dashboard runs offline, exports JSON and links to GitHub. Pilot receipts live separately. No experiment rewrites the historical verdicts.

For re-extraction use the factory-shared-corpus-1 artifact of run 50426756911. Under rust-desktop-v1/metrics, select the contract in protocol.md. For each matching run save operator-ui-probe-evidence as trials/RUN.json.zip and its root trial.json as trials/RUN.json. When present save visual-release-evidence/telemetry/session-traces.jsonl as trials/RUN.vision. Check the artifact SHA-256 against GitHub before processing each ZIP. Use the original audit for duration only. Run history.py with metrics directory, trials directory, audit HTML and a new output path. Run designs.py with the trials directory for hash-checked reviewer evidence. No raw prompts, OAuth data or model credentials are needed.

For pilot.py use operator.zip, corpus.zip, optional vision.zip and native.zip in a separate directory per run. Supply times.json containing [job name, first timestamp, last timestamp] arrays in actual sequential job order from workflow logs. For a separate negative assessment include faults.json from the tested binary. Absolute wall-clock span starts at the first log line, not the original enqueue time. Deduplicated sessions are scoped per run. Tool calls refer to observed results, invocation counters to execution boundaries, and request counters to model interface calls, not invisible HTTP retries.

## Product tests

The GitHub workflows integrity-replay.yml, windows-replay.yml and tsv-check.yml pin historical run IDs. They require unexpired artifacts. For the downloaded Daymark archive verify SHA256SUMS, then clone source/delivered.bundle on main. The archived Linux executable can be replayed with daymark.py BINARY faults.json in the same disposable X11 setup as the replay workflow. A rejected product exits nonzero after emitting a receipt. The Windows verifier expects the original operator delivery tree. The archived executable must not be pointed at a real profile. The tests create disposable profiles.

The mutation runner works only on a disposable checkout of f3b9546. Run it once on the original, preserve the output, then apply control.py from the research checkout and run it again. The control archives the library outside the build. Its new tests exercise rollback and read failures. It does not recreate all six old library tests. It is neither agent production nor a distribution build. A stale temporary file is a limited simulation of an interrupted replacement. It does not prove crash safety or directory fsync semantics. The visual oracle uses Pillow and the matching approved.json and qa-*.png files. Use the frozen and research versions of design_review.py separately with visual.py.

## Benchmark boundaries

The repeatability and defect studies use the actual Git bundles. The maintenance adapter tests a schema-2 envelope with retained IDs and default tags, idempotence and invalid-input preservation. The novel-domain adapter specifies error counts by event-time minute and service, ordered by minute, count descending and name ascending. The legacy migration preserves warn/error counts and corrects a missing final line. Public controls exercise the oracles only. No log task is routed to the Daymark producer. Production receives only the specification and agreed starting code. For held-out measurements generate the seed on a separate evaluation machine, publish its commitment before execution, and withhold the seed and evaluator until all outputs are sealed. The included calibration seeds are spent.

The Windows host isolation tests require supported job controls. The Linux runner executes cross-platform runtime and dispatcher tests. The original research CI tried the Windows isolation tests on Linux and failed closed. Current CI runs those tests on Windows without changing the assertions.

## Study 01 pilot supplement

Use the exact three pilot JSON files for the anchored dashboard. Run the projection on raw evidence to reconstruct metering, then retain the A-specific design, source and preflight fields from trial.json, result.json and the visual review. Record upstream cost as the sum of the first five design and reviewer session estimates from 50433461327. Generate new study anchors independently. Appending a pilot to this frozen set fails validation.

For the research ZIP, use sources/archived-f3b9546.bundle instead of the original archive's source/delivered.bundle. The selected supervised builds were produced from the intervention bundle plus rollback.patch. Verify the resulting tree against control-tree.txt. The release and supervised artifacts have different evidence identities. The program's Windows replacement counterexample is a separate probe of the rejected A candidate. Extract sources/single-rejected-1785762.tar into a fresh directory and run replace_probe.py with src/store.rs on a disposable Windows runner with rustc, tree-sitter 0.25.2 and tree-sitter-rust 0.24.0. The diagnostic uses the known hash-pinned source only. Never run it on arbitrary input.

The original GitHub artifacts may expire. The research ZIP includes the four product histories, A source snapshot, main decision receipts and native supervised captures. It does not contain all raw provider logs, downloaded dependencies, historical screenshots or the full factory checkout. Retain the factory Git revision and dashboard export alongside it.
