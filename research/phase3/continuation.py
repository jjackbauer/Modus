"""Recover only a held, never-reviewed exact edit. The exporter must pin the
archived parent independently. Neither ledger is spliced or charged twice."""
import json
from governance import digest
from web import require

def one(events,kind,role=None):
    hits=[e for e in events if e['kind']==kind and (role is None or e.get('role')==role)]
    require(len(hits)==1,'ambiguous continuation '+kind)
    return hits[0]

def validate(parent,contract,scope):
    from materialize import verify_source
    require(type(parent) is dict and parent['contract']==contract and parent['accepted'] is False
            and parent['state']=='hold' and parent['scope']==scope and scope,'invalid continuation')
    ev=parent['events']
    require(ev[-1]['kind']=='fault' and ev[-1]['message']=='context bound exceeded'
            and not any(e['kind']=='review-resumed' or
                (e['kind']=='generated' and e['role']!='implementation') for e in ev),'not a pre-review hold')
    rows=[json.loads(s) for s in parent['ledger'].splitlines()]
    h='0'*64
    for r in rows:
        require(r['previous']==h and digest([h,r['data']])==r['digest'],'parent chain')
        h=r['digest']
    require(h==parent['head'] and len(rows) in (3,5) and rows[1]['data']['role']=='implementation','parent sessions')
    if len(rows)==5:
        first,failed,retry,done=[r['data'] for r in rows[1:]]
        require(first.get('event')=='reserve' and first.get('id')==1 and first.get('retryOf') is None
                and failed.get('event')=='finish' and failed.get('id')==1 and failed.get('status')=='failed'
                and str(failed.get('error','')).startswith('record-format')
                and retry.get('role')=='implementation' and retry.get('retryOf')==1
                and retry.get('prefix')==first.get('prefix') and first.get('prefix')
                and one(ev,'generated','implementation')['session']==2,'invalid parent retry')
    verify_source(parent,rows,parent['edits'])
    require(ev.index(one(ev,'source-proposed'))<ev.index(one(ev,'requested','delivery-review')),'parent order')

def resume(request,out,context,event):
    p=request['resumeReview']
    validate(p,out['contract'],request['scope'])
    require(p['run']!=out['run'] and one(p['events'],'requested','implementation')['context']==digest(context),
            'implementation context changed')
    event('review-resumed',parent=p['run'],receipt=digest(p))
    return p['edits']

def check_context(parent,review,candidate):
    require(one(parent['events'],'requested','delivery-review')['context']==review
            and one(parent['events'],'source-proposed')['files']==candidate,'review drift')

def bind(parent,out,original,scope):
    validate(parent,out['contract'],scope)
    ev=out['events']
    marker=one(ev,'review-resumed')
    require(marker['receipt']==digest(parent) and marker['parent']==parent['run']!=out['run']
            and original==parent['edits'] and not any(e['kind']=='generated' and e['role']=='implementation' for e in ev),
            'parent mismatch')
    source=one(ev,'source-proposed')
    prior=one(parent['events'],'source-proposed')
    review=one(ev,'requested','delivery-review')
    require(ev.index(marker)<ev.index(source)<ev.index(review)<ev.index(one(ev,'generated','delivery-review'))
            and all(source[k]==prior[k] for k in ('base','work','files')),'continuation order or source')
    check_context(parent,review['context'],source['files'])
    require(all(any(k==s or (s.endswith('/') and k.startswith(s)) for s in scope['owned'])
                for k in out['artifacts']['proposal']['files']),'continuation ownership')
