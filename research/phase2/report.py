"""Build a static, self-contained report from separately anchored study ledgers."""
from pathlib import Path
import json, sys
from recover import HERE
from account import verify
from learning import study

def cohort(path,anchor):
    records=[json.loads(line) for line in path.read_bytes().splitlines()]
    verify(records,anchor)
    return [e['data'] for e in records]

def build():
    previous=HERE.parent/'integrity'
    frozen=cohort(previous/'frozen.jsonl','c2885a7baeb24541c5b06c858c9e209d81800603b553bce60ed66ff071d9a78c')
    pilots=cohort(previous/'pilots/receipts.jsonl','1fc0a64cfe7c69bac50e2b7fb0595b1320b997aff92c71aaba3bed7d473bfef8')
    current=cohort(HERE/'executions.jsonl',(HERE/'execution-anchor.txt').read_text().strip())
    for r in pilots:
        r.setdefault('condition',{'50432846458':'Frozen','50433461327':'Intervention'}.get(r['run'],'Single implementer'))
    observed=[json.loads(p.read_bytes()) for p in sorted((HERE/'evidence').glob('*.json'))]
    native=[]
    quarantined=[]
    for r in observed:
        if not isinstance(r,dict) or 'checks' not in r or 'platform' not in r: continue
        row=next((x for x in current if x['run']==r.get('production')),None)
        if row and row['product'] and (row['product']!=r['product'] or row['tree']!=r['tree']
            or row['revision']!=r['factory'] or row['contract']!=r['contract']
            or r['platform']=='windows' and r['binary']!=row['windowsBinary']):
            quarantined.append(r)
        elif any(x['run']==r['run'] and r.get('production')!=r['run'] for x in current):
            # The sudo boundary dropped the producer pin, leaving an earlier product on this report.
            quarantined.append(r)
        else:
            native.append(r)
    supplemental=HERE/'reaudit-result.json'
    trajectory=HERE/'trajectory.json'
    path=HERE/'fieldstudy.json'
    matched=None
    if trajectory.exists():
        from lineage import compare
        matched=json.loads(trajectory.read_bytes())
        if compare(matched['run'],matched['revision'],current,HERE/'evidence')!=matched:
            raise ValueError('matched study does not reproduce')
    exposure=json.loads(path.read_bytes()) if path.exists() else None
    decisions=[d for d in observed if isinstance(d,dict) and 'state' in d and isinstance(d['state'],dict) and 'nativeRejected' in d]
    for r in current:
        matching=[d for d in decisions if d['state']['product']==r['product'] and d['state']['tree']==r.get('tree')
                  and d['state']['contract']==r.get('contract') and d['state']['block']==r['run']]
        r['diagnoses']=[dict(route=d['route'],failed=d['state']['D'],verified=len(d['state']['V']),unknown=len(d['state']['U'])) for d in matching]
        if any(d['nativeRejected'] for d in matching):
            r['independent']=False
    last=HERE/'last-candidate.json'
    return dict(latest=json.loads(last.read_bytes()) if last.exists() else None,trajectory=matched,fieldstudy=exposure,supplemental=json.loads(supplemental.read_bytes()) if supplemental.exists() else None,quarantined=quarantined,calibration=json.loads((HERE/"calibration.json").read_bytes()),current=current,pilots=pilots,history=frozen,native=native,lessons=study(),decisions=decisions)

if __name__=='__main__':
    data=json.dumps(build(),separators=(',',':')).replace('<',r'\u003c')
    Path(sys.argv[1]).write_text((HERE/'report.html.in').read_text().replace('PAYLOAD',data),encoding='utf8')
