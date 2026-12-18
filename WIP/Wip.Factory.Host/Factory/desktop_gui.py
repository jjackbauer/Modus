"""Factory desktop contract interpreter. Requires an isolated interactive desktop,
Python with Pillow and PyAutoGUI, Tesseract, and on Linux X11 with xdotool and xwininfo.
The contract cannot select a command, path, or window. Check the launch PID before input.
"""
import ctypes
import hashlib
import io
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

import pyautogui as keys
from PIL import ImageGrab, Image, ImageChops


def window(pid):
    if sys.platform == "win32":
        from ctypes import wintypes
        api = ctypes.windll.user32
        api.GetForegroundWindow.restype = wintypes.HWND
        hwnd = wintypes.HWND(api.GetForegroundWindow())
        owner, rect = wintypes.DWORD(), wintypes.RECT()
        api.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
        if owner.value != pid or not api.GetWindowRect(hwnd, ctypes.byref(rect)):
            return None
        return rect.left, rect.top, rect.right, rect.bottom
    wid = subprocess.check_output(["xdotool", "getactivewindow"], timeout=3).strip().decode()
    if int(subprocess.check_output(["xdotool", "getwindowpid", wid], timeout=3)) != pid:
        return None
    # Reparenting WMs (Openbox) can make getwindowgeometry count the title
    # bar twice. Use absolute client coordinates, independent of decorations.
    data = subprocess.check_output(["xwininfo", "-id", wid], timeout=3, env=dict(os.environ, LC_ALL="C"))
    geo = {k.strip(): v.strip() for k, _, v in (line.partition(":") for line in data.decode(errors="replace").splitlines())}
    x, y = int(geo["Absolute upper-left X"]), int(geo["Absolute upper-left Y"])
    return x, y, x + int(geo["Width"]), y + int(geo["Height"])


def _close_streams(app):
    for stream in getattr(app, "_factory_streams", ()):
        if not stream.closed:
            stream.flush()
            stream.close()


def _record_exit(app):
    code = app.poll()
    if code is None:
        return None
    _close_streams(app)
    stderr_path = Path(app._factory_stderr)
    digest = hashlib.sha256(stderr_path.read_bytes()).hexdigest()
    record = {"exitCode": code, "stderrSha256": digest}
    (stderr_path.parent / ("candidate-exit-" + str(app._factory_index) + ".json")).write_text(
        json.dumps(record, separators=(",", ":")), encoding="utf-8")
    return "desktop-process-exited:" + str(code) + ":stderr-sha256=" + digest


def focused(app):
    for _ in range(100):
        if app.poll() is not None:
            raise RuntimeError(_record_exit(app))
        try:
            bounds = window(app.pid)
            if bounds and bounds[2] > bounds[0] and bounds[3] > bounds[1]:
                return bounds
        except subprocess.CalledProcessError:
            pass
        time.sleep(.1)
    raise RuntimeError("candidate-window-not-focused")


def record_before_submit(frame, typed, prefix):
    # Optional diagnostic only. Never persist this frame or use it for acceptance.
    if frame is None or not typed:
        return
    try:
        with io.BytesIO() as data:
            frame.convert("L").resize((frame.width * 2, frame.height * 2)).save(data, format="PNG")
            raw = subprocess.check_output(["tesseract", "stdin", "stdout", "--psm", "6"],
                                          input=data.getvalue(), timeout=12, stderr=subprocess.DEVNULL)
        text = " ".join(raw.decode().casefold().split())
        if text:
            flags = "".join("1" if value.casefold() in text else "0" for value in typed)
            prefix.with_suffix(".before").write_text(flags, encoding="ascii")
    except (OSError, UnicodeError, subprocess.SubprocessError):
        return


def change_count(before, after):
    if before.size != after.size or not before.width or not before.height:
        return None
    hist = ImageChops.difference(before.convert("L"), after.convert("L")).histogram()
    return sum(hist[32:]) * 10000 // (before.width * before.height)


def record_transition(before, prefix, space_change=None):
    """Advisory change count only, never an acceptance check or a stored pre-submit image."""
    try:
        if space_change is not None:
            prefix.with_suffix(".space").write_text(str(space_change), encoding="ascii")
        if before is not None:
            with Image.open(prefix.with_suffix(".png")) as after:
                changed = change_count(before, after)
                if changed is not None:
                    prefix.with_suffix(".delta").write_text(str(changed), encoding="ascii")
    except (OSError, ValueError):
        return


