"""Run after both readers exit, in a separate job with read-only workflow permissions."""
import json, os, sys
from pathlib import Path
from recover import HERE, check, digest
from progress import reduce
from govern import finding, directive

def decide(pin,paths,run,evaluator,linux_hash):
    spec=dict(product=pin['mergedSha'],tree=pin['mergedTreeSha'],factory=pin['factorySha'],
              contract=pin['contractDigest'].removeprefix('sha256:'),block=pin.get('block',pin['runId']),receipts={})
    spec['version']=pin.get('version',2)
    evidence={}
    for platform,path in paths.items():
        if not path.exists(): continue
        r=json.loads(path.read_bytes())
        check(r['run']==run and r['production']==pin['runId'] and r['factory']==pin['factorySha']
              and r['format']==pin['format'] and r['version']==spec['version'] and spec['version'] in (2,3,4,6,7,8),'cross-run report')
        binary=pin['windowsBinarySha256'] if platform=='windows' else linux_hash
        spec['receipts'][platform]=dict(digest=digest(path),binary=binary,evaluation=evaluator)
        evidence[platform]=path
    s=reduce([],spec,evidence)
    rows=[]
    unresolved=[]
    for fail in s['D']:
        platform,name=fail.split('/')
        report=json.loads(evidence[platform].read_bytes())
        case=report['checks']['control' if name=='schema' else name]
        code='schema' if name=='schema' else None
        if name in ('unreadable','version','truncated','corrupt') and case.get('preservedAtFault') is False:
            code='read'
        elif name in ('denied','missingTemporary','partialWrite','replaceFailure'):
            code='write'
        elif name=='concurrent' and case.get('priorRetained') is False:
            code='concurrent'
        elif name=='idLimit' and case.get('unique') is False and case.get('reloadError') is True:
            code=name
        elif name=='futureRecord' and case.get('copied') is True:
            code='propagation'
        elif name=='futureRecord' and case.get('originalRetained') is False and case.get('created') is True:
            code=name
        if code:
            rows.append(finding(spec,code,digest(evidence[platform]),fail))
        else:
            unresolved.append(fail)
    gate='evaluation-review' if unresolved or s['U'] else 'implementation' if rows else 'remaining-release-gates'
    unique={r['code']:r for r in rows}
    brief=directive(spec,list(unique.values())) if gate=='implementation' else None
    return dict(state=s,findings=rows,route=gate,unresolved=unresolved,brief=brief,
                nativeRejected=bool(s['D']),independentAcceptance=None)

if __name__=='__main__':
    pin=json.loads(os.environ['MODUS_PIN'])
    pin.setdefault('version',3)
    decision=decide(pin,{k:Path('evidence')/('independent-'+k)/'observations.json' for k in ['windows','linux']},
                    os.environ['GITHUB_RUN_ID'],os.environ['GITHUB_SHA'],os.environ.get('BINARY'))
    Path('decision.json').write_text(json.dumps(decision,indent=2))
    print('Route',decision['route'],'properties',len(decision['state']['V']),'failures',len(decision['state']['D']))
    check(decision['route']=='remaining-release-gates','native qualification blocked')
