"""Reconstruct only allowlisted products and approved assets. Never consume the control."""
import hashlib, json, shutil, subprocess, tarfile, sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
def digest(p):
    return hashlib.sha256(p.read_bytes()).hexdigest()

def check(condition, why):
    if not condition:
        raise ValueError(why)

def load(key):
    return json.loads((HERE/'fixtures.json').read_bytes())[key]

def recover(key, archive, repo, control):
    spec = load(key)
    def git(*args):
        return subprocess.check_output(['git','-C',str(repo),*args]).decode().strip()
    check(not repo.exists(), 'new destination required')
    source = archive/spec['input']
    check(digest(source)==spec['hash'], 'source identity')
    check(digest(archive/'contract.json')==spec['contract'], 'contract identity')
    if source.suffix=='.bundle':
        subprocess.run(['git','-c','core.autocrlf=false','clone','--single-branch','-b','main',str(source),str(repo)], check=True)
        check(git('rev-parse','HEAD')==spec['product'], 'revision')
        git('remote','remove','origin')
    else:
        with tarfile.open(source) as t:
            check(t.pax_headers['comment']==spec['product'], 'archive revision')
            t.extractall(repo,filter='data')
        git('init','-b','main')
        git('config','core.autocrlf','false')
        git('add','.')
        git('-c','user.name=Snapshot','-c','user.email=snapshot@example.invalid','commit','-qm','Import '+spec['product'])
    git('config','core.autocrlf','false')
    check(git('rev-parse','HEAD^{tree}')==spec['tree'] and not git('status','--porcelain'), 'tree')
    design=archive/spec['design']
    check(digest(design)==spec['approval'], 'design drift')
    cache=control/'desktop-design'
    cache.mkdir(parents=True)
    shutil.copyfile(design,cache/design.name.removeprefix('design-'))
    return dict(**spec,baseline=git('rev-parse','HEAD'))

if __name__=='__main__':
    print(json.dumps(recover(sys.argv[1],*map(Path,sys.argv[2:]))))
