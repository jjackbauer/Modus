"""Supplementary Windows two-instance check. All inputs target a verified foreground PID."""
import hashlib, json, subprocess, time, tempfile
from pathlib import Path
from recover import check

def test_writers(driver,launch,profiles,fmt):
    keys=driver['keys']
    focus=driver['focused']
    def add(app,title):
        focus(app)
        keys.hotkey('ctrl','n')
        for i,field in enumerate((title,'garden','2031-04-22','high')):
            focus(app)
            if i: keys.press('tab')
            keys.hotkey('ctrl','a')
            keys.write(field,interval=.025)
        focus(app)
        keys.press('enter')
        time.sleep(.6)
    def screen(app):
        image=driver['ImageGrab'].grab(bbox=focus(app))
        buf=driver['io'].BytesIO()
        image.resize((image.width*2,image.height*2)).save(buf,format='PNG')
        return subprocess.check_output(['tesseract','stdin','stdout','--psm','11'],
                 input=buf.getvalue(),timeout=10,stderr=subprocess.DEVNULL).decode().lower()
    with tempfile.TemporaryDirectory(dir=profiles) as home:
        path=Path(home)/'Daymark'/('tasks.'+fmt)
        path.parent.mkdir()
        original=dict(id=1,title='original',project='garden',date='2031-04-22',priority='high',done=False)
        seed=b'1\toriginal\tgarden\t2031-04-22\thigh\t0\n' if fmt=='tsv' else json.dumps([original]).encode()
        path.write_bytes(seed)
        def read():
            check(not path.is_symlink() and path.is_file() and path.stat().st_size<=65536,'invalid store')
            raw=path.read_bytes()
            if fmt=='tsv':
                lines=raw.splitlines()
                check(seed.strip() in lines and all(len(x.split(b'\t'))==6 for x in lines),'bad seed')
                names={x.split(b'\t')[0]:x.split(b'\t')[1].decode() for x in lines}
                count=len(lines)
            else:
                items=json.loads(raw)
                check(original in items,'seed lost')
                names={x['id']:x['title'] for x in items}
                count=len(items)
            check(len(names)==count,'duplicate identity')
            return names,hashlib.sha256(raw).hexdigest()
        running=[]
        def start():
            app=launch(home)
            running.append(app)
            return app
        def close():
            app=running.pop()
            app.kill()
            app.wait()
        try:
            stale=start()
            recent=start()
            add(recent,'orchard')
            before,prior=read()
            check(set(before.values())=={'original','orchard'},'first commit not observed')
            close()
            add(stale,'fresh')
            visible=screen(stale)
            close()
            after,final=read()
            reopened=screen(start())
            retained=before.items()<=after.items()
            error=any(w in visible for w in ('error','conflict','reload','changed','failed','unable','cannot'))
            published='fresh' in after.values() and 'fresh' in reopened
            safe=retained and ('orchard' in reopened and 'original' in reopened) and (published or (error and prior==final))
            return dict(passed=safe,priorRetained=retained,reportedError=error,first=prior,final=final)
        finally:
            while running:close()
