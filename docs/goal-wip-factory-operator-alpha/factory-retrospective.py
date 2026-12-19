"""Project native trials into the shared factory corpus. No model or candidate code runs here."""
import hashlib
import json
import os
import re
import sys
from pathlib import Path

SCOPE = "rust-desktop-v1"
LESSONS = ("edit", "layout", "startup", "shutdown", "dispatch", "validation", "build", "delivery")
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


def case_key(case):
    fields = ["Contract", "Lesson", "Scenario", "Step", "Cause", "Evidence", "Result"]
    if set(fields) != set(case) or not HEX.fullmatch(str(case["Contract"])) or not HEX.fullmatch(str(case["Evidence"])):
        return None
    if (case["Lesson"] not in ("dispatch", "shutdown", "validation", "layout", "edit")
            or not re.fullmatch(r"AC-[1-9][0-9]?", str(case["Scenario"]))
            or type(case["Step"]) != int or not 0 <= case["Step"] <= 127
            or case["Cause"] not in ("close-timeout", "observation-mismatch")
            or (case["Cause"] == "close-timeout") != (case["Lesson"] == "shutdown")
            or case["Result"] not in ("failed", "recovered", "unresolved")):
        return None
    return digest("|".join(str(case[k]) for k in fields))


def write_cases(root, cases):
    for case in cases:
        identity = case_key(case)
        if identity:
            save(root / SCOPE / "scripts" / (identity + ".json"), case)


def load_cases(root):
    for path in (root / SCOPE / "scripts").glob("*.json"):
        case = read(path)
        if isinstance(case, dict) and case_key(case) == path.stem:
            yield case


def restore(prior, root):
    examples = read(SEED, [])
    # Preserve raw evidence in its original run. The reviewed correction supersedes
    # only these exact observations in the next materialized view.
    replaced = {item[k] for e in examples for item in e.get("reclassifications", []) for k in ("file", "review")}
    write_rows(root, (r for r in load_rows(prior) if r["Evidence"] not in replaced))
    copy_metrics(prior, root)
    write_cases(root, (c for c in load_cases(prior) if c["Evidence"] not in replaced))
    for example in examples:
        write_cases(root, example.get("cases", []))
        for row in example["signals"]:
            write_rows(root, [receipt(*row)])
    print("Shared factory observations restored", len(list(load_rows(root))))


def number(value):
    return value if type(value) is int and 0 <= value < 10**12 else 0


def vision_bound(folder, delivery, proof):
    for phase, binary in (("release",delivery.get("windowsBinarySha256")),("linux",proof.get("binarySha256"))):
        record = read(folder / (phase+".json"), {})
        result = record.get("verdict", {})
        if not (all(record.get(k) and record[k] == delivery.get(k) for k in ("runId","factorySha","mergedSha"))
                and result.get("Phase")==phase and result.get("Passed") is True and len(result.get("Images",{}))==9
                and result.get("Design")==delivery.get("designDigest") and result.get("Binary")==binary
                and result.get("Head")==delivery.get("reviewedSha") and result.get("Contract")==delivery.get("contractDigest")):
            return False
    return True


