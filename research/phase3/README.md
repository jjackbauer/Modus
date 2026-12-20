# Local Rust web experiment

This research adapter shares the Modus host intake vocabulary. It has its own Linux event runner. It does not run the desktop production path, provision cloud resources, or silently map web requirements to ASP.NET scenarios. See [architecture](architecture.md) for the baseline, role decisions and diagrams.

## Entry points

1. On a clean Modus checkout use Python 3.12, Node 22, .NET 10, Docker and Dev Container CLI 0.80.0. Install PyNaCl 1.6.2 in an isolated Python environment for the relay tests. Run the following checks from the repository root.

       python3 -B -m unittest discover -s research/integrity
       python3 -B -m unittest discover -s research/phase2
       python3 -B -m unittest discover -s research/phase3
       dotnet test WIP/Wip.Factory.Host.Tests --filter FullyQualifiedName~WebIntakeTests

2. Reproduce the independent counter qualification using the two image builds and Python invocation in [phase3-web.yml](../../.github/workflows/phase3-web.yml). Start in a disposable Linux checkout with no credentials and no existing observations directory. Two independent network namespaces run on loopback. The browser lives in a sibling container without the source or data volume. Only the trusted CLI manages Docker. The source is read-only from each worker. Each test data volume has a unique name and owner label. Preserve the observations before disposing of the worker. Readiness is deadline-bound. Locking the two base image references by manifest remains open for this disposable fixture.
3. Inspect a structured, externally pinned package with the command below. It checks the ordered digest over goal, work, cases, inventory and acceptance. A successful parse cannot authorize a build. The research service independently parses the exact same data. The experimental web executor is separate from the default prose workflow.

       dotnet run --project WIP/Wip.Factory.Host -- factory web-plan INPUT_DIR EXPECTED_SHA256

4. The external controller verifies detached C01/C02 evidence and controls dispatch. The checked-in proof identity refers to a specific trial. It is a supervised trust anchor, not a receipt signature. Never expose the private input, plaintext output, endpoint secret, user secrets or evaluator in a public checkout. A fresh ephemeral relay dispatch requires the designated owner and exact branch. Only ciphertext, public keys and timing metadata are intended for publication. The private client is delivered separately. An operator must check repository, actor, immutable workflow revision, run ID and run attempt before sealing the request. Never reuse a private key. Client and runner use the authenticated Box API. Worker inputs are data and cannot select a Python entry point, shell, endpoint or raw executable.
5. The implementation proposes inert files through a framed format. The private materializer checks the role, ledger, model artifact and tree identity. It can stage a rejected diagnostic snapshot. Running an arbitrary candidate launcher on the host remains forbidden. The diagnostic worker exports only a pinned Git tree, prepares the pinned toolchain and registry dependencies, then runs tests as a non-root user without network. A generated lockfile from this check is evidence only until recorded as a factory change. A green diagnostic cannot stand in for the actual product lifecycle or independent review.

## Budget and decisions

Each job admits at most 14 model calls, 1 USD in conservative inference reservations, 1,000 seconds for starting new calls and a 40 minute runner timeout including the 12 minute handshake window. The external controller limits aggregate spending across jobs and preserves unresolved reservations. A lost job must be treated as fully reserved until reconciled. Reports use metered tokens multiplied by low and high tariffs. No invoice is available. The untrusted candidate sees no model credentials.

A design requires independent affirmative votes from the strategic, tactical and review roles on the same digest. A new review cannot resolve a contradiction in an unchanged contract. The amendment path retains vetoes. Each model response receives its own event. Economic sessions are one text request each. A successful session can still result in a veto. Do not compare these counts directly to multi-request desktop tool sessions.

## Authority limits

The controller still chooses the next event, pins artifacts, checks actual runtime evidence, limits total spend and stages Git objects. It never supplies implementation code. This remains a supervised experiment in autonomous generation. A future controller needs authenticated dispatch history and independent receipts for every accepted prerequisite. The generic comparison and stagnation utilities are tested in isolation. No live promotion, automatic rollback, scheduled learning or context-size benefit has been established. Credentials, authenticated holdouts, business data and product findings stay private.

## Narrow corrections and Cargo provenance

The opt-in exactEdits correction type uses original, unique, non-overlapping line ranges in existing files. The model supplies the old and new blocks. The worker and private materializer replay them independently. A conflict leaves no candidate. Broad changes and test-only work use full files. Neither mode grants delivery.

For a controlled Cargo resolution, pin the expected private workflow, run, attempt, original candidate digest, archive identity and the digest from the trusted preparation step. Run lock_event.py on the metadata, inert tree and downloaded archive as specified by its stage arguments. The only output files are the exact Cargo-produced bytes and a provenance event. A downstream controller can create a single-file tree delta over that exact candidate and must record the resulting tree before admitting any subsequent changes. A lock is a preparation result only. On subsequent diagnostics fetch must be locked, and the checked-in bytes must match the offline worker. Renew dependencies only in a separate explicit resolution event. Source review, compilation, execution and acceptance remain independent.

## Private request size

Keep the complete implementation request and immutable evidence outside the relay. For a longer recovery sequence, the operator can call project_history.py ORIGINAL NEW. Only old diagnostic bodies are replaced with their digests and the fields needed by the stagnation check. The latest diagnosis, source files, role context and contract are unchanged. Never replace the historical baseline with the projection. Regenerate it for each dispatch. A smaller transfer need not lower language model token usage. Revalidate the role input before use if the producer begins reading additional history.

### Large private requests

Use the same relay revision for the client and the worker. Starting at 512,000 bytes, the client can compress a complete JSON request inside the authenticated transport. The worker authenticates the message before decompressing it, checks the stream terminator and enforces a 2,000,000-byte expanded limit including identity fields. The 960,000-byte outer cap and the provider context and spend checks still apply. A compact request can exceed the provider limit. Use an offline round trip before dispatch. Small requests and responses retain their original encoding. The public envelope length still reveals size information about the input, now including how well it compresses. Keep credentials, evaluator data and any unrelated private records out of the payload. Do not combine untrusted interactive input with secrets. Compression does not reduce inference token usage or authorize a new dispatch.

### Reducing a final dispatch reservation

The external controller can set an integer `dispatchCents` from 1 through 100 in the sealed request. Omission retains the original one dollar ceiling. Use at most the whole cents remaining under the cumulative authorization after upper estimates and unresolved charges. The ledger binds the exact ceiling. Reconciliation must compare the ledger policy with the authorized request and preserve the cap on replay. Reserve the whole amount until the run is reconciled. Per-call reservation arithmetic, model, retry bounds and acceptance checks remain unchanged.
