"""Project a trial, retrospective, release records and independently observed CI log spans."""
from pathlib import Path
import sys
import json
import zipfile
from datetime import datetime
from ledger import measure

def project(directory, times):
    with zipfile.ZipFile(directory/'operator.zip') as z:
        trial=json.loads(z.read('trial.json'))
        delivery=json.loads(z.read('delivery.json')) if 'delivery.json' in z.namelist() else {}
    with zipfile.ZipFile(directory/'corpus.zip') as z:
        r=json.loads(z.read('retrospective.json'))
    if not r['bound'] or any(r[k]!=trial[k] for k in ('factory','run','attempt')):
        raise ValueError('invalid trial')
    sessions=trial['dispatch']
    if (directory/'vision.zip').is_file():
        with zipfile.ZipFile(directory/'vision.zip') as z:
            for line in z.read('telemetry/session-traces.jsonl').splitlines():
                s=json.loads(line)
                if s['WorkItemId']['Value']!=delivery['workItemId'] or s['AgentDefinitionId']['Value']!='factory.delivery-qa':
                    raise ValueError('unbound visual session')
                sessions.append(s)
    metrics=measure(trial,sessions)
    if len(sessions)!=r['dispatches'] or any(sum(s[k] for s in sessions)!=r[k[0].lower()+k[1:]] for k in ['InputTokens','OutputTokens']):
        raise ValueError('usage mismatch')
    if delivery and (delivery['factorySha']!=r['factory'] or delivery['runId']!=r['run']):
        raise ValueError('delivery mismatch')
    data={k:r[k] for k in ('run','attempt','factory','contract','outcome','retries','dispatches','inputTokens','outputTokens','windows','linux','vision')}
    spans=[(datetime.fromisoformat(start),datetime.fromisoformat(stop)) for _,start,stop in times]
    elapsed=(max(x[1] for x in spans)-min(x[0] for x in spans)).total_seconds()
    active=sum((end-start).total_seconds() for start,end in spans)
    data.update(metrics)
    data.update(stage=trial['stage'],product=delivery.get('mergedSha'),seconds=round(elapsed,2),
                ciSeconds=round(active,2),interJobGapSeconds=round(elapsed-active,2),
                durationSource='sequential job log spans',spans=times)
    if (directory/'native.zip').exists():
        with zipfile.ZipFile(directory/'native.zip') as z:
            if 'faults.json' in z.namelist():
                result=json.loads(z.read('faults.json'))
                data['nativeFaults']=result
                if 'linux-proof.json' in z.namelist():
                    proof=json.loads(z.read('linux-proof.json'))
                    if proof['binarySha256']!=result['binary'] or proof['mergedSha']!=data['product']:
                        raise ValueError('different build')
                    data['proofBound']=True
                else:
                    data['proofBound']=False
                if result['passed'] is False:
                    data['independent']=False
    if (directory/'faults.json').exists():
        result=json.loads((directory/'faults.json').read_bytes())
        with zipfile.ZipFile(directory/'native.zip') as z:
            proof=json.loads(z.read('linux-proof.json'))
        if proof['binarySha256']!=result['binary'] or proof['mergedSha']!=data['product']:
            raise ValueError('wrong native identity')
        data['nativeFaults']=result
        if result['passed'] is False:
            data['independent']=False
    return data

if __name__=='__main__':
    d=Path(sys.argv[1])
    print(json.dumps(project(d,json.loads((d/'times.json').read_bytes())),indent=2))
