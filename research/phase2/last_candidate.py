"""Check the fixed and adversarial protocols against the same rejected source."""
from pathlib import Path
import json,sys,struct,hashlib
from recover import HERE,check,digest
from account import read
from govern import finding

def contrast(base,ids):
    left,right=[(base/run/'windows-rebuild/daymark.exe').read_bytes() for run in ids]
    check(len(left)==len(right),'different image lengths')
    offsets=[i for i,(x,y) in enumerate(zip(left,right)) if x!=y]
    for body in [left,right]:
        pe=struct.unpack_from('<I',body,60)[0]
        check(body[pe:pe+4]==b'PE\0\0' and pe+8==272,'unexpected PE header')
        stamp=body[pe+8:pe+12]
        check(all(body[n:n+4]==stamp for n in (822036,822064,822092)) and
              body[829692:829696]==b'RSDS','unverified debug metadata')
    # This describes one specific comparison. Exact byte equality remains mandatory for a release.
    check(set(offsets)=={272,822036,822064,822092,*range(829696,829712)},'unexpected differences')
    return dict(differentBytes=len(offsets),windowsOffsets=offsets,scope='COFF and debug timestamps and CodeView GUID')

def compare(base,ids):
    spec=read(HERE/'candidate.json')
    report=read(HERE/'evidence/50464466525-rejection.json')
    check(spec['product']==report['candidate'] and spec['hash']==report['archive'],'wrong snapshot')
    cases={}
    binaries={}
    findings=[]
    for version,run in enumerate(ids,7):
        row,=[r for r in read(base/'index.json') if str(r['id'])==run]
        checks={}
        for platform,n in [('windows',10),('linux',17)]:
            test=base/run/('independent-'+platform)
            path=test/'observations.json'
            r=read(path)
            binary=base/run/(platform+'-rebuild')/('daymark.exe' if platform=='windows' else 'daymark')
            for folder in [test,binary.parent]:
                meta,=[item for item in row['artifacts'] if item['name']==folder.name]
                check('sha256:'+digest(folder/'archive.zip')==meta['digest'],'archive mismatch')
            check(r['binary']==digest(binary) and r['factory']==spec['factory'] and r['version']==version
                  and r['platform']==platform and r['evaluation']==row['sha'] and r['run']==run
                  and r['production']==spec['run'] and r['scope']=='unreleased-candidate'
                  and all(spec[k]==r[k] for k in ['product','tree','contract','format']),'wrong observation')
            binaries.setdefault(platform,[]).append(r['binary'])
            check(r['checks']['control']['passed'] is True and len(r['checks'])==n,'uncalibrated')
            if platform=='windows':check(r['recordControl']['passed'] is True,'secondary control')
            expected=HERE/'evidence'/(run+'-'+platform+'.json')
            check(digest(expected)==digest(path),'observation mismatch')
            checks.update({platform+'/'+k:v['passed'] for k,v in r['checks'].items()})
            if r['checks']['futureRecord'].get('copied') is True:
                findings.append(finding(spec,'propagation',digest(path),platform+' create a separate task and reopen'))
        cases[run]=dict(revision=row['sha'],version=version,verified=sum(v is True for v in checks.values()),
            failed=sorted(k for k,v in checks.items() if v is False),unknown=sorted(k for k,v in checks.items() if v is None))
    original=dict(id=1,title='original',project='garden',date='2031-04-22',priority='high',done=False,
                  notes='retain this user note',schemaVersion=2)
    copied=dict(original,id=2,title='fresh')
    fingerprint=hashlib.sha256(json.dumps([original,copied],sort_keys=True,indent=2).encode()).hexdigest()
    check(all(read(base/run/('independent-'+platform)/'observations.json')['checks']['futureRecord']['final']==fingerprint
              for run in ids for platform in ('windows','linux')),'different serialized store')
    return dict(windowsComparison=contrast(base,ids),copiedNoteFingerprint=fingerprint,source=spec,protocols=cases,binaries=binaries,sameBytes=all(len(set(v))==1 for v in binaries.values()),
                findings=findings,accepted=False)
if __name__=='__main__':
    result=compare(Path(sys.argv[1]),sys.argv[2:])
    print(result['protocols'],result['sameBytes'])
    (HERE/'last-candidate.json').write_text(json.dumps(result,indent=2)+'\n')