def observe(app, checks, prefix):
    # Evaluate positive and negative observations against the very same frame.
    for attempt in range(6):
        time.sleep(.35)
        bounds = focused(app)
        frame = ImageGrab.grab(bbox=bounds)
        if window(app.pid) != bounds:
            continue
        shot = prefix.with_suffix(".png")
        frame.save(shot)
        # Small UI fonts can collapse distinct glyphs at native resolution.
        # Retry grayscale, block and enlarged sparse layouts. Require one complete reading, never a
        # union of partial matches, and never discard a forbidden observation.
        for scale, mode in ((1, "11"), (2, "11"), (1, "6"), (3, "11")):
            source, kwargs = str(shot), {}
            if scale > 1 or mode == "6":
                with io.BytesIO() as data:
                    frame.convert("L").resize((frame.width * scale, frame.height * scale)).save(data, format="PNG")
                    source, kwargs = "stdin", {"input": data.getvalue()}
            raw = subprocess.check_output(["tesseract", source, "stdout", "--psm", mode],
                                          timeout=12, stderr=subprocess.DEVNULL, **kwargs)
            text = " ".join(raw.decode().casefold().split())
            prefix.with_suffix(".txt").write_text(text, encoding="utf-8")
            if any(op == "absent" and value.casefold() in text for op, value in checks):
                break
            if text and all((value.casefold() in text) == (op == "see") for op, value in checks):
                return hashlib.sha256(shot.read_bytes()).hexdigest()
    raise RuntimeError("desktop-observation-mismatch")


def close(app):
    focused(app)
    keys.hotkey("alt", "f4")
    try:
        code = app.wait(timeout=8)
    except subprocess.TimeoutExpired:
        raise RuntimeError("desktop-close-timeout") from None
    if code != 0:
        raise RuntimeError("abnormal-window-close")


def run(binary, scenarios, evidence, visual=False):
    digest = hashlib.sha256(binary.read_bytes()).hexdigest()
    with tempfile.TemporaryDirectory() as home:
        env = dict(os.environ, HOME=home, USERPROFILE=home, APPDATA=home,
                   LOCALAPPDATA=home, XDG_DATA_HOME=home, XDG_CONFIG_HOME=home)

        launch_index = 0

        def launch():
            nonlocal launch_index
            if hashlib.sha256(binary.read_bytes()).hexdigest() != digest:
                raise RuntimeError("binary-changed")
            stdout_path = evidence / ("candidate-stdout-" + str(launch_index) + ".log")
            stderr_path = evidence / ("candidate-stderr-" + str(launch_index) + ".log")
            stdout = stdout_path.open("wb")
            stderr = stderr_path.open("wb")
            app = subprocess.Popen([str(binary)], cwd=env["HOME"], env=env, stdin=subprocess.DEVNULL,
                                   stdout=stdout, stderr=stderr)
            app._factory_index = launch_index
            app._factory_stderr = str(stderr_path)
            app._factory_streams = (stdout, stderr)
            launch_index += 1
            return app

        app = launch()
        try:
            for scenario in scenarios:
                checks, frames = [], []
                before, typed, space_change = None, [], None
                steps = scenario["steps"]
                for index, step in enumerate(steps):
                    op, _, value = step.partition(":")
                    bounds = focused(app)
                    space_frame = None
                    if op in ("see", "absent"):
                        checks.append((op, value))
                        if index + 1 < len(steps) and steps[index + 1].startswith(("see:", "absent:")):
                            continue
                        prefix = evidence / (scenario["id"] + "-" + str(index))
                        try:
                            frames.append(observe(app, checks, prefix))
                        except RuntimeError as error:
                            if str(error) == "desktop-observation-mismatch":
                                record_transition(before, prefix, space_change)
                                record_before_submit(before, typed, prefix)
                            raise
                        record_transition(before, prefix, space_change)
                        before, typed, space_change = None, [], None
                        checks.clear()
                    elif op == "restart":
                        close(app)
                        app = launch()
                    elif op == "type":
                        typed.append(value)
                        before = None
                        keys.write(value, interval=.045)
                    elif op == "key":
                        if value == "enter" and typed:
                            bounds = focused(app)
                            before = ImageGrab.grab(bbox=bounds)
                            if focused(app) != bounds:
                                before = None
                        if value == "space":
                            try:
                                space_frame = ImageGrab.grab(bbox=bounds)
                            except OSError:
                                pass
                            if focused(app) != bounds:
                                space_frame = None
                        keys.hotkey(*value.split("+"))
                    else:
                        raise ValueError("unsupported-desktop-step")
                    time.sleep(.12)
                    if space_frame is not None and focused(app) == bounds:
                        try:
                            after = ImageGrab.grab(bbox=bounds)
                            if focused(app) == bounds:
                                space_change = change_count(space_frame, after)
                        except (OSError, ValueError):
                            pass
                if not frames or checks:
                    raise RuntimeError("missing-screen-observation")
                print(scenario["id"], digest, app.pid, *frames, flush=True)
            close(app)
            if visual:
                import runpy
                gate = runpy.run_path(str(Path(__file__).with_name("design_review.py")))
                approved = json.loads((evidence/"approved.json").read_bytes())
                qa = Path(home) / "qa"
                qa.mkdir()
                for name in ("HOME","APPDATA","USERPROFILE","LOCALAPPDATA","XDG_DATA_HOME","XDG_CONFIG_HOME"):
                    env[name] = str(qa)
                app = launch()
                report = gate["review"](approved, digest, evidence, scenarios, app, focused, keys)
                close(app)
                (evidence/"visual.json").write_text(json.dumps(report,sort_keys=True),encoding="utf-8")
        finally:
            if app.poll() is None:
                app.kill()
                app.wait()
            _close_streams(app)


if __name__ == "__main__":
    run(Path(sys.argv[1]), json.load(sys.stdin), Path(sys.argv[2]), sys.argv[3:] == ["visual"])
