# ADR 01 · Verify the actual production path

Status: research branch only. Supersedes no existing approval requirement.

## Failure and alternatives

The 4724599 Linux verifier summed all positive Cargo harness results. It also required the exact merged tree, a native executable, design-bound frames, pointer actions and independent visual review. A positive test count alone never proved which target supplied it. The six keyboard scenarios included successful restarts but no unsuccessful writes. A different test runner would miss the same counterexample without an oracle for durable state.

The frozen application has three executable-target tests and six library tests. The binary imports daymark, not the library. The library permits an empty priority, matches substrings and persists a different representation. The binary requires high or low and compares entire project names. A separate problem survived even when a subsequent product had only one implementation. On read failure the executable accepted new edits over empty state. On write failure its already mutated state remained live. The view claimed success unconditionally.

## Decision

Retain independent production, architectural review, native scenarios, four design votes, QA and visual judgments. Add target-specific tests and a compiled-source inventory to the specialist Rust verifier. Bind the tree, contract, binary and adapter to a machine-readable fault receipt. Apply the same independent checks to both controls. Never substitute an in-memory store for the executable's storage during a native fault test.

The current specialist asset requires a single binary root, inline tests or separate integration tests and the historical JSON array format. This is an explicit compatibility choice. It narrows accepted architectures and may reject useful libraries, test-only modules or a different valid persistence layout. A future multi-target adapter needs a verified dependency edge and independent behavior coverage. Compilation dependencies cannot establish live business-logic execution. Inline test-only substitutes remain possible.

The abstract evidence policy consumes evaluator-owned capabilities and requires complete per-scenario results. It has no tool execution rights. The Daymark adapter supplies the actual path and wire format. A schema-free TSV adapter was used only to investigate the new frozen output. Classification of unsupported input there means invalid columns. Neither pilot establishes a general schema migration strategy.

```mermaid
flowchart TD
    O["Operator contract"] --> D["Designer and four reviewers"]
    D -->|Approved tokens| V["Pinned view"]
    D -->|Mandatory veto| D
    V --> I["Implementation worktree"]
    I --> C["Locked build and review"]
    C -->|Bound finding| I
    C --> M["Merge and Windows QA"]
    M --> W["Windows fault checks"]
    W --> L["Linux rebuild of merged tree"]
    W -->|Failure| B["Blocked release"]
    L --> T["Cargo binary and dependency inventory"]
    T --> F["Fault injection and restart"]
    F --> G["Native scenarios and pointer checks"]
    G --> Q["Independent visual review"]
    Q --> R["Workflow result"]
    F -->|Failure| B["Blocked release"]
    B --> E["Experiment ledger"]
    R --> E
    E --> A["Independent assessment"]
```

Native storage failures currently block release after merge. They do not automatically authorize a new pre-merge edit. Windows intermediate artifacts can still exist. Do not distribute an artifact based only on an operator job or a green retrospective.

## Limitations and security

Production tools remain confined to the candidate repository. Design files remain content pinned. Model credentials are not passed to Linux verification. The native product and the local driver still share an OS identity inside a disposable runner. Hash checking detects accidental drift and does not withstand an actively hostile process with write access to the evaluator. A separate read-only mount, process identity and externally stored signed verdict are outstanding. Never ingest arbitrary corpus instructions. The ledger chain requires an independently retained anchor and is not WORM storage.

## ADR 02 · Separate build hygiene from QA judgment

Run 50435597930 produced a clean tracked diff and an untracked target directory. Excluding it from staging never changed the later porcelain status. For a pre-created empty Rust tree only, create a root /target/ ignore rule with exclusive creation when absent. Preserve existing policy files. Keep the clean-worktree precondition and independent payload check intact. A future workflow should distinguish precondition failure from negative visual judgment in its user-facing reason.

## ADR 03 · Inspect platform branches and retain negative results

Run 50437250026 demonstrated that Linux execution alone cannot cover Windows replacement semantics. Treat a same-function remove_file followed by rename to an identical destination expression as a blocking review finding. This syntax check can overflag mutually exclusive branches and miss aliases or helper calls. Retain fault testing and mutation-sensitive witnesses. No matching rollback pattern means unmeasured behavior. Automatic acceptance based on that outcome alone is disallowed.

```mermaid
flowchart TD
    S["Sealed candidate and receipts"] --> P["Production workflow outcome"]
    S --> F["Native fault and restart checks"]
    S --> M["Disposable mutation copy"]
    S --> H["Platform-specific source review"]
    P --> E["Experimental ledger"]
    F --> E
    M --> E
    H --> E
    E --> C["Compare qualified attempts"]
    C --> L["Offline lesson replay"]
    L --> R["Independent promotion review required"]
```
