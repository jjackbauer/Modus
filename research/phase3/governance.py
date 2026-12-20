"""Authority checks shared by the dispatch broker and private source materializer."""
from pathlib import PurePosixPath
import re,hashlib,json
from web import require

def enc(value):
    return json.dumps(value,sort_keys=True,separators=(',',':'),ensure_ascii=False)
def digest(value):
    return hashlib.sha256(enc(value).encode()).hexdigest()

def approved(design):
    record=design['reviews'][-1]
    require(design['approved']==digest(record['design'])==record['digest'],'design changed')
    require(set(record['votes'])=={'strategic','tactical','review'} and
        all(v['approve'] is True and v['evidence'] and v['blockers']==[] for v in record['votes'].values()),'design veto')
    return record['design']

MAX_FILE_BYTES=100000

def fileset(files):
    require(type(files)==dict and 0<len(files)<=160,'file batch')
    for p,s in files.items():
        require(re.fullmatch(r'[a-zA-Z0-9_./+-]{1,180}',p) and str(PurePosixPath(p))==p and
                not p.startswith('/') and all(f not in ('.','..','.git','.github','.ssh','.env','.gitmodules','.gitattributes','target','study') for f in p.lower().split('/'))
                and type(s)==str and '\0' not in s,'unsafe path or payload')
        require(len(s.encode())<=MAX_FILE_BYTES,'file byte limit')
    names={p.lower() for p in files}
    require(len(names)==len(files) and not any(str(q).lower() in names for p in files for q in PurePosixPath(p).parents),'path collision')

def milestone(work,request):
    item=next((w for w in work[1:-1] if w['id']==request['work']),None)
    require(item is not None,'not implementable')
    verified=request.get('verified')
    require(type(verified) is list and all(type(k) is str for k in verified),'verified list')
    done=set(verified)
    require(len(done)==len(verified) and item['id'] not in done,'ambiguous completion')
    # The contract parser checks topological order. Validate the whole claimed
    # history, including independent branches, before spending a session.
    known=set()
    for node in work:
        if node['id'] in done or node is item:
            require(set(node.get('requires',()))<=known,'prerequisite')
        if node['id'] in done:
            known.add(node['id'])
    require(done==known,'unknown completion')
    return item

def route(history,entry):
    routes={'design':'designer','requirements':'analyst','architecture':'architect','provider':'operator',
            'environment':'runner','test':'test-engineering','oracle':'evaluation','tooling':'factory',
            'orchestration':'factory','resource':'budget','agent':'factory','context':'factory',
            'product':'implementation'}
    require(entry['origin'] in routes and entry['proof'] and entry['hypothesis'],'diagnosis required')
    same=[e for e in history if (e['case'],e['invariant'])==(entry['case'],entry['invariant'])]
    if same:
        require(entry.get('refutes')==same[-1]['hypothesis'] and
                entry['hypothesis'] not in [e['hypothesis'] for e in same] and
                entry['intervention']!=same[-1]['intervention'],'stagnation')
    return routes[entry['origin']]

def compare(best,candidate):
    require(all(best[k]==candidate[k] for k in ['contract','evaluator','scope']),'incomparable')
    universe=set(best['scope'])
    require(universe and all(set(x['results'])==universe and set(x['results'].values())<=
            {'pass','fail','unknown'} and x['controls'] is True for x in [best,candidate]),'coverage')
    rank={'fail':0,'unknown':0,'pass':1}
    changes=[(best['results'][c],candidate['results'][c]) for c in universe]
    lost=[c for c in universe if best['results'][c]=='pass' and candidate['results'][c]!='pass']
    uncertain=any(a!=b and 'unknown' in [a,b] and b!='pass' for a,b in changes)
    return {'regressions':sorted(lost),'advance':not lost and not uncertain and any(rank[b]>rank[a] for a,b in changes)}
