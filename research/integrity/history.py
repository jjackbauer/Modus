"""Usage: history.py receipt-dir trial-dir audit.html output.jsonl"""
import json
from pathlib import Path
import re
import sys
import zipfile
from ledger import chain, measure

CONTRACT='ab3580df8b6cba1c1cd8a4f21732d1fcd0371e2e67584b4ceded0f6fe8d55c13'


def build(metrics, trials, audit):
    for f in sorted(metrics.glob('*.json')):
        r=json.loads(f.read_bytes())
        if r['contract']!=CONTRACT:
            continue
        name=r['run']
        t=json.loads((trials/(name+'.json')).read_bytes())
        if any(t[k]!=r[k] for k in ('run','factory','attempt')):
            raise ValueError(name)
        visual=trials/(name+'.vision')
        sessions=t['dispatch']+[json.loads(l) for l in visual.read_bytes().splitlines() if l.strip()] if visual.exists() else t['dispatch']
        m=measure(t,sessions)
        for key,field in [('inputTokens','input'),('outputTokens','output')]:
            if sum(s[field] for s in m['sessions'])!=r[key] or len(sessions)!=r['dispatches']:
                raise ValueError('session mismatch '+name)
        row=next(x for x in re.findall('<tr.*?</tr>',audit,re.S) if name in x)
        duration=re.search(r'>(\d+)m(\d+)s<',row)
        archive=trials/(name+'.json.zip')
        product=None
        if archive.exists():
            with zipfile.ZipFile(archive) as z:
                if 'delivery.json' in z.namelist():
                    product=json.loads(z.read('delivery.json')).get('mergedSha')
        yield dict(**r, **m, product=product, seconds=60*int(duration[1])+int(duration[2]),
                   durationSource='audit', stage=t['stage'])


if __name__=='__main__':
    metrics,trials,audit,out=map(Path,sys.argv[1:])
    records=list(chain(build(metrics,trials,audit.read_text())))
    with out.open('x') as stream:
        for r in records:
            print(json.dumps(r,separators=(',',':')),file=stream)
    print(len(records),records[-1]['digest'])
