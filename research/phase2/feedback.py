"""Prepare one follow-up from a sealed rejection. No direct provider access or repository writes."""
import json, re, sys
from pathlib import Path
from recover import HERE, check, load, digest
from decision import decide

def bind(spec,folder):
    d=spec['evaluation']
    paths={k:folder/(d['run']+'-'+k+'.json') for k in ['windows','linux']}
    verdict=folder/(d['run']+'-decision.json')
    check(digest(verdict)==d['digest'],'decision digest')
    pin=dict(runId=spec['run'],factorySha=spec['factory'],contractDigest='sha256:'+spec['contract'],
             mergedSha=spec['product'],mergedTreeSha=spec['tree'],windowsBinarySha256=spec['windows'],format=spec['format'])
    pin['version']=d.get('version',2)
    calculated=decide(pin,paths,d['run'],d['revision'],spec['linux'])
    check(calculated==json.loads(verdict.read_bytes()) and calculated['route']=='implementation'
          and not calculated['state']['U'] and calculated['state']['D'],'unreproducible or incomplete decision')
    unique={r['code']:r for r in calculated['findings']}
    if 'testFailure' in spec:
        from govern import finding
        proof=folder/(spec['run']+'-tests.log')
        check(digest(proof)==spec['testFailure'] and 'left: "Load error"' in proof.read_text()
              and 'right: "Save error"' in proof.read_text(),'unverified test failure')
        unique['platform']=finding(spec,'platform',digest(proof),'Linux cargo test --release --locked')
    return list(unique.values())

def stage(root,run,folder):
    check(re.fullmatch('[0-9]+',run),'run number')
    for k in ('windows','linux','decision'):
        source=root/run/('governed-decision/decision.json' if k=='decision' else 'independent-'+k+'/observations.json')
        dest=folder/(run+'-'+k+'.json')
        check(not dest.exists() or digest(dest)==digest(source),'receipt collision')
        dest.write_bytes(source.read_bytes())
    linux=json.loads((folder/(run+'-linux.json')).read_bytes())
    production=linux['production']
    check(re.fullmatch('[0-9]+',production),'production number')
    op=root/production/'operator'
    delivery=json.loads((op/'delivery.json').read_bytes())
    parent=json.loads((op/'remediation.json').read_bytes())
    original=load(parent['product'][:7])
    check('evaluation' not in original and original['tree']==parent['tree'] and delivery['baseSha']==parent['baseline']
          and delivery['contractDigest']=='sha256:'+original['contract'] and delivery['runId']==production
          and digest(op/'delivered.bundle')==delivery['bundleSha256'],'unbound parent or follow-up depth exceeded')
    design=op/original['design']
    spec=dict(product=delivery['mergedSha'],tree=delivery['mergedTreeSha'],factory=delivery['factorySha'],
              input='delivered.bundle',hash=delivery['bundleSha256'],contract=original['contract'],format=original['format'],
              design=design.name,approval=digest(design),run=production,windows=delivery['windowsBinarySha256'],
              linux=linux['binary'],ancestor=parent['product'],evaluation=dict(run=run,version=linux['version'],revision=linux['evaluation'],
              digest=digest(folder/(run+'-decision.json'))))
    tests=op.parent/'native/cargo-test.log'
    if tests.exists() and 'test result: FAILED' in tests.read_text():
        dest=folder/(production+'-tests.log')
        check(not dest.exists() or digest(tests)==digest(dest),'log collision')
        dest.write_bytes(tests.read_bytes())
        spec.update(testFailure=digest(tests))
    bind(spec,folder)
    return spec

if __name__=='__main__':
    spec=stage(Path(sys.argv[1]),sys.argv[2],HERE/'evidence')
    path=HERE/'fixtures.json'
    db=json.loads(path.read_bytes())
    key=spec['product'][:7]
    check(key not in db or spec==db[key],'source collision')
    db[key]=spec
    path.write_text(json.dumps(db,indent=2)+'\n')
    print(key,spec['ancestor'],[f['code'] for f in bind(spec,HERE/'evidence')])
