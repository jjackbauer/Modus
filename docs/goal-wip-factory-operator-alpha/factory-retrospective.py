"""Project native trials into the shared factory corpus. No model or candidate code runs here."""
import hashlib
import json
import os
import re
import sys
from pathlib import Path

SCOPE = "rust-desktop-v1"
LESSONS = ("shutdown", "dispatch", "validation", "build", "delivery")
HEX = re.compile("[0-9a-f]{64}")
SEED = Path(__file__).resolve().parents[2] / "WIP/Wip.Factory.Blackboard/Corpus/rust-desktop-v1.json"


def digest(value):
    return hashlib.sha256(value if isinstance(value, bytes) else value.encode()).hexdigest()


def read(path, default=None):
    try:
        if path.is_symlink() or path.stat().st_size > 4_000_000:
            return default
        return json.loads(path.read_bytes())
    except (OSError, ValueError):
        return default


def save(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, separators=(",", ":"), ensure_ascii=True), encoding="ascii")


def receipt(lesson, outcome, proof):
    if lesson not in LESSONS or outcome not in ("failed", "passed") or not isinstance(proof, str) or not HEX.fullmatch(proof):
        raise ValueError("invalid lesson")
    return dict(Scope=SCOPE, Lesson=lesson, Outcome=outcome, Evidence=proof)


def key(row):
    return digest("|".join(row[k] for k in ("Scope", "Lesson", "Outcome", "Evidence")))


def load_rows(source):
    for path in (source / SCOPE / "experience").glob("*.json"):
        raw = read(path)
        if not isinstance(raw, dict) or raw.get("Scope") != SCOPE:
            continue
        try:
            row = receipt(raw["Lesson"], raw["Outcome"], raw["Evidence"])
        except (KeyError, ValueError):
            continue
        if key(row) == path.stem:
            yield row


def write_rows(root, rows):
    for row in rows:
        save(root / SCOPE / "experience" / (key(row) + ".json"), row)


def restore(prior, root):
    write_rows(root, load_rows(prior))
    for example in read(SEED, []):
        for row in example["signals"]:
            write_rows(root, [receipt(*row)])
    print("Shared factory observations restored", len(list(load_rows(root))))


def number(value):
    return value if type(value) is int and 0 <= value < 10**12 else 0


def summarize(win, linux, run, attempt, sha, windows_status, linux_status):
    trial = read(win / "trial.json", {})
    delivery = read(win / "delivery.json", {})
    proof = read(linux / "linux-proof.json", {})
    bound = (trial.get("run"), trial.get("attempt"), trial.get("factory")) == (run, attempt, sha)
    contract = win / "contract.json"
    contract_hash = digest(contract.read_bytes()) if bound and contract.is_file() and contract.stat().st_size < 1048576 else None
    windows = (bound and windows_status == "success" and delivery.get("runId") == run
               and delivery.get("factorySha") == sha and delivery.get("attempt") == attempt
               and contract_hash and delivery.get("contractDigest") == "sha256:" + contract_hash
               and read(win / "result.json", {}).get("status") == "windows-release-verified")
    success = bool(windows and linux_status == "success" and proof.get("verifierRun") == run
                   and proof.get("verifierSha") == sha and proof.get("platform") == "linux"
                   and number(proof.get("cargoPassedTests")) and proof.get("scenarios") == [s["id"] for s in read(contract)["desktop"]]
                   and all(proof.get(k) and proof[k] == delivery.get(k) for k in
                           ("runId", "factorySha", "mergedSha", "mergedTreeSha", "contractDigest", "windowsBinarySha256")))
    sessions = trial.get("dispatch", []) if bound else []
    used = set()
    sessions_seen = {digest(s["SessionId"]["Value"]) for s in sessions if isinstance(s.get("SessionId"), dict)}
    for entry in (win / "lesson-use").glob("*.json"):
        use = read(entry, {})
        if use.get("session") in sessions_seen and use.get("Id") in LESSONS and HEX.fullmatch(str(use.get("Version"))):
            used.add((use["Id"], use["Version"]))
    rows, steps = [], []
    if bound:
        plan = read(contract, {}).get("desktop", [])
        for file in sorted(win.glob("implementation*-review-rejected.json")):
            reject = read(file, {})
            for check in reject.get("evidence", []):
                if check.get("kind") != 2 or check.get("outcome") != "failed" or check.get("subjectDigest") != "sha256:" + str(contract_hash):
                    continue
                detail = check.get("detail", "")
                if check.get("artifactDigest") != "sha256:" + digest(check["subjectDigest"] + "|" + detail + "|"):
                    continue
                match = re.search(r":cause=desktop-(observation-mismatch|close-timeout);scenario=(AC-\d{1,2});step=(\d{1,3});", detail)
                if not match:
                    continue
                kind, scenario, index = match.groups()
                sequence = next((s["steps"] for s in plan if s["id"] == scenario), [])
                if int(index) >= len(sequence):
                    continue
                label = "shutdown" if kind == "close-timeout" else "validation" if sequence[int(index)] == "see:Required" else "dispatch"
                steps.append([label, scenario, int(index)])
                # The live review hook owns these rows. Only backfill pre-hook runs.
                if not (win / "corpus" / SCOPE / "experience").is_dir():
                    rows.append([label, "failed", digest(file.read_bytes())])
        for log in (win / "windows").glob("factory-gui-*/driver.log"):
            if log.stat().st_size > 65536:
                continue
            trace = log.read_text(errors="replace")
            if "in close" in trace and "subprocess.TimeoutExpired:" in trace and "timed out after 8 seconds" in trace:
                rows.append(["shutdown", "failed", digest(log.read_bytes())])
    outcome = "passed" if success else "failed" if "failure" in (windows_status, linux_status) else "incomplete"
    if success:
        rows.append(["delivery", "passed", digest((linux / "linux-proof.json").read_bytes())])
    elif bound and windows and linux_status == "failure":
        rows.append(["delivery", "failed", digest(run + "|" + sha + "|linux|" + attempt)])
    retrylog = win / "remediation.jsonl"
    retries = sum(1 for line in retrylog.read_bytes().splitlines() if b'"allowed":true' in line) if bound and retrylog.is_file() else 0
    return dict(run=run, attempt=attempt, factory=sha, contract=contract_hash, outcome=outcome,
                windows=windows_status, linux=linux_status, bound=bound, retries=retries, dispatches=len(sessions),
                inputTokens=sum(number(s.get("InputTokens")) for s in sessions),
                outputTokens=sum(number(s.get("OutputTokens")) for s in sessions),
                used=sorted(used), failures=steps, signals=rows,
                recurring=sorted({s[0] for s in steps} & {k for k, _ in used}))


def finish(win, linux, dest):
    current = summarize(win, linux, os.environ["GITHUB_RUN_ID"], os.environ["GITHUB_RUN_ATTEMPT"],
                        os.environ["GITHUB_SHA"], os.environ["WINDOWS_RESULT"], os.environ["LINUX_RESULT"])
    write_rows(dest, load_rows(win / "corpus"))
    write_rows(dest, [receipt(*row) for row in current["signals"]])
    save(dest / "retrospective.json", current)
    print(json.dumps(current, indent=2))


if __name__ == "__main__":
    if sys.argv[1] == "restore":
        restore(*map(Path, sys.argv[2:]))
    elif sys.argv[1] == "finish":
        finish(*map(Path, sys.argv[2:]))
    else:
        raise SystemExit("unknown action")
