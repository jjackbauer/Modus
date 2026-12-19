"""Independent replay. Run only on a disposable Linux runner with a private X display."""
from pathlib import Path
import hashlib, json, os, runpy, shutil, subprocess, sys, tempfile, time
from recover import check, digest, load, HERE

UID=61123
CRASH={'beforeReplace','afterReplace','writeDeath'}
INJECT=CRASH|{'missingTemporary','replaceFailure','partialWrite'}
class Process:
    def __init__(self, binary, home, boundary=''):
        self.root=tempfile.TemporaryDirectory()
        Path(self.root.name).chmod(0o755)
        self.stderr=tempfile.TemporaryFile()
        self.proc=subprocess.Popen(['unshare','--mount','--net','--ipc','--propagation','private',
            sys.executable,'-I',str(HERE/'jail.py'),str(UID),self.root.name,str(home),str(binary),boundary],stderr=self.stderr,
            stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL)
        self.pid=self.proc.pid
        self._factory_index=self.pid
        self._factory_stderr=str(Path(self.root.name)/'stderr')
        Path(self._factory_stderr).touch()
        for _ in range(80):
            status=Path(f'/proc/{self.pid}/status').read_text()
            if f'Uid:\t{UID}\t' in status and 'CapEff:\t0000000000000000' in status:
                break
            time.sleep(.05)
        else:
            self.kill()
            raise RuntimeError('candidate identity')
    def poll(self):
        return self.proc.poll()
    def kill(self):
        if self.poll() is None:
            os.kill(self.pid,9)
        self.proc.wait(timeout=5)
        self.root.cleanup()
        self.stderr.close()

