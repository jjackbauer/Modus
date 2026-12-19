"""Evaluation job boundary. The build worker never gets verdict storage or model access."""
import json, os, sys, subprocess
from pathlib import Path
from recover import check, digest, HERE

def validate(spec):
    base=Path('incoming')
    m=json.loads((base/'delivery.json').read_bytes())
    for k in ['mergedSha','mergedTreeSha','contractDigest','factorySha','bundleSha256','runId','windowsBinarySha256']:
        check(spec[k]==m[k],k)
    check(m['windowsBinary']=='daymark.exe','unexpected Windows target')
    check('sha256:'+digest(base/'contract.json')==spec['contractDigest'] and
          digest(base/'delivered.bundle')==spec['bundleSha256'],'wrong inputs')
    win=base/'native-executable/windows/daymark.exe'
    check(digest(win)==spec['windowsBinarySha256'],'binary')
    return win

def build(spec):
    validate(spec)
    subprocess.run(['git','clone','--single-branch','-b','main','incoming/delivered.bundle','candidate'],check=True)
    def git(ref):
        return subprocess.check_output(['git','-C','candidate','rev-parse',ref]).decode().strip()
    check(git('HEAD')==spec['mergedSha'] and git('HEAD^{tree}')==spec['mergedTreeSha'],'source')
    subprocess.run(['cargo','build','--locked','--release'],cwd='candidate',check=True)
    binary=Path('candidate/target/release/daymark')
    check(not binary.is_symlink() and binary.is_file(),'single ELF')
    with open(os.environ['GITHUB_OUTPUT'],'a') as f:
        print('binary='+digest(binary),file=f)
    subprocess.run(['cargo','test','--locked','--release','--workspace'],cwd='candidate',check=True)
    subprocess.run(['git','-C','candidate','diff','--exit-code','HEAD'],check=True)

def evaluate(spec,platform):
    report=dict(run=os.environ['GITHUB_RUN_ID'],evaluation=os.environ['GITHUB_SHA'],
                factory=spec['factorySha'],production=spec['runId'],platform=platform,
                product=spec['mergedSha'],tree=spec['mergedTreeSha'],contract=spec['contractDigest'][7:],
                format=spec['format'],scope='diagnostic',version=spec.get('version',3))
    if platform=='windows':
        from windows_user import replay
        report.update(replay(validate(spec),spec['windowsBinarySha256'],spec['format'],extended=True))
        report.update(adapter=digest(HERE/'windows_user.py'),driver=digest(HERE.parent/'integrity/daymark.py'))
        report['supplement']=digest(HERE/'writer.py')
        required=8
        if report['version'] in (7,8):
            from windows_boundary import check_records
            supplementary=replay(validate(spec),spec['windowsBinarySha256'],spec['format'],records=lambda *a:check_records(*a,strict=report['version']==8))['checks']
            check(supplementary['control']['passed'] is True,'record recalibration failed')
            report['recordControl']=supplementary.pop('control')
            report['checks'].update(supplementary)
            report['recordAdapter']=digest(HERE/'windows_boundary.py')
            required+=2
    elif platform=='linux':
        from native import probe, UID, INJECT
        binary=Path('release/daymark').resolve()
        check(digest(binary)==os.environ['EXPECTED_BINARY'],'ELF digest')
        binary.chmod(0o555)
        os.chmod(os.environ['XAUTHORITY'],0o644)
        report.update(binary=digest(binary),checks={},uid=UID,adapter=digest(HERE/'native.py'),
                      shim=digest(HERE/'faults.so'),isolation=digest(HERE/'jail.py'))
        extended=report['version'] in (6,7,8)
        probe(binary,spec['format'],report,explicit_conflict=report['version'] in (4,6,7,8),extended=extended,strict=report['version']==8)
        check(digest(binary)==report['binary'],'binary changed')
        required=8+len(INJECT)+(3 if extended else 0)
    else:
        raise ValueError('platform')
    checks=report['checks']
    complete=len(checks)==required and checks['control']['passed'] is True and all(type(x['passed']) is bool for x in checks.values())
    report['passed']=all(x['passed'] for x in checks.values()) if complete else None
    Path('observations.json').write_text(json.dumps(report,indent=2))
    check(complete,'inconclusive calibration or missing observation')
    check(report['passed'],'rejected by native evaluation')

if __name__=='__main__':
    spec=json.loads(os.environ['MODUS_PIN'])
    if sys.argv[1]=='build': build(spec)
    else: evaluate(spec,sys.argv[1])
