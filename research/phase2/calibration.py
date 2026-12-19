"""Meter each blinded replay against the original image and design identities."""
from recover import HERE, check, digest
from account import read, measure
import json,sys
from pathlib import Path

def summarize(data,run):
    root=data/str(run)/'visual-calibration'
    source=read(HERE/'evidence/visual-conflict.json')[-1]
    candidate=data/source['run']/'operator'
    review,=candidate.glob('qa-review-*.json')
    check(digest(review)==source['review'],'changed original reviewer evidence')
    expected=read(review)['vision']
    traces=[]
    outcomes=[]
    for i,treatment in enumerate([False,True,True,False],start=1):
        record=read(root/str(i)/'observation.json')
        check(record['ordinal']==i and record['clarify'] is treatment and record['diagnosticOnly'],'wrong order or role')
        result=record['result']
        check(all(expected[key]==result[key] for key in ('Binary','Head','Contract','Design','Phase','Images')),'input drift')
        outcomes.append(dict(ordinal=i,clarified=treatment,reason=result['Reason'],passed=result['Passed'],
           findings=[s for s in (result['Findings'] or []) if s['choice']!='pass']))
        trace=read(root/str(i)/'telemetry/session-traces.jsonl')
        check(trace['AgentDefinitionId']['Value']=='factory.delivery-qa' and trace['ModelRequests']==1,'unplanned calls')
        traces.append(trace)
    metadata,=[r for r in read(data/'index.json') if r['id']==run]
    archive,=metadata['artifacts']
    check('sha256:'+digest(root/'archive.zip')==archive['digest'],'archive mismatch')
    return dict(run=run,revision=metadata['sha'],evidence=archive,source=source['run'],original=source['review'],
                images=expected['Images'],outcomes=outcomes,account=measure({},traces),diagnosticOnly=True)

if __name__=='__main__':
    report=summarize(Path(sys.argv[1]),50462334358)
    (HERE/'calibration.json').write_text(json.dumps(report,indent=2)+'\n')
    print(report['account']['measuredEstimate'])