def probe(binary, fmt, out, *, explicit_conflict=False, stress=False, extended=False, strict=False):
    classify=runpy.run_path(str(HERE.parent/'integrity/daymark.py'))['classify_json']
    driver=runpy.run_path(str(HERE.parents[1]/'WIP/Wip.Factory.Host/Factory/desktop_gui.py'))
    keys=driver['keys']
    keys.PAUSE=.07
    original=dict(id=1,title='original',project='garden',date='2031-04-22',priority='high',done=False)
    tsv=fmt=='tsv'
    good=b'1\toriginal\tgarden\t2031-04-22\thigh\t0\n' if tsv else json.dumps([original]).encode()
    def create(app,title):
        driver['focused'](app)
        keys.hotkey('ctrl','n')
        for i,field in enumerate([title,'garden','2031-04-22','high']):
            driver['focused'](app)
            if i: keys.press('tab')
            keys.hotkey('ctrl','a')
            keys.write(field,interval=.025)
        keys.press('enter')
        time.sleep(.55)
    def screen(app):
        bounds=driver['focused'](app)
        buf=driver['io'].BytesIO()
        image=driver['ImageGrab'].grab(bbox=bounds)
        image.resize((image.width*2,image.height*2)).save(buf,format='PNG')
        return subprocess.check_output(['tesseract','stdin','stdout','--psm','11'],
                    input=buf.getvalue(),timeout=10,stderr=subprocess.DEVNULL).decode().lower()
    def execute(case,initial,home):
        folder=home/'daymark'
        folder.mkdir()
        path=folder/('tasks.'+fmt)
        path.write_bytes(initial)
        os.chown(folder,UID,UID)
        if case=='readOnlyStartup':
            os.chown(folder,0,0)
            folder.chmod(0o555)
        if case=='unreadable': path.chmod(0)
        if case=='stale':
            for suffix in (path.name+'.tmp','.'+path.name+'.tmp'):
                tmp=folder/suffix
                tmp.write_bytes(b'[{"id":')
                os.chown(tmp,UID,UID)
        apps=[]
        def launch(boundary=''):
            app=Process(binary,home,boundary)
            apps.append(app)
            if explicit_conflict:
                # Require a unique native client associated with this PID before activation.
                for _ in range(50):
                    windows=subprocess.run(['xdotool','search','--onlyvisible','--pid',str(app.pid)],
                        capture_output=True,timeout=3).stdout.decode().splitlines()
                    if len(windows)==1 and windows[0].isdecimal():
                        subprocess.run(['xdotool','windowactivate',windows[0]],timeout=3,check=True)
                        break
                    time.sleep(.1)
            driver['focused'](app)
            time.sleep(.55)
            return app
        def read():
            with open(path,'rb',opener=lambda p,f:os.open(p,f|os.O_NOFOLLOW|os.O_NONBLOCK)) as fp:
                return fp.read(65536)
        try:
            app=launch(case if case in INJECT else '')
            if case=='readOnlyStartup':
                visible=screen(app)
                readonlyError='load error' in visible
                loaded='original' in visible
                lockDenied=b'Permission denied' in os.pread(app.stderr.fileno(),32768,0)
                app.kill()
                folder.chmod(0o755)
                os.chown(folder,UID,UID)
                after=screen(launch())
                return dict(passed=(loaded or readonlyError) and read()==initial and 'original' in after,
                    loadError=readonlyError,visibleOnFirstOpen=loaded,permissionDenied=lockDenied,
                    recoveredOnRestart='original' in after,preservedAtFault=read()==initial)
            if case=='denied':
                # Fail after successful load. Directory ownership remains with the evaluator.
                os.chown(folder,0,0)
                folder.chmod(0o555)
            if case=='unreadable':
                with open(path,'rb',opener=lambda p,f:os.open(p,f|os.O_NOFOLLOW|os.O_NONBLOCK)) as fp:
                    os.fchmod(fp.fileno(),0o644)
            if case=='concurrent':
                other=launch()
                create(other,'orchard')
                first=read()
                check(b'orchard' in first and b'original' in first,'first writer failed')
                other.kill()  # leave the original instance open with its earlier snapshot
            create(app,'ghost' if case=='denied' else 'fresh')
            if case in INJECT:
                check(b'BOUNDARY\n' in os.pread(app.stderr.fileno(),32768,0),'injection did not fire')
                if case in CRASH:
                    check(app.poll()==-9,'controlled termination unobserved')
                    error=None
                else:
                    visible=screen(app)
                    error=any(k in visible for k in ('error','unable','could not','cannot','failed','read-only')) and 'saved locally' not in visible
                data=read()
                app.kill()
                after=screen(launch())
                if case=='afterReplace':
                    durable=(good.strip() in data.splitlines() if tsv else original in json.loads(data)) and b'fresh' in data and 'fresh' in after
                else:
                    durable=data==initial and 'fresh' not in after
                return dict(passed=durable and 'original' in after and error is not False,injected=True,
                            reportedError=error,preservedAtFault=data==initial,final=hashlib.sha256(data).hexdigest())
            visible=screen(app)
            unchanged=read()==initial
            error=any(k in visible for k in ('error','unable','could not','cannot','failed','read-only'))
            if case=='denied':
                os.chown(folder,UID,UID)
                folder.chmod(0o755)
                create(app,'fresh')
            for child in apps: child.kill()
            data=read()
            if case in ('idLimit','futureRecord'):
                expected=json.loads(initial)[0]
                records=json.loads(data)
                ids=[r['id'] for r in records]
                unique=len(ids)==len(set(ids))
                after=screen(launch())
                retained=expected in records
                added=any(r['title']=='fresh' for r in records)
                from record_safety import propagation,refusal as explicit_refusal
                copied=propagation(expected,records)
                if strict and case=='idLimit':
                    error=error or explicit_refusal(visible)
                refusal=(unchanged and error and not added)
                safe=unique and retained and (not strict or not copied) and added and 'original' in after and 'fresh' in after
                return dict(copied=copied,passed=refusal or safe,preservedAtFault=unchanged,reportedError=error,
                    originalRetained=retained,unique=unique,created=added,rows=len(records),
                    visibleOnRestart='original' in after,reloadError='load error' in after,
                    before=hashlib.sha256(initial).hexdigest(),final=hashlib.sha256(data).hexdigest())
            if case in ('corrupt','truncated','version','unreadable'):
                passed=unchanged and error and 'saved locally' not in visible
            else:
                if tsv:
                    records=data.splitlines()
                    ok=good.strip() in records
                else:
                    shape=classify(data,initial)
                    if shape:
                        return dict(passed=False,preservedAtFault=unchanged,incompatibleWrite=shape,
                            before=hashlib.sha256(initial).hexdigest(),after=hashlib.sha256(data).hexdigest())
                    records=json.loads(data)
                    ok=original in records and len({r['id'] for r in records})==len(records)
                after=screen(launch())
                if case=='control':
                    print('calibration',dict(valid=ok,count=len(records),initial='original' in after,
                        saved='fresh' in after,bytesWritten=b'fresh' in data),flush=True)
                passed=ok and 'original' in after and 'ghost' not in after and b'ghost' not in data
                if case=='concurrent':
                    # A refusal needs the original writer's exact bytes plus a visible conflict.
                    import re
                    conflict=bool(re.search(r'\b(?:conflict|concurrent update|modified elsewhere)\b',visible))
                    if explicit_conflict:
                        error=error or conflict
                        passed &= b'orchard' in data and 'orchard' in after and ((error and data==first) or (b'fresh' in data and 'fresh' in after))
                    else:
                        passed &= b'orchard' in data and 'orchard' in after and (error or b'fresh' in data)
                else:
                    passed &= len(records)==2 and b'fresh' in data and 'fresh' in after
                if case=='denied':
                    passed &= unchanged and error and 'ghost' not in visible and 'saved locally' not in visible
            return dict(passed=passed,preservedAtFault=unchanged,reportedError=error,
                        priorRetained=b'orchard' in data,ghost=b'ghost' in data,final=hashlib.sha256(data).hexdigest())
        finally:
            for child in apps: child.kill()
    cases=dict(control=good,corrupt=b'!damaged',truncated=good[:-2],version=b'{"version":999,"rows":[]}',
               unreadable=good,denied=good,stale=good,concurrent=good)
    cases.update({k:good for k in sorted(INJECT)})
    if stress or extended:
        check(not tsv,'JSON contract required')
        if stress: cases=dict(control=good)
        cases.update(readOnlyStartup=good,
            futureRecord=json.dumps([dict(original,notes='retain this user note',schemaVersion=2)]).encode(),
            idLimit=json.dumps([dict(original,id=2**64-1)]).encode())
    for case,initial in cases.items():
        with tempfile.TemporaryDirectory() as temp:
            home=Path(temp)
            home.chmod(0o755)
            try:
                row=execute(case,initial,home)
            except Exception as e:
                import traceback
                traceback.print_exc()
                row=dict(passed=None,error=type(e).__name__)
            out['checks'][case]=row
            print(case,row,flush=True)
            Path('observations.json').write_text(json.dumps(out,indent=2))
            if case=='control' and row['passed'] is not True:
                break

if __name__=='__main__':
    spec=load(sys.argv[1])
    binary=Path(sys.argv[2]).resolve()
    check(digest(binary)==spec['linux'],'unbound binary')
    binary.chmod(0o555)
    os.chmod(os.environ['XAUTHORITY'],0o644)
    report=dict(binary=digest(binary),run=os.environ['GITHUB_RUN_ID'],factory=spec['factory'],
                evaluation=os.environ['GITHUB_SHA'],product=spec['product'],contract=spec['contract'],
                tree=spec['tree'],platform='linux',checks={},uid=UID,adapter=digest(Path(__file__)),shim=digest(HERE/'faults.so'))
    probe(binary,spec['format'],report)
    check(digest(binary)==spec['linux'],'binary changed')
    check(len(report['checks'])==8+len(INJECT) and all(r['passed'] is not None for r in report['checks'].values()),'inconclusive')
    check(report['checks']['corrupt']['passed'] is False and report['checks']['denied']['passed'] is False,'counterexample escaped')
