"""Independent native Linux acceptance of the exact Windows-approved merged source.
No provider credentials; no product edits or simulated driver outcomes.
"""
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import runpy
import subprocess
import sys

def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()

def require(condition, message):
    if not condition:
        raise AssertionError(message)

def run(args, cwd=None, log=None, timeout=600):
    result = subprocess.run(args, cwd=cwd, capture_output=True, timeout=timeout)
    if log:
        log.write_bytes(result.stdout + b"\n" + result.stderr)
    if result.returncode != 0:
        raise RuntimeError(f"{args[0]} exit {result.returncode}: see evidence log")
    return result.stdout.decode("utf-8", errors="strict")

def report_failure(frames, plan):
    # Only fixed categories and indices from the frozen plan may reach the log.
    trace = (frames / "driver.log").read_bytes()[-4096:]
    causes = ("desktop-observation-mismatch", "candidate-window-not-focused",
              "desktop-process-exited", "abnormal-window-close", "TimeoutExpired",
              "FileNotFoundError", "CalledProcessError", "ImportError", "OSError")
    cause = next((item for item in causes if item.encode() in trace), "other")
    print("Linux desktop failure", cause, flush=True)
    for ordinal, scenario in enumerate(plan, 1):
        steps = scenario["steps"]
        for index, step in enumerate(steps):
            if not step.startswith(("see:", "absent:")):
                continue
            if index + 1 < len(steps) and steps[index + 1].startswith(("see:", "absent:")):
                continue
            path = frames / f"AC-{ordinal}-{index}.txt"
            if not path.is_file() or path.is_symlink() or path.stat().st_size > 65536:
                print("First missing observation", ordinal, index, flush=True)
                return
            text = path.read_text(encoding="utf-8").casefold()
            first = index
            while first and steps[first - 1].startswith(("see:", "absent:")):
                first -= 1
            for i in range(first, index + 1):
                op, value = steps[i].split(":", 1)
                if not text or (value.casefold() in text) != (op == "see"):
                    print("Unmatched observation", ordinal, i, "group", index, flush=True)
                    return

