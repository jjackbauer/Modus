"""Turn one attributable proposal into an inert staging directory. Does not run candidate code."""
import argparse,json,hashlib,os
from pathlib import Path
from governance import digest,fileset,approved
from web import require

def apply(req,out,run,revision,folder):
    require(out['run']==run and out['factory']==revision and out['contract']==req['digest'],'identity')
    review=out['artifacts']['review']
    quarantined=(out['state']=='hold' and review.get('approve') is False and review.get('blockers')
        and any(e['kind']=='generated' and e['role']=='delivery-review' and e['artifact']==digest(review)
                for e in out['events']))
    require(req['event']=='implement' and (quarantined or out['state'] in ('review-veto','build-pending')),'missing review')
    require(out['accepted'] is False,'diagnostics only')
    require(digest(req['files'])==req['base'],'baseline')
    approved(req['planning']['artifacts'])
    proposal=out['artifacts']['proposal']
    events=out['events']
    generated=[e for e in events if e['kind']=='generated' and e['role'] in ('implementation','test-engineering')]
    source=[e for e in events if e['kind']=='source-proposed']
    original=proposal
    if req.get('exactEdits'):
        from edits import expand
        original=out['artifacts']['edits']
        require(expand(req['files'],original)==proposal,'edit mismatch')
    require(len(generated)==len(source)==1 and generated[0]['artifact']==digest(original),'model attribution')
    rows=[json.loads(l) for l in out['ledger'].splitlines()]
    head='0'*64
    for row in rows:
        require(head==row['previous'] and digest([head,row['data']])==row['digest'],'ledger chain')
        head=row['digest']
    require(head==out['usage']['head'] and
            rows[2*generated[0]['session']]['data']['result']==digest(original),'session identity')
    require(all(k.split('/')[-1].lower()!='cargo.lock' for k in proposal['files']),'managed lockfile')
    files=req['files']|proposal['files']
    fileset(files)
    require(source[0]['work']==req['work'] and source[0]['base']==req['base'] and
            source[0]['files']==digest(files),'source mismatch')
    folder.mkdir(mode=0o700,exist_ok=False)
    for name,text in files.items():
        path=folder/name
        path.parent.mkdir(parents=True,exist_ok=True)
        with path.open('xb') as f: f.write(text.encode())
        if text.startswith('#!'): path.chmod(0o755)
    return dict(sha256=digest(files),run=run,revision=revision,work=req['work'],files=len(files),status=out['state'])

if __name__=='__main__':
    p=argparse.ArgumentParser()
    for n in ['request','response','run','revision','folder']: p.add_argument(n)
    a=p.parse_args()
    print(json.dumps(apply(json.loads(Path(a.request).read_bytes()),json.loads(Path(a.response).read_bytes()),
                           a.run,a.revision,Path(a.folder))))
