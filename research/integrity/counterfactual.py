"""Manual research control. Never count it as an autonomous delivery."""
from pathlib import Path
import hashlib
import json
import os
import runpy
import shutil
import subprocess
import sys

root=Path.cwd()
here=Path(__file__).resolve().parent
repo=root/'product'
results=root/'out'
results.mkdir(exist_ok=True)
release=repo/'target/release'/('daymark.exe' if os.name=='nt' else 'daymark')


def cmd(*args):
    return subprocess.check_output(args,cwd=repo,timeout=480).decode().strip()


def mutate(label,statement):
    src=repo/'src/main.rs'
    old=src.read_text()
    if old.count(statement)!=1:
        raise ValueError('mutation location drift')
    try:
        src.write_text(old.replace(statement,'// rollback removed by evaluator'))
        test=subprocess.run(['cargo','test','--locked'],cwd=repo,timeout=420,capture_output=True)
        result='survived' if test.returncode==0 else 'killed' if b'production_adapter_rolls_back_failed_writes_and_blocks_corruption ... FAILED' in test.stdout else 'invalid'
        print(label,result,flush=True)
        if result=='invalid':
            print(test.stdout[-800:],test.stderr[-800:])
        return result
    finally:
        src.write_text(old)


def build():
    bundle=root/'base/delivered.bundle'
    if hashlib.sha256(bundle.read_bytes()).hexdigest()!='db62d0ee622a34239d79fcd1b75f94fbd1267f5db2d9f83f407435ec2b2399ac':
        raise ValueError('artifact mismatch')
    subprocess.run(['git','-c','core.autocrlf=false','clone','-b','main',str(bundle),'product'],check=True)
    cmd('git','config','core.autocrlf','false')
    if cmd('git','rev-parse','HEAD')!='ac3da4f93f43750b592e414d266f5be1123424cc':
        raise ValueError('unexpected commit')
    cmd('cargo','test','--locked','--quiet')
    before=mutate('generated','                        model = staged;')
    cmd('git','restore','src/main.rs')
    patch=root/'normalized.patch'
    patch.write_bytes((here/'rollback.patch').read_bytes().replace(b'\r\n',b'\n'))
    cmd('git','apply','--index',str(patch))
    expected=(here/'control-tree.txt').read_text().strip()
    if cmd('git','write-tree')!=expected:
        raise ValueError('control tree mismatch')
    print(cmd('cargo','test','--locked','--quiet'))
    after=mutate('repaired','*model = staged;')
    cmd('git','restore','src/main.rs')
    (results/'mutation.json').write_text(json.dumps(dict(before=before,after=after,tree=expected)))
    if before!='survived' or after!='killed':
        raise ValueError('rollback attribution failed')
    cmd('cargo','build','--release','--locked','--quiet')
    cmd('git','diff','--exit-code')


def evaluate():
    digest=hashlib.sha256(release.read_bytes()).hexdigest()
    report=runpy.run_path(str(here/'daymark.py'))['probe'](release)
    (results/'faults.json').write_text(json.dumps(report,indent=2))
    plan=json.loads((root/'base/contract.json').read_bytes())
    delivery=json.loads((root/'base/delivery.json').read_bytes())
    approved=json.loads((root/'base/windows'/delivery['windowsEvidence']/'approved.json').read_bytes())
    if approved['Digest']!=delivery['designDigest'] or 'sha256:'+hashlib.sha256((repo/'src/daymark.rs').read_bytes()).hexdigest()!=approved['SourceHash']:
        raise ValueError('changed UI')
    approved.update(phase='manual-control',Head=(here/'control-tree.txt').read_text().strip(),
                    priority=json.loads((root/'base/delivery-qa.json').read_bytes())['choice'])
    (results/'approved.json').write_text(json.dumps(approved))
    driver=root/'WIP/Wip.Factory.Host/Factory/desktop_gui.py'
    subprocess.run([sys.executable,'-I',str(driver),str(release),str(results),'visual'],
        input=json.dumps(plan['desktop']).encode(),timeout=240,check=True)
    if not report['passed'] or report['binary']!=digest or hashlib.sha256(release.read_bytes()).hexdigest()!=digest:
        raise ValueError('fault or executable identity failure')
    shutil.copy2(release,results/release.name)


if __name__=='__main__':
    {'build':build,'evaluate':evaluate}[sys.argv[1]]()