def main():
    require(sys.platform == "linux", "native Linux runner required")
    incoming = Path(sys.argv[1]).resolve()
    out = Path(sys.argv[2]).resolve()
    out.mkdir(parents=True, exist_ok=True)
    delivered = json.loads((incoming / "delivery.json").read_text(encoding="utf-8"))
    bundle = incoming / "delivered.bundle"
    contract = incoming / "contract.json"
    replay = os.environ.get("MODUS_REAUDIT_SHA256")
    if replay:
        require(digest(incoming / "delivery.json")==replay, "unbound supplemental delivery")
    else:
        require(delivered["factorySha"] == os.environ["GITHUB_SHA"], "Factory revision mismatch")
        require(delivered["runId"] == os.environ["GITHUB_RUN_ID"], "trial identity mismatch")
    require(delivered["bundleSha256"] == digest(bundle), "source bundle mismatch")
    require(delivered["contractDigest"] == "sha256:" + digest(contract), "contract digest mismatch")
    plan = json.loads(contract.read_text(encoding="utf-8"))["desktop"]
    require([s["id"] for s in plan] == [f"AC-{i}" for i in range(1, 7)], "six frozen scenario identities required")
    windows_name = delivered["windowsBinary"]
    require(isinstance(windows_name, str) and re.fullmatch(r"[A-Za-z0-9_-]+\.exe", windows_name, re.IGNORECASE),
            "invalid Windows executable identity")
    windows = incoming / "native-executable" / "windows" / windows_name
    require(windows.is_file() and not windows.is_symlink(), "Windows executable not retained")
    require(windows.read_bytes()[:2] == b"MZ" and digest(windows) == delivered["windowsBinarySha256"],
            "Windows executable hash mismatch")
    evidence = delivered["windowsEvidence"]
    require(re.fullmatch(r"factory-gui-[a-zA-Z0-9.]+",evidence), "invalid Windows evidence")
    folder = incoming / "windows" / evidence
    binding = json.loads((folder/"approved.json").read_bytes())
    system = json.loads((incoming/"design-system.json").read_bytes())
    visual = json.loads((folder/"visual.json").read_bytes())
    qa = json.loads((incoming/"delivery-qa.json").read_bytes())
    vision = qa["vision"]
    require(digest(incoming/"delivery-qa.json")==delivered["qaDigest"] and vision["Passed"] is True
            and vision["Phase"]=="delivery" and vision["Design"]==binding["Digest"]
            and vision["Head"]==binding["Head"] and vision["Contract"]==binding["Contract"]
            and vision["Binary"]==qa["VisualEvidence"]["binary"] and len(vision["Images"])==9
            and all(qa["VisualEvidence"]["captures"]["qa-"+s+".png"]==v for s,v in vision["Images"].items()),
            "unbound or rejected multimodal review")
    require(binding["Digest"] == "sha256:"+hashlib.sha256(binding["Design"].encode()).hexdigest()
            == delivered["designDigest"] == system["designDigest"] == visual["design"] == qa["Digest"],
            "Windows design approval mismatch")
    require(binding["Head"] == delivered["reviewedSha"] == qa["head"] == visual["head"] and qa["decision"]=="pass"
            and binding["Contract"] == delivered["contractDigest"] == visual["contract"]
            and visual["binary"] == delivered["windowsBinarySha256"] and visual["passed"] and visual["pointer"]
            and digest(folder/"visual.json")==delivered["visualDigest"], "Windows QA binding mismatch")
    repo = out / "candidate"
    run(["git", "clone", "--no-local", "--single-branch", "--branch", "main", str(bundle), str(repo)])
    commit = run(["git", "rev-parse", "HEAD"], repo).strip()
    tree = run(["git", "rev-parse", "HEAD^{tree}"], repo).strip()
    require(commit == delivered["mergedSha"] and tree == delivered["mergedTreeSha"], "merged source mismatch")
    require(not run(["git", "status", "--porcelain"], repo).strip(), "dirty source")
    source=(repo/"src/daymark.rs").read_text(encoding="utf-8")
    require("sha256:"+hashlib.sha256(source.encode()).hexdigest()==binding["SourceHash"],"design module drift")
    # Use exactly the merged Cargo.lock, not a newer dependency solution.
    common = ["--release", "--locked", "--workspace", "--jobs", "1", "--message-format", "short"]
    run(["cargo", "build", *common], repo, out / "cargo-build.log")
    tests = run(["cargo", "test", *common], repo, out / "cargo-test.log")
    passed = sum(int(n) for n in re.findall(r"test result: ok\. (\d+) passed;", tests))
    require(passed > 0, "no executed Cargo tests")
    require(not run(["git", "status", "--porcelain"], repo).strip(), "build modified source")
    release = repo / "target" / "release"
    binaries = [p for p in release.iterdir() if p.is_file() and not p.suffix and os.access(p, os.X_OK)]
    require(len(binaries) == 1 and not binaries[0].is_symlink(), "expected one native executable")
    binary = binaries[0]
    require(binary.read_bytes()[:4] == b"\x7fELF", "native ELF executable required")
    binary_hash = digest(binary)
    # Daymark single-root contract. Reject parallel library targets even when their tests pass.
    metadata = json.loads(run(["cargo", "metadata", "--locked", "--offline", "--format-version", "1", "--no-deps"], repo))
    evaluation = Path(__file__).resolve().parents[2] / "research/integrity"
    policy = runpy.run_path(str(evaluation/"integrity.py"))
    sources = runpy.run_path(str(evaluation/"rust_target.py"))["production_root"](repo,metadata,binary)
    execution = run(["cargo","test",*common,"--bin",binary.name],repo,out/"binary-tests.log")
    binary_tests = sum(int(n) for n in re.findall(r"test result: ok\. (\d+) passed;",execution))
    require(binary_tests>0, "no production binary tests")
    adapter = Path(__file__).resolve().parents[2] / "research/integrity/daymark.py"
    faults = out / "faults.json"
    run([sys.executable,"-I",str(adapter),str(binary.resolve()),str(faults.resolve())],log=out/"faults.log",timeout=180)
    receipt = json.loads(faults.read_bytes())
    checks = policy["validate"](["durable-write","recoverable-read","atomic-replace","schema"],binary_hash,receipt)
    linkage = policy["link"](digest(contract),tree,binary_hash,digest(adapter),binary_tests,checks)
    linkage.update(sources=sources,entry="src/main.rs",target=binary.name)
    # Mutate a disposable clone only. Preserve the previously built shipping executable.
    disposable = out / "mutation-worktree"
    run(["git", "clone", "--no-local", "--single-branch", "--branch", "main", str(bundle), str(disposable)])
    require(run(["git","rev-parse","HEAD"],disposable).strip()==commit,"mutation tree mismatch")
    mutation_file = out / "rollback-mutations.json"
    run([sys.executable,"-I",str(evaluation/"rust_mutation.py"),str(disposable),str(mutation_file),*(["--publication"] if os.environ.get("MODUS_PUBLICATION")=="1" else [])],
        log=out/"rollback-mutations.log",timeout=660)
    mutations=json.loads(mutation_file.read_bytes())
    require(mutations.get("outcome") in ("killed","unmapped"), "rollback mutation survived or invalid")
    require(not run(["git","status","--porcelain"],disposable).strip(),"mutation source drift")
    linkage.update(rollback=mutations["outcome"],mutationDigest=digest(mutation_file))
    frames = out / "native-gui"
    frames.mkdir()
    driver = Path(__file__).resolve().parents[2] / "WIP" / "Wip.Factory.Host" / "Factory" / "desktop_gui.py"
    require(driver.is_file(), "trusted desktop driver unavailable")
    binding.update(phase="linux", priority=qa["choice"])
    (frames/"approved.json").write_text(json.dumps(binding),encoding="utf-8")
    result = subprocess.run([sys.executable, "-I", str(driver), str(binary), str(frames), "visual"],
                            input=json.dumps(plan).encode("utf-8"), cwd=frames,
                            capture_output=True, timeout=180)
    (frames / "driver.log").write_bytes(result.stderr)
    (frames / "frames.log").write_bytes(result.stdout)
    if result.returncode != 0:
        report_failure(frames, plan)
    require(result.returncode == 0, "native GUI contract rejected; inspect driver.log")
    lines = result.stdout.decode("utf-8").splitlines()
    require(len(lines) == len(plan), "missing scenario execution")
    observations = []
    for scenario, line in zip(plan, lines, strict=True):
        fields = line.split()
        require(len(fields) >= 4 and fields[0] == scenario["id"] and fields[1] == binary_hash
                and fields[2].isdigit() and int(fields[2]) > 0, "native identity mismatch")
        steps = scenario["steps"]
        indexes = [i for i, s in enumerate(steps) if s.startswith(("see:", "absent:")) and
                   (i + 1 == len(steps) or not steps[i + 1].startswith(("see:", "absent:")))]
        require(len(fields[3:]) == len(indexes), "incomplete screens")
        for index, expected in zip(indexes, fields[3:], strict=True):
            frame = frames / f"{scenario['id']}-{index}.png"
            require(digest(frame) == expected.lower(), "screen evidence mismatch")
            observations.append({"scenario": scenario["id"], "frame": frame.name, "sha256": expected})
    require(digest(binary) == binary_hash, "native binary modified")
    native_artifacts = out / "native-executable"
    native_artifacts.mkdir()
    shutil.copy2(binary, native_artifacts / binary.name)
    proof = {"platform": "linux", "factorySha": delivered["factorySha"], "runId": delivered["runId"],
             "mergedSha": commit, "mergedTreeSha": tree, "contractDigest": delivered["contractDigest"],
             "windowsBinarySha256": delivered["windowsBinarySha256"],
             "binary": binary.name, "binarySha256": binary_hash, "cargoPassedTests": passed, "binaryTests": binary_tests, "faultDigest": digest(faults),
             "scenarios": [s["id"] for s in plan], "observations": observations}
    visual=json.loads((frames/"visual.json").read_bytes())
    require(visual["passed"] and visual["pointer"] and visual["design"]==delivered["designDigest"] and
            visual["binary"]==binary_hash and visual["phase"]=="linux", "Linux visual verification failed")
    proof.update(integrity=linkage)
    proof.update(designDigest=visual["design"], visualDigest=digest(frames/"visual.json"), pointer=visual["pointer"])
    proof.update(verifierRun=os.environ["GITHUB_RUN_ID"], verifierSha=os.environ["GITHUB_SHA"])
    (out / "linux-proof.json").write_text(json.dumps(proof, indent=2), encoding="utf-8")
    print(json.dumps(proof, indent=2))

if __name__ == "__main__":
    main()
