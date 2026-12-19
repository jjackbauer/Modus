"""Independent replay. Run only on a disposable Linux runner with a private X display."""
from pathlib import Path
import hashlib, json, os, runpy, shutil, subprocess, sys, tempfile, time
from recover import check, digest, load, HERE

UID=61123
class Process:
    def __init__(self, binary, home):
        r,w=os.pipe()
        args=['bwrap','--die-with-parent','--new-session','--unshare-net','--unshare-ipc',
              '--cap-drop','ALL','--cap-add','CAP_SETUID','--cap-add','CAP_SETGID','--clearenv',
              '--ro-bind','/usr','/usr','--symlink','usr/lib','/lib','--symlink','usr/lib64','/lib64',
              '--ro-bind','/etc/fonts','/etc/fonts','--ro-bind','/etc/ld.so.cache','/etc/ld.so.cache',
              '--ro-bind','/var/cache/fontconfig','/var/cache/fontconfig','--dev','/dev',
              '--tmpfs','/tmp','--ro-bind','/tmp/.X11-unix','/tmp/.X11-unix',
              '--ro-bind',os.environ['XAUTHORITY'],'/cookie','--ro-bind',str(binary),'/program',
              '--bind',str(home),'/profile','--chdir','/profile','--setenv','HOME','/profile',
              '--setenv','XDG_DATA_HOME','/profile','--setenv','XAUTHORITY','/cookie',
              '--setenv','LANG','C.UTF-8','--setenv','DISPLAY',os.environ['DISPLAY'],
              '--info-fd',str(w),'--','/usr/bin/setpriv','--reuid',str(UID),'--regid',str(UID),
              '--clear-groups','--no-new-privs','/program']
        self.proc=subprocess.Popen(args,pass_fds=(w,),stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL)
        os.close(w)
        with os.fdopen(r) as info:
            self.pid=json.load(info)['child-pid']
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

def probe(binary, fmt, out):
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
        if case=='unreadable': path.chmod(0)
        if case=='stale':
            for suffix in (path.name+'.tmp','.'+path.name+'.tmp'):
                tmp=folder/suffix
                tmp.write_bytes(b'[{"id":')
                os.chown(tmp,UID,UID)
        apps=[]
        def launch():
            app=Process(binary,home)
            apps.append(app)
            driver['focused'](app)
            return app
        def read():
            with open(path,'rb',opener=lambda p,f:os.open(p,f|os.O_NOFOLLOW|os.O_NONBLOCK)) as fp:
                return fp.read(65536)
        try:
            app=launch()
            if case=='denied':
                # Fail after successful load. Directory ownership remains with the evaluator.
                os.chown(folder,0,0)
                folder.chmod(0o555)
            if case=='unreadable': path.chmod(0o644)
            if case=='concurrent':
                other=launch()
                create(other,'prior')
                check(b'prior' in read(),'first writer failed')
                subprocess.run(['xdotool','search','--onlyvisible','--pid',str(app.pid),'windowactivate','--sync'],check=True,timeout=5)
            create(app,'ghost' if case=='denied' else 'fresh')
            visible=screen(app)
            unchanged=read()==initial
            error=any(k in visible for k in ('error','unable','could not','cannot','failed','read-only'))
            if case=='denied':
                os.chown(folder,UID,UID)
                folder.chmod(0o755)
                keys.press('esc')
                create(app,'fresh')
            for child in apps: child.kill()
            data=read()
            if case in ('corrupt','truncated','version','unreadable'):
                passed=unchanged and error and 'saved locally' not in visible
            else:
                if tsv:
                    records=data.splitlines()
                    ok=good.strip() in records
                else:
                    records=json.loads(data)
                    ok=original in records and len({r['id'] for r in records})==len(records)
                after=screen(launch())
                passed=ok and 'original' in after and 'ghost' not in after and b'ghost' not in data
                if case=='concurrent':
                    passed &= b'prior' in data and 'prior' in after and (error or b'fresh' in data)
                else:
                    passed &= len(records)==2 and b'fresh' in data and 'fresh' in after
                if case=='denied':
                    passed &= unchanged and error and 'ghost' not in visible and 'saved locally' not in visible
            return dict(passed=passed,preservedAtFault=unchanged,reportedError=error,
                        priorRetained=b'prior' in data,ghost=b'ghost' in data,final=hashlib.sha256(data).hexdigest())
        finally:
            for child in apps: child.kill()
    cases=dict(control=good,corrupt=b'!damaged',truncated=good[:-2],version=b'{"version":999,"rows":[]}',
               unreadable=good,denied=good,stale=good,concurrent=good)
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
                tree=spec['tree'],platform='linux',checks={},uid=UID,adapter=digest(Path(__file__)))
    probe(binary,spec['format'],report)
    check(digest(binary)==spec['linux'],'binary changed')
    check(len(report['checks'])==8 and all(r['passed'] is not None for r in report['checks'].values()),'inconclusive')
    check(report['checks']['corrupt']['passed'] is False and report['checks']['denied']['passed'] is False,'counterexample escaped')
