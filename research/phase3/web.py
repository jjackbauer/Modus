"""Disposable Linux workers. Never interpret a candidate Dev Container definition on the host."""
import hashlib, json, os, re, subprocess, time, uuid
from pathlib import Path

CLASS="rust-web-local"
HERE=Path(__file__).resolve().parent

def require(ok,reason):
    if not ok: raise ValueError(reason)

def run(*cmd,timeout=180,quiet=False):
    started=time.monotonic()
    result=subprocess.run(cmd,stdout=subprocess.PIPE,stderr=subprocess.STDOUT,text=True,timeout=timeout)
    if not quiet: print(cmd[0],cmd[1],round(time.monotonic()-started,2),result.returncode,flush=True)
    if result.returncode:
        raise RuntimeError(result.stdout[-24000:])
    return result.stdout.strip()

def edit(root,name,old,new):
    # A tiny preconditioned operation. The host supplies a fresh regular file tree.
    path=root/name
    require(re.fullmatch(r'[A-Za-z0-9_/-]+\.rs',name) and not name.startswith('/') and
            not any(p.is_symlink() for p in (path,*path.parents)) and path.is_file()
            and path.stat().st_nlink==1 and root.resolve() in path.resolve().parents,'denied')
    text=path.read_text()
    require(old and text.count(old)==1,'patch mismatch')
    path.write_text(text.replace(old,new))

def digest(path): return hashlib.sha256(path.read_bytes()).hexdigest()

class Worker:
    def __init__(self,root,port):
        self.root=root.resolve()
        self.name='web-'+uuid.uuid4().hex
        self.volume=self.name+'-data'
        self.port=port
        self.cid=None

    def up(self):
        run('docker','volume','create','--label','owner='+self.name,self.volume)
        config={'name':self.name,'image':'modus-web:trial','remoteUser':'worker','containerUser':'worker',
                'updateRemoteUserUID':False,'workspaceFolder':'/code',
                'workspaceMount':'type=bind,source=${localWorkspaceFolder},target=/code,readonly',
                'mounts':['type=volume,source='+self.volume+',target=/data'],
                'runArgs':['--name='+self.name,'--network=none','--cap-drop=ALL','--security-opt=no-new-privileges',
                           '--memory=2g','--cpus=2','--pids-limit=256']}
        # Only factory-authored lifecycle configuration reaches the CLI.
        dest=self.root/'.devcontainer'
        dest.mkdir()
        (dest/'devcontainer.json').write_text(json.dumps(config))
        result=run('devcontainer','up','--workspace-folder',str(self.root),'--skip-post-create')
        self.cid=json.loads(result.splitlines()[-1])['containerId']
        row=json.loads(run('docker','inspect',self.cid))[0]
        require(row['Name']=='/'+self.name and row['HostConfig']['NetworkMode']=='none'
                and {m['Destination'] for m in row['Mounts']}=={'/code','/data'}
                and all((m['Destination']=='/code' and not m['RW'] and m['Source']==str(self.root))
                        or (m['Destination']=='/data' and m['Name']==self.volume) for m in row['Mounts'])
                and self.exec('id','-u')=='15001','unsafe worker')
        self.image=row['Image']

    def exec(self,*cmd):
        return run('docker','exec','-u','worker','-w','/code',self.cid,*cmd)

    def build(self):
        self.exec('cargo','build','--frozen','-p','server')
        self.exec('cargo','build','--frozen','--target','wasm32-unknown-unknown','-p','client')
        self.exec('cargo','test','--frozen','-p','server')
        return [line.split()[0] for line in self.exec('sha256sum','/tmp/build/debug/server','/tmp/build/wasm32-unknown-unknown/debug/client.wasm').splitlines()]

    def start(self):
        run('docker','exec','-d','-u','worker','-e','PORT='+str(self.port),self.cid,'/tmp/build/debug/server')

    def kill(self):
        self.exec('pkill','-KILL','-x','server')
        # Restart the namespace as well, to eliminate old listeners and memory.
        run('docker','restart','-t','1',self.cid)

    def probe(self,mode,delta=0):
        return json.loads(run('docker','run','--rm','--network=container:'+self.cid,'--cap-drop=ALL',
                        '--security-opt=no-new-privileges','--memory=1g','--pids-limit=256',
                        'modus-browser:trial',mode,str(self.port),str(delta),timeout=60,quiet=True))

    def close(self):
        rows=run('docker','ps','-aq','--filter','name=^/'+self.name+'$')
        if rows: run('docker','rm','-f',self.name)
        if run('docker','volume','ls','-q','--filter','label=owner='+self.name)==self.volume:
            run('docker','volume','rm',self.volume)
