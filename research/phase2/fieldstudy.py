"""Observed legacy context exposure and intervention inventory, separate from the Phase II learning ledger."""
from pathlib import Path
import hashlib,sys,json,statistics
from collections import defaultdict,Counter
from recover import HERE,check,digest
from report import build

def analyze(root):
    source=build()['current']
    lessons=defaultdict(Counter)
    contexts=defaultdict(list)
    sessions=[]
    changes=[]
    for row in source:
        if not row['sessions']: continue
        op=root/row['run']/'operator'
        check(digest(op/'trial.json')==row['trialHash'],'trial drift')
        index={hashlib.sha256(s['id'].encode()).hexdigest():s for s in row['sessions']
               if s['kind']=='session' and s['role']=='factory.implementations-analyst'}
        exposure=defaultdict(list)
        for f in sorted((op/'lesson-use').glob('*.json')):
            use=json.loads(f.read_bytes())
            key=use['session']
            check(key in index and type(use['hits']) is bool,'unbound legacy lesson')
            check(use['Id'] not in [x['id'] for x in exposure[key]],'duplicate exposure')
            exposure[key].append(dict(id=use['Id'],version=use['Version'],receipt=digest(f),
                 match=use['hits'],scripts=len(use['scripts'])))
            lessons[use['Id']].update(dict(injected=1,located=int(use['hits']),scripts=len(use['scripts'])))
        for key,s in index.items():
            sessions.append(dict(run=row['run'],session=key,outcome=s['outcome'],exposure=exposure[key]))
            ctx=next((c for c in row.get('context',[]) if c['session']==s['id']),None)
            if ctx:
                obs=ctx['observations']
                check(sum(x['Input'] for x in obs)==s['input'] and sum(x['Output'] for x in obs)==s['output'],'usage drift')
                contexts[ctx['treatment']+'/'+s['outcome']].append(obs)
        strategy=op/'remediation.jsonl'
        if strategy.exists():
            for line in strategy.read_bytes().splitlines():
                c=json.loads(line)
                changes.append(dict(run=row['run'],**{k:c.get(k) for k in ('allowed','kind','attempt','strategy','rationale','streak')}))
    def describe(cs):
        return dict(sessions=len(cs),requests=sum(map(len,cs)),firstMedian=statistics.median(c[0]['Input'] for c in cs),
            lastMedian=statistics.median(c[-1]['Input'] for c in cs),requestSeconds=sum(x['Milliseconds'] for c in cs for x in c)/1000)
    return dict(legacyExposure=lessons,context={k:describe(v) for k,v in contexts.items()},
        sessionCount=len(sessions),withLegacyContext=sum(bool(s['exposure']) for s in sessions),
        usageIsNotEstablished=True,causalTransfer=None,interventions=changes,sessions=sessions)
if __name__=='__main__':
    study=analyze(Path(sys.argv[1]))
    (HERE/'fieldstudy.json').write_text(json.dumps(study,indent=2)+'\n')
    print({k:v for k,v in study.items() if k not in ('sessions','interventions')})
    print(Counter(x['strategy'] for x in study['interventions']))
