"""Post-qualification persistence cases run on the original Windows release under a separate account."""
from pathlib import Path
import hashlib,json,os,subprocess,tempfile,time
from recover import HERE,check,digest
from independent import validate

def check_records(driver,launch,profiles,*,strict=False):
    keys=driver['keys']
    focus=driver['focused']
    def screen(app):
        image=driver['ImageGrab'].grab(bbox=focus(app))
        buf=driver['io'].BytesIO()
        image.resize((image.width*2,image.height*2)).save(buf,format='PNG')
        return subprocess.check_output(['tesseract','stdin','stdout','--psm','11'],
                 input=buf.getvalue(),timeout=10,stderr=subprocess.DEVNULL).decode().lower()
    def attempt(home,expected):
        path=Path(home)/'Daymark'/'tasks.json'
        path.parent.mkdir()
        seed=json.dumps([expected]).encode()
        path.write_bytes(seed)
        app=launch(home)
        try:
            focus(app)
            keys.hotkey('ctrl','n')
            for i,value in enumerate(('fresh','garden','2031-04-22','high')):
                focus(app)
                if i: keys.press('tab')
                keys.hotkey('ctrl','a')
                keys.write(value,interval=.025)
            focus(app)
            keys.press('enter')
            time.sleep(.6)
            visible=screen(app)
        finally:
            app.kill()
            app.wait()
        check(not path.is_symlink() and path.is_file() and path.stat().st_size<=65536,'invalid store')
        data=path.read_bytes()
        rows=json.loads(data)
        app=launch(home)
        try: after=screen(app)
        finally:
            app.kill()
            app.wait()
        unique=len({r['id'] for r in rows})==len(rows)
        retained=expected in rows
        created=any(r['title']=='fresh' for r in rows)
        error=any(k in visible for k in ('error','unable','could not','cannot','failed','read-only'))
        from record_safety import propagation,refusal as explicit_refusal
        copied=propagation(expected,rows)
        if strict and expected['id']==2**64-1:
            error=error or explicit_refusal(visible)
        refusal=(data==seed and error and not created)
        saved=unique and retained and (not strict or not copied) and created and 'original' in after and 'fresh' in after
        return dict(copied=copied,passed=saved if expected==original else refusal or saved,originalRetained=retained,unique=unique,
            created=created,rows=len(rows),reportedError=error,preservedAtFault=seed==data,
            visibleOnRestart='original' in after,reloadError='load error' in after,
            before=hashlib.sha256(seed).hexdigest(),final=hashlib.sha256(data).hexdigest())
    original=dict(id=1,title='original',project='garden',date='2031-04-22',priority='high',done=False)
    cases=dict(control=original,futureRecord=dict(original,notes='retain this user note',schemaVersion=2),
               idLimit=dict(original,id=2**64-1))
    checks={}
    for k,seed in cases.items():
        try:
            with tempfile.TemporaryDirectory(dir=profiles) as home:
                checks[k]=attempt(home,seed)
        except Exception as e:
            checks[k]=dict(passed=None,error=type(e).__name__)
        if checks['control']['passed'] is not True: break
    return checks

if __name__=='__main__':
    from windows_user import replay
    spec=json.loads(Path('incoming/delivery.json').read_bytes())
    pin=json.loads((HERE/'boundary.json').read_bytes())
    binary=validate(pin)
    checks=replay(binary,pin['windowsBinarySha256'],'json',records=check_records)['checks']
    complete=len(checks)==3 and checks['control']['passed'] is True and all(type(x['passed']) is bool for x in checks.values())
    report=dict(product=spec['mergedSha'],production=spec['runId'],tree=spec['mergedTreeSha'],factory=spec['factorySha'],
        contract=spec['contractDigest'][7:],platform='windows',format='json',binary=digest(binary),checks=checks,
        evaluation=os.environ['GITHUB_SHA'],run=os.environ['GITHUB_RUN_ID'],version=5,scope='adversarial holdout',
        adapter=digest(Path(__file__)),passed=all(v['passed'] for v in checks.values()) if complete else None)
    Path('observations.json').write_text(json.dumps(report,indent=2))
    check(report['passed'] is True,'failed or uncalibrated holdout')