def summarize(win, linux, run, attempt, sha, windows_status, linux_status, vision_status="skipped"):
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
    vision = win.parent / "visual-release-evidence"
    success = bool(windows and vision_status=="success" and vision_bound(vision,delivery,proof) and linux_status == "success" and proof.get("verifierRun") == run
                   and proof.get("verifierSha") == sha and proof.get("platform") == "linux"
                   and number(proof.get("cargoPassedTests")) and proof.get("scenarios") == [s["id"] for s in read(contract)["desktop"]]
                   and all(proof.get(k) and proof[k] == delivery.get(k) for k in
                           ("runId", "factorySha", "mergedSha", "mergedTreeSha", "contractDigest", "windowsBinarySha256")))
    sessions = trial.get("dispatch", []) if bound else []
    trace = vision / "telemetry" / "session-traces.jsonl"
    if bound and windows and vision_status in ("success","failure") and trace.is_file() and not trace.is_symlink() and trace.stat().st_size < 1000000:
        for line in trace.read_bytes().splitlines():
            if line.strip():
                session=json.loads(line)
                if (session.get("AgentDefinitionId",{}).get("Value")=="factory.delivery-qa"
                        and session.get("WorkItemId",{}).get("Value")==delivery.get("workItemId")
                        and session.get("SessionId",{}).get("Value")
                        and all(s.get("SessionId")!=session["SessionId"] for s in sessions)):
                    sessions.append(session)
    used, applied, methods = set(), set(), set()
    sessions_seen = {digest(s["SessionId"]["Value"]) for s in sessions if isinstance(s.get("SessionId"), dict)}
    for entry in (win / "lesson-use").glob("*.json"):
        use = read(entry, {})
        if use.get("session") in sessions_seen and use.get("Id") in LESSONS and HEX.fullmatch(str(use.get("Version"))):
            used.add((use["Id"], use["Version"]))
            if HEX.fullmatch(str(use.get("method"))):
                methods.add((use["Id"], use["method"]))
            applied.update(s for s in use.get("scripts", []) if isinstance(s, str) and HEX.fullmatch(s))
    rows, steps, cases = [], [], []
    if bound:
        plan = read(contract, {}).get("desktop", [])
        for file in sorted(win.glob("implementation*-review-rejected.json")):
            reject = read(file, {})
            for check in reject.get("evidence", []):
                if check.get("kind") != 2 or check.get("outcome") != "failed" or check.get("subjectDigest") != "sha256:" + str(contract_hash):
                    continue
                if (not re.fullmatch("[a-f0-9]{40}", str(reject.get("headSha"))) or reject["headSha"] != check.get("reviewedSha")
                        or not re.fullmatch("sha256:[0-9a-f]{64}", str(reject.get("evidenceDigest")))):
                    continue
                detail = check.get("detail", "")
                if check.get("artifactDigest") != "sha256:" + digest(check["subjectDigest"] + "|" + detail + "|"):
                    continue
                if ";cause=windows-access-violation;" in detail or ";cause=windows-startup-stack-overflow;" in detail:
                    if not (win / "corpus" / SCOPE / "experience").is_dir():
                        rows.append(["startup", "failed", digest(file.read_bytes())])
                    steps.append(["startup", "launch", 0])
                    continue
                match = re.search(r":cause=desktop-(observation-mismatch|close-timeout);scenario=(AC-\d{1,2});step=(\d{1,3});", detail)
                if not match:
                    continue
                kind, scenario, index = match.groups()
                sequence = next((s["steps"] for s in plan if s["id"] == scenario), [])
                if int(index) >= len(sequence):
                    continue
                label = "shutdown" if kind == "close-timeout" else "validation" if sequence[int(index)] == "see:Required" else "dispatch"
                if label == "dispatch" and "title was recognized BEFORE Enter" in str((reject.get("desktopRepair") or {}).get("transition", "")):
                    label = "layout"
                if label == "dispatch" and "previously matched unchanged fields" in str((reject.get("desktopRepair") or {}).get("transition", "")):
                    label = "edit"
                steps.append([label, scenario, int(index)])
                identity = digest("review|" + reject["headSha"] + "|" + reject["evidenceDigest"])
                cases.append(dict(Contract=contract_hash, Lesson=label, Scenario=scenario, Step=int(index),
                                  Cause=kind, Evidence=identity, Result="recovered" if success else "unresolved"))
                # The live review hook owns these rows. Only backfill pre-hook runs.
                if not (win / "corpus" / SCOPE / "experience").is_dir():
                    rows.append([label, "failed", digest(file.read_bytes())])
        for log in (win / "windows").glob("factory-gui-*/driver.log"):
            if log.stat().st_size > 65536:
                continue
            trace = log.read_text(errors="replace")
            if "in close" in trace and "subprocess.TimeoutExpired:" in trace and "timed out after 8 seconds" in trace:
                evidence = digest(log.read_bytes())
                rows.append(["shutdown", "failed", evidence])
                # Backfill the historic pre-marker driver only at an observed restart boundary.
                for pos, scenario in enumerate(plan[:-1]):
                    i = len(scenario["steps"]) - 1
                    prefix = log.parent / (scenario["id"] + "-" + str(i))
                    following = plan[pos+1]
                    if (following["steps"][0] == "restart" and prefix.with_suffix(".png").is_file()
                            and prefix.with_suffix(".txt").is_file() and not any(log.parent.glob(following["id"] + "-*.png"))):
                        steps.append(["shutdown", scenario["id"], i])
                        cases.append(dict(Contract=contract_hash, Lesson="shutdown", Scenario=scenario["id"], Step=i,
                                          Cause="close-timeout", Evidence=evidence, Result="failed"))
    outcome = "passed" if success else "failed" if "failure" in (windows_status, linux_status, vision_status) else "incomplete"
    if outcome == "failed" and cases:
        # A later failure does not prove an earlier transition remained broken.
        # Label only the last rejected revision if it ended the run.
        final = read(win / "result.json", {}).get("error", "")
        for file in win.glob("implementation*-review-rejected.json"):
            sha_rejected = read(file, {}).get("headSha")
            if re.fullmatch("[a-f0-9]{40}", str(sha_rejected)) and "Review rejected " + sha_rejected in final:
                for case in cases:
                    if case["Evidence"] == digest("review|" + sha_rejected + "|" + read(file)["evidenceDigest"]):
                        case["Result"] = "failed"
    if success:
        rows.append(["delivery", "passed", digest((linux / "linux-proof.json").read_bytes())])
        for phase in ("release","linux"):
            rows.append(["layout","passed",digest((vision / (phase+".json")).read_bytes())])
    elif bound and vision_status=="failure":
        rows.append(["delivery","failed",digest(run+"|"+sha+"|vision|"+attempt)])
    elif bound and windows and linux_status == "failure":
        rows.append(["delivery", "failed", digest(run + "|" + sha + "|linux|" + attempt)])
    if bound:
        # Never promote free-form image content, only bounded outcome and receipt digest.
        for file in [*win.glob("qa-review-*.json"),*vision.glob("*.json")]:
            report=read(file,{})
            verdict=report.get("vision",report.get("verdict",{}))
            if verdict.get("Passed") is False and verdict.get("Contract")=="sha256:"+str(contract_hash):
                rows.append(["layout","failed",digest(file.read_bytes())])
    retrylog = win / "remediation.jsonl"
    retries = sum(1 for line in retrylog.read_bytes().splitlines() if b'"allowed":true' in line) if bound and retrylog.is_file() else 0
    import runpy
    ledger = runpy.run_path(str(Path(__file__).resolve().parents[2] / "research/integrity/ledger.py"))
    accounting = ledger["measure"](trial, sessions) if bound else None
    return dict(run=run, attempt=attempt, factory=sha, contract=contract_hash, outcome=outcome,
                accounting=accounting, product=delivery.get("mergedSha") if windows else None,
                windows=windows_status, linux=linux_status, vision=vision_status, bound=bound, retries=retries, dispatches=len(sessions),
                inputTokens=sum(number(s.get("InputTokens")) for s in sessions),
                outputTokens=sum(number(s.get("OutputTokens")) for s in sessions),
                used=sorted(used), methods=sorted(methods), failures=steps, signals=rows, cases=cases, applied=sorted(applied),
                recurring=sorted({s[0] for s in steps} & {k for k, _ in used}))


