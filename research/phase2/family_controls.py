"""Evaluator calibration, never an application template. No generated binary, model call or acceptance credit."""
from collections import Counter
from pathlib import Path
import copy,json,runpy,subprocess,sys
from recover import HERE,check,digest
from families import inspection,evolution

def maintained(raw,commands,mutant=''):
    # Model the abstract state transitions only. Preserve exact input bytes after rejection.
    try: doc=json.loads(raw)
    except ValueError: return raw,['rejected']
    if isinstance(doc,list):
        doc={'schema':2,'tasks':[dict(x,tags=[],notes='') for x in doc]}
    if doc.get('schema')!=2: return raw,['rejected']
    rows=doc['tasks']
    out=[]
    for cmd in commands:
        op=cmd['action']
        if op=='import':
            new=copy.deepcopy(cmd['document'])
            if len(set(x['id'] for x in new['tasks']))!=len(new['tasks']) and mutant!='duplicates':
                return raw,['rejected']
            doc=new
            rows=doc['tasks']
            out.append('ok')
        elif op=='list': out.append(copy.deepcopy(rows))
        elif op=='annotate':
            key=cmd['id']
            for r in rows:
                if r['id']==key or mutant=='by-title' and r['title']==next(x['title'] for x in rows if x['id']==key):
                    r['notes']=cmd['notes']
                    r['tags']=cmd['tags']
            out.append('ok')
        elif op=='search':
            q=cmd['text'].casefold()
            out.append([r for r in rows if any(q in x.casefold() for x in [r['title'],r['notes'],*r['tags']])])
        elif op=='sort':out.append(sorted(rows,key=lambda x:(x[cmd['by']],x[cmd['tie']])))
        elif op=='export':out.append(copy.deepcopy(doc))
        else:raise ValueError('unknown operation')
    return json.dumps(doc).encode(),out

def inspected(raw,cmd,mutant=''):
    # Separately parse actual text delivered at the adapter boundary.
    invalid=0
    matches=[]
    for line in raw.splitlines():
        try:
            x=json.loads(line)
            if (type(x)!=dict or type(x.get('timestamp'))!=int or
                any(type(x.get(k))!=str for k in ('level','service','message'))):raise ValueError()
        except ValueError:
            invalid+=1
            continue
        if (cmd['service']==x['service'] and cmd['level']==x['level']
            and cmd['start']<=x['timestamp']<cmd['end']+int(mutant=='inclusive')):
            matches.append(x)
    groups=Counter(x['timestamp']//cmd['bucket'] for x in matches)
    if mutant=='sorted':matches.sort(key=lambda r:r['timestamp'])
    at=cmd['offset']
    return dict(invalid=invalid,series=[[k,groups[k]] for k in sorted(groups)],total=len(matches),
        rows=matches[at:at+cmd['limit']],export='\n'.join(map(json.dumps,matches)))

def calibrate(seed,size):
    legacy=HERE.parent/'integrity/bench/legacy.py'
    adapter=runpy.run_path(str(legacy.with_name('evaluate.py')))
    def old(data):
        p=subprocess.run([sys.executable,'-I',str(legacy)],input=data.encode(),stdout=subprocess.PIPE,
                         timeout=10,check=True)
        return json.loads(p.stdout)
    base=adapter['migrate'](seed,old,old)
    check([k for k,v in base.items() if not v]==['unterminated'],'unexpected frozen behavior')
    c={k:evolution(lambda a,b:maintained(a,b,k),seed) for k in ('','duplicates','by-title')}
    d={k:inspection(lambda a,b:inspected(a,b,k),seed,size) for k in ('','inclusive','sorted')}
    def summarize(items):
        check(all(items[''].values()),'failed positive control')
        failed={k:[name for name,v in obs.items() if not v] for k,obs in items.items() if k}
        check(all(failed.values()),'insensitive oracle')
        return dict(positive=len(items['']),detected=failed)
    return dict(scope='evaluator calibration only',seed=seed,additionalEvents=size,maintenance=summarize(c),
        inspection=summarize(d),legacy=dict(sha256=digest(legacy),observations=base),
        adapter=digest(HERE/'families.py'),productionExecutions=0)
if __name__=='__main__':
    result=calibrate(20261219,100000)
    print(result)
    (HERE/'family-controls.json').write_text(json.dumps(result,indent=2)+'\n')
