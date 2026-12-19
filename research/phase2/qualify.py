"""A separate reader checks actual captured release identity before visual review."""
import json, os, sys
from pathlib import Path
from recover import check, digest
from seal import pin
from decision import decide

def read(path): return json.loads(path.read_bytes())

def qualify(root,run,sha,fmt,*,version=None):
    source=root/'operator-ui-probe-evidence'
    linux=root/'native-linux-delivery-evidence'
    replay=os.environ.get('MODUS_REAUDIT_SHA256')
    if replay:
        check(digest(source/'delivery.json')==replay,'unbound supplemental delivery')
        spec=read(Path(__file__).with_name('reaudit.json'))
        expected=pin(read(source/'delivery.json'),fmt,spec['runId'],spec['factorySha'])
        check(spec==dict(expected,version=4),'pin mismatch')
    else:
        spec=pin(read(source/'delivery.json'),fmt,run,sha)
        spec['version']=version if version is not None else (8 if fmt=='json' else 4)
    proof=read(linux/'linux-proof.json')
    check(proof['runId']==spec['runId'] and proof['verifierSha']==sha and proof['verifierRun']==run and
          all(proof[k]==spec[k] for k in ('factorySha','mergedSha','mergedTreeSha','contractDigest','windowsBinarySha256')),
          'inconsistent release identity')
    elf=digest(linux/'native-executable/daymark')
    check(elf==proof['binarySha256'] and digest(source/'native-executable/windows/daymark.exe')==spec['windowsBinarySha256']
          and digest(source/'delivered.bundle')==spec['bundleSha256'] and
          'sha256:'+digest(source/'contract.json')==spec['contractDigest'],'release bytes changed')
    decision=decide(spec,{k:root/('independent-'+k)/'observations.json' for k in ['windows','linux']},run,sha,elf)
    check(decision==read(root/'governed-decision/decision.json') and decision['route']=='remaining-release-gates',
          'release not cleared by independent observations')
    verification=read(linux/'rollback-mutations.json')
    check(verification['outcome']=='killed' and verification['sites'] and all(s['result']=='killed' and s['witnesses']
          for s in verification['sites']),'no connected rollback witness, requires equivalent mutation')
    return dict(run=run,revision=sha,product=spec['mergedSha'],linux=elf,windows=spec['windowsBinarySha256'],route='visual-review')

if __name__=='__main__':
    print(json.dumps(qualify(Path('qualification'),os.environ['GITHUB_RUN_ID'],os.environ['GITHUB_SHA'],os.environ['STORAGE'])))
