"""Use a temporary, non-administrator local account only on disposable hosted VMs."""
import ctypes as c
from ctypes import wintypes as w
import time, json, os, runpy, secrets, shutil, subprocess, sys, tempfile
from pathlib import Path
from recover import HERE, digest, check, load

class Start(c.Structure):
    _fields_=[('cb',w.DWORD),('reserved',w.LPWSTR),('desktop',w.LPWSTR),('title',w.LPWSTR),
              ('numbers',w.DWORD*8),('show',w.WORD),('count',w.WORD),('pointer',c.c_void_p),('stdio',w.HANDLE*3)]
class Info(c.Structure):
    _fields_=[('process',w.HANDLE),('thread',w.HANDLE),('pid',w.DWORD),('tid',w.DWORD)]

class Child:
    def __init__(self,binary,home,user,password):
        start=Start()
        start.cb=c.sizeof(start)
        pi=Info()
        env=dict(HOME=home,USERPROFILE=home,APPDATA=home,LOCALAPPDATA=home,TEMP=home,TMP=home,
                 SystemRoot=os.environ['SystemRoot'],PATH=os.environ['SystemRoot']+'\\System32')
        block=c.create_unicode_buffer(''.join(k+'='+str(v)+'\0' for k,v in sorted(env.items(),key=lambda p:p[0].upper())))
        create=c.WinDLL('advapi32',use_last_error=True).CreateProcessWithLogonW
        create.argtypes=[w.LPCWSTR,w.LPCWSTR,w.LPCWSTR,w.DWORD,w.LPCWSTR,w.LPWSTR,w.DWORD,
                         c.c_void_p,w.LPCWSTR,c.POINTER(Start),c.POINTER(Info)]
        if not create(user,'.',password,0,str(binary),None,0x400,block,str(home),c.byref(start),c.byref(pi)):
            raise c.WinError(c.get_last_error())
        self.kernel=c.WinDLL('kernel32',use_last_error=True)
        self.handle=w.HANDLE(pi.process)
        self.kernel.CloseHandle(w.HANDLE(pi.thread))
        self.pid=pi.pid
    def poll(self):
        code=w.DWORD()
        if not self.kernel.GetExitCodeProcess(self.handle,c.byref(code)): raise c.WinError(c.get_last_error())
        return None if code.value==259 else code.value
    def kill(self):
        if self.poll() is None: self.kernel.TerminateProcess(self.handle,1)
    terminate=kill
    def wait(self,timeout=5):
        if self.kernel.WaitForSingleObject(self.handle,int(timeout*1000))!=0: raise TimeoutError()
        return self.poll()
    def __del__(self):
        if hasattr(self,'handle'): self.kernel.CloseHandle(self.handle)

def acl(path,*args):
    subprocess.run(['icacls',path,*args],check=True,stdout=subprocess.DEVNULL)

def replay(binary,expected,fmt,extended=False,records=None):
    check(os.environ.get('RUNNER_ENVIRONMENT')=='github-hosted' and digest(binary)==expected,'runner or binary')
    user='Probe'+secrets.token_hex(4)
    password='Aa2!'+secrets.token_hex(18)
    class LocalUser(c.Structure):
        _fields_=[('name',w.LPWSTR),('password',w.LPWSTR),('age',w.DWORD),('priv',w.DWORD),
                  ('home',w.LPWSTR),('comment',w.LPWSTR),('flags',w.DWORD),('script',w.LPWSTR)]
    info=LocalUser(user,password,0,1,None,None,0x201,None)
    net=c.WinDLL('netapi32')
    status=net.NetUserAdd(None,1,c.byref(info),None)
    if status: raise c.WinError(status)
    try:
        acl(str(Path.cwd()),'/deny',user+':(OI)(CI)F')
        with tempfile.TemporaryDirectory(ignore_cleanup_errors=True,dir=os.environ['SystemDrive']+'\\') as tmp:
            folder=Path(tmp)
            exe=folder/'program.exe'
            shutil.copyfile(binary,exe)
            acl(tmp,'/inheritance:r','/grant:r','*S-1-5-32-544:(OI)(CI)F','*S-1-5-18:(OI)(CI)F',user+':(OI)(CI)RX')
            focus=runpy.run_path(str(HERE.parents[1]/'WIP/Wip.Factory.Host/Factory/desktop_gui.py'))['focused']
            def launch(home):
                acl(home,'/grant:r',user+':(OI)(CI)M')
                app=Child(exe,home,user,password)
                # Console-subsystem GUI executables can reject WaitForInputIdle.
                try:
                    app._factory_index=0
                    app._factory_stderr=os.devnull
                    app._factory_streams=()
                    focus(app)
                    time.sleep(.65)
                    previous=focus(app)
                    for _ in range(12):
                        time.sleep(.2)
                        current=focus(app)
                        if previous==current: break
                        previous=current
                    else: raise RuntimeError('window never settled')
                    check(app.poll() is None,'early exit')
                    return app
                except BaseException:
                    app.kill()
                    app.wait()
                    raise
            if records:
                driver=runpy.run_path(str(HERE.parents[1]/'WIP/Wip.Factory.Host/Factory/desktop_gui.py'))
                checks=records(driver,launch,folder)
                check(digest(exe)==expected,'record probe drift')
                return dict(binary=expected,checks=checks)
            probe=runpy.run_path(str(HERE.parent/'integrity/daymark.py'))['probe']
            result=probe(exe,legacy_tsv=fmt=='tsv',launcher=launch,profiles=folder)
            if extended:
                from writer import test_writers
                try:
                    driver=runpy.run_path(str(HERE.parents[1]/'WIP/Wip.Factory.Host/Factory/desktop_gui.py'))
                    observation=test_writers(driver,launch,folder,fmt)
                except Exception as exc:
                    import traceback
                    traceback.print_exc()
                    observation=dict(passed=None,error=type(exc).__name__)
                result['checks']['concurrent']=observation
            check(digest(exe)==expected==result['binary'],'drift')
            return result
    finally:
        check(net.NetUserDel(None,w.LPCWSTR(user))==0,'account cleanup')

if __name__=='__main__':
    spec=load(sys.argv[1])
    result=replay(Path(sys.argv[2]),spec['windows'],spec['format'])
    result.update(evaluation=os.environ['GITHUB_SHA'],run=os.environ['GITHUB_RUN_ID'],platform='windows',
                  product=spec['product'],tree=spec['tree'],contract=spec['contract'],adapter=digest(Path(__file__)))
    Path('observations.json').write_text(json.dumps(result,indent=2))
    check(result['checks']['control']['passed'] and not result['checks']['corrupt']['passed']
          and not result['checks']['denied']['passed'],'historical calibration')
