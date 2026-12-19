"""Build a static, self-contained report from separately anchored study ledgers."""
from pathlib import Path
import json, sys
from recover import HERE
from account import verify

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
    native=[s for s in observed if 'platform' in s and 'checks' in s]
    for r in current:
        if any(x['product']==r['product'] and x.get('passed') is False for x in native):
            r['independent']=False
    return dict(current=current,pilots=pilots,history=frozen,native=native)

if __name__=='__main__':
    data=json.dumps(build(),separators=(',',':')).replace('<',r'\u003c')
    Path(sys.argv[1]).write_text((HERE/'report.html.in').read_text().replace('PAYLOAD',data),encoding='utf8')
