"""Independent native Linux adapter for the pinned Daymark storage contract."""
import hashlib
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import time

DRIVER = Path(__file__).resolve().parents[2] / "WIP/Wip.Factory.Host/Factory/desktop_gui.py"


def lock_windows(path, share):
    import ctypes
    from ctypes import wintypes as w
    api = ctypes.WinDLL('kernel32', use_last_error=True)
    api.CreateFileW.restype = w.HANDLE
    api.CreateFileW.argtypes = [w.LPCWSTR,w.DWORD,w.DWORD,w.LPVOID,w.DWORD,w.DWORD,w.HANDLE]
    api.CloseHandle.argtypes = [w.HANDLE]
    handle = api.CreateFileW(str(path),0x80000000,share,None,3,0,None)
    if handle == w.HANDLE(-1).value:
        raise ctypes.WinError(ctypes.get_last_error())
    def release():
        nonlocal handle
        if handle is not None:
            if not api.CloseHandle(handle):
                raise ctypes.WinError(ctypes.get_last_error())
            handle = None
    return release


def classify_json(data,initial):
    if data==initial:return None
    try:rows=json.loads(data)
    except (ValueError,UnicodeError):return 'invalid-json'
    if isinstance(rows,dict):return 'object'
    if not isinstance(rows,list):return 'non-array'
    if not all(isinstance(row,dict) for row in rows):return 'non-record'
    return None


def probe(binary, *, legacy_tsv=False, launcher=None, profiles=None):
    driver = runpy.run_path(str(DRIVER))
    keys = driver['keys']
    keys.PAUSE = .08
    digest = hashlib.sha256(binary.read_bytes()).hexdigest()
    seed = dict(id=1, title="original", project="garden", date="2031-04-22", priority="high", done=False)
    good = json.dumps([seed]).encode()
    if legacy_tsv:
        good = b'1\toriginal\tgarden\t2031-04-22\thigh\t0\n'
    results = {}
    for case, initial in dict(control=good, corrupt=b'!damaged', truncated=good[:-2],
                              version=b'{"version":999,"rows":[]}', unreadable=good,
                              denied=good, interrupted=good).items():
        with tempfile.TemporaryDirectory(dir=profiles) as home:
            path = Path(home) / ("daymark/tasks.tsv" if legacy_tsv else "daymark/tasks.json")
            path.parent.mkdir()
            path.write_bytes(initial)
            tmp = path.with_name(path.name+".tmp")
            if case == 'interrupted':
                tmp.write_bytes(b'[{"id":')
            unlock = lambda: None
            if sys.platform=='win32' and case in ('unreadable','denied'):
                unlock = lock_windows(path,0 if case=='unreadable' else 1)
            elif case == 'unreadable':
                path.chmod(0)
            env = dict(os.environ, HOME=home, XDG_DATA_HOME=home, XDG_CONFIG_HOME=home,
                       APPDATA=home, LOCALAPPDATA=home, USERPROFILE=home)
            if sys.platform != 'win32':
                # Do not steer a cross-platform application onto the Windows profile on Linux.
                env.pop('APPDATA', None)
                env.pop('LOCALAPPDATA', None)
            def launch():
                if hashlib.sha256(binary.read_bytes()).hexdigest() != digest:
                    raise ValueError('binary changed')
                process = launcher(home) if launcher else subprocess.Popen([binary], cwd=home, env=env, stdin=subprocess.DEVNULL,
                                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                process._factory_stderr = os.devnull
                process._factory_index = 0
                process._factory_streams = ()
                return process
            def create(title):
                driver['focused'](app)
                keys.hotkey('ctrl','n')
                for i, field in enumerate([title, 'garden', '2031-04-22', 'high']):
                    driver['focused'](app)
                    if i:
                        keys.press('tab')
                    keys.hotkey('ctrl','a')
                    keys.write(field, interval=.025)
                driver['focused'](app)
                keys.press('enter')
                time.sleep(.45)
            def screen():
                bounds = driver['focused'](app)
                buf = driver['io'].BytesIO()
                image = driver['ImageGrab'].grab(bbox=bounds)
                image.resize((image.width*2,image.height*2)).save(buf, format='PNG')
                return subprocess.check_output(['tesseract','stdin','stdout','--psm','11'],
                    input=buf.getvalue(), timeout=10, stderr=subprocess.DEVNULL).decode().lower()
            app = None
            try:
                app = launch()
                if sys.platform!='win32' and case=='denied':
                    # Deny the save only after a confirmed successful read.
                    driver['focused'](app)
                    time.sleep(.55)
                    if 'original' not in screen():
                        raise ValueError('uncalibrated initial read before write denial')
                    path.parent.chmod(0o555)
                if sys.platform=='win32' and case=='unreadable':
                    driver['focused'](app)
                    unlock()  # storage becomes available after the failed startup read
                create('ghost' if case == 'denied' else 'fresh')
                display = screen()
                unlock()
                path.parent.chmod(0o755)
                path.chmod(0o600)
                unchanged = path.read_bytes() == initial
                if case == 'denied':
                    create('fresh')
                if case in ('control','denied','interrupted'):
                    if legacy_tsv:
                        lines = path.read_bytes().splitlines()
                        ok = len(lines)==2 and lines[0]==good.strip() and b'\tfresh\t' in lines[1]
                    else:
                        data = path.read_bytes()
                        shape = classify_json(data, initial)
                        if shape:
                            results[case]=dict(passed=False,preservedAtFault=unchanged,
                                savedLabel='saved locally' in display,ghost='ghost' in display,
                                incompatibleWrite=shape,before=hashlib.sha256(initial).hexdigest(),
                                after=hashlib.sha256(data).hexdigest())
                            print(case,results[case],flush=True)
                            continue
                        rows = json.loads(data)
                        ok = len(rows)==2 and rows[0]==seed and rows[1].get('title')=='fresh'
                    app.terminate()
                    app.wait(timeout=5)
                    app = launch()
                    time.sleep(.55)
                    after = screen()
                    ok &= 'original' in after and 'fresh' in after and 'ghost' not in after
                    if case == 'denied':
                        ok &= unchanged and 'ghost' not in display
                else:
                    ok = unchanged
                if case not in ('control','interrupted'):
                    ok &= any(w in display for w in ('could not','error','failed','unable','cannot','read-only'))
                    ok &= 'saved locally' not in display
                results[case] = dict(passed=bool(ok), preservedAtFault=unchanged,
                                     savedLabel='saved locally' in display, ghost='ghost' in display)
                print(case, results[case], flush=True)
            finally:
                unlock()
                path.parent.chmod(0o755)
                if app:
                    app.kill()
                    app.wait()
    return dict(binary=digest, checks=results, passed=all(r['passed'] for r in results.values()))


if __name__ == '__main__':
    result = probe(Path(sys.argv[1]).resolve(),legacy_tsv=os.environ.get('MODUS_STORAGE')=='tsv')
    Path(sys.argv[2]).write_text(json.dumps(result, indent=2))
    sys.exit(int(not result['passed']))