def metric_row(row):
    if not isinstance(row, dict) or row.get("outcome") not in ("passed", "failed", "incomplete"):
        return None
    if not all(isinstance(row.get(k), str) and re.fullmatch(pattern, row[k]) for k, pattern in
               [("run", "[0-9]{1,24}"), ("attempt", "[0-9]{1,5}"), ("factory", "[0-9a-f]{40}"), ("contract", "[0-9a-f]{64}")]):
        return None
    safe = {k: row[k] for k in ("run", "attempt", "factory", "contract", "outcome")}
    safe.update({k: number(row.get(k)) for k in ("inputTokens", "outputTokens", "dispatches", "retries")})
    return safe


def copy_metrics(source, dest):
    rows = {}
    for path in (source / SCOPE / "metrics").glob("*.json"):
        row = metric_row(read(path))
        if row:
            rows[(row["run"], row["attempt"])] = row
    for example in read(SEED, []):
        row = metric_row(example)
        if row:
            rows[(row["run"], row["attempt"])] = row
    for (run, attempt), row in rows.items():
        save(dest / SCOPE / "metrics" / (run + "-" + attempt + ".json"), row)
    return list(rows.values())


def finish(win, linux, dest):
    current = summarize(win, linux, os.environ["GITHUB_RUN_ID"], os.environ["GITHUB_RUN_ATTEMPT"],
                        os.environ["GITHUB_SHA"], os.environ["WINDOWS_RESULT"], os.environ["LINUX_RESULT"], os.environ["VISION_RESULT"])
    write_rows(dest, load_rows(win / "corpus"))
    write_rows(dest, [receipt(*row) for row in current["signals"]])
    fresh = {c["Evidence"] for c in current["cases"]}
    write_cases(dest, (c for c in load_cases(win / "corpus") if c["Evidence"] not in fresh))
    write_cases(dest, current["cases"])
    previous = copy_metrics(win / "corpus", dest)
    row = metric_row(current)
    if row:
        save(dest / SCOPE / "metrics" / (row["run"] + "-" + row["attempt"] + ".json"), row)
        baseline = max((r for r in previous if r["contract"] == row["contract"] and r["outcome"] == "passed"
                        and int(r["run"]) < int(row["run"])), key=lambda r: int(r["run"]), default=None)
        if baseline and row["outcome"] == "passed":
            current["previousSuccess"] = baseline["run"]
            current["observedChange"] = {k: row[k] - baseline[k] for k in ("inputTokens", "outputTokens", "retries")}
    catalog = read(SEED.with_name("rust-desktop-lessons.json"))
    for name, entry in catalog.items():
        if name not in LESSONS:
            raise ValueError("unknown capability")
        save(dest / SCOPE / "skills" / (name + ".json"), dict(skill=entry["Skill"], script=entry["Script"]))
        save(dest / SCOPE / "rules" / (name + ".json"), dict(rule=entry["Rule"], escalation=entry["Escalation"]))
    save(dest / "retrospective.json", current)
    print(json.dumps(current, indent=2))


if __name__ == "__main__":
    if sys.argv[1] == "restore":
        restore(*map(Path, sys.argv[2:]))
    elif sys.argv[1] == "finish":
        finish(*map(Path, sys.argv[2:]))
    else:
        raise SystemExit("unknown action")
