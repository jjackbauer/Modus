"""Turn one attributable proposal into an inert staging directory. Does not run candidate code."""
import argparse,json,hashlib,os
from pathlib import Path
from governance import digest,fileset,approved
from web import require

def verify_source(out,rows,original,scope=None,*,parent=None):
    """A digest alone cannot establish who produced a change or in what order."""
    events=out['events']
    generation=[i for i,e in enumerate(events) if e['kind']=='generated'
                and e['role'] in ('implementation','test-engineering')]
    sources=[i for i,e in enumerate(events) if e['kind']=='source-proposed']
    if any(e['kind']=='review-resumed' for e in events):
        from continuation import bind
        bind(parent,out,original,scope)
        return
    require(len(generation)==len(sources)==1 and generation[0]<sources[0],'source order')
    event=events[generation[0]]
    session=event['session']
    require(type(session) is int and 0<session and session*2<len(rows),'source session')
    start=rows[session*2-1]['data']
    finish=rows[session*2]['data']
    require(start.get('event')=='reserve' and start.get('role')==event['role'] and
            start.get('id')==session==finish.get('id') and finish.get('event')=='finish'
            and finish.get('status')=='succeeded' and
            finish.get('result')==event['artifact']==digest(original),'unbound source')
    if scope is not None:
        require(all(any(path==s or (s.endswith('/') and path.startswith(s))
                        for s in scope['owned']) for path in out['artifacts']['proposal']['files']),
                'source outside ownership')

def verify_review(out,rows):
    """Bind the recorded decision to the successful reviewer session before staging."""
    review=out['artifacts']['review']
    events=out['events']
    positions=[i for i,e in enumerate(events) if e['kind']=='generated'
               and e['role']=='delivery-review']
    sources=[i for i,e in enumerate(events) if e['kind']=='source-proposed']
    require(len(sources)==len(positions)==1 and sources[0]<positions[0],'review order')
    event=events[positions[0]]
    session=event['session']
    require(type(session) is int and 0<session and session*2<len(rows),'review session')
    start=rows[session*2-1]['data']
    finish=rows[session*2]['data']
    require(start.get('event')=='reserve' and start.get('role')=='delivery-review' and
            start.get('id')==session==finish.get('id') and finish.get('event')=='finish'
            and finish.get('status')=='succeeded' and
            finish.get('result')==event['artifact']==digest(review),'unbound review')
    if out['state']=='build-pending':
        require(review.get('approve') is True and review.get('blockers')==[] and
                events[-1]['kind']=='build-pending','inconsistent positive review')
    else:
        # A hold can retain an incomplete negative review solely for diagnosis.
        require(out['state'] in ('hold','review-veto') and review.get('approve') is False and
                isinstance(review.get('blockers'),list) and review['blockers'],'missing negative review')
        require(out['state']=='hold' or events[-1]['kind']=='review-veto','inconsistent veto')


def apply(req,out,run,revision,folder,*,parent=None):
    require(out['run']==run and out['factory']==revision and out['contract']==req['digest'],'identity')
    require(req['event']=='implement','unexpected event')
    require(out['accepted'] is False,'diagnostics only')
    require(digest(req['files'])==req['base'],'baseline')
    approved(req['planning']['artifacts'])
    proposal=out['artifacts']['proposal']
    events=out['events']
    source=[e for e in events if e['kind']=='source-proposed']
    original=proposal
    if req.get('exactEdits'):
        from edits import expand,creation_scope
        original=out['artifacts']['edits']
        creation_scope(req['files'],original,req.get('scope'))
        require(expand(req['files'],original)==proposal,'edit mismatch')
    rows=[json.loads(l) for l in out['ledger'].splitlines()]
    head='0'*64
    for row in rows:
        require(head==row['previous'] and digest([head,row['data']])==row['digest'],'ledger chain')
        head=row['digest']
    require(head==out['usage']['head'],'ledger head')
    if 'resumeReview' in req:
        require(parent is not None and req['resumeReview']==parent,'missing pinned continuation')
        require(any(e['kind']=='review-resumed' for e in events),'continuation missing')
    verify_source(out,rows,original,req.get('scope'),parent=parent)
    verify_review(out,rows)
    require(all(k.split('/')[-1].lower()!='cargo.lock' for k in proposal['files']),'managed lockfile')
    files=req['files']|proposal['files']
    fileset(files)
    require(source[0]['work']==req['work'] and source[0]['base']==req['base'] and
            source[0]['files']==digest(files),'source mismatch')
    # Detached language check, including proposals from the C# host.
    from implement import check_python_edits
    check_python_edits(req['files'], proposal['files'])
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
