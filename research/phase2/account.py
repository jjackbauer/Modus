"""Recompute from GitHub job metadata and digest-checked workflow artifacts."""
from pathlib import Path
from datetime import datetime
import hashlib, json, sys
from recover import HERE, check, digest
sys.path.insert(0,str(HERE.parent/'integrity'))
from ledger import chain, measure, verify

def read(path):
    return json.loads(path.read_bytes())

def span(start,end):
    return (datetime.fromisoformat(end)-datetime.fromisoformat(start)).total_seconds()

def report(row,folder):
    run=str(row['id'])
    folder=folder/run
    jobs=[j for j in row['jobs'] if j['result']!='skipped' and j['start'] and j['end']]
    root=folder/'operator'
    if row['workflow'].startswith('Factory'):
        condition='Q0'
    elif (root/'remediation.json').exists():
        condition=read(root/'remediation.json')['product'][:7]
    else:
        check(row.get('preflight')=='assert-scope' and ' of ' in row['title'],'missing producer condition')
        condition=row['title'].split(' of ')[1].split()[0]
    result=dict(run=run,revision=row['sha'],outcome=row['conclusion'],jobs=jobs,artifacts=row['artifacts'],
                ciSeconds=sum(span(j['start'],j['end']) for j in jobs),seconds=span(row['created'],max(j['end'] for j in jobs)),
                waitingSeconds=span(row['created'],min(j['start'] for j in jobs)),providerUSD=None,independent=None,
                condition=condition,
                autonomousAcceptance=False,product=None,measuredEstimate=None,implementationAttempts=None,
                failedImplementations=None,sessions=[],humanProductEdits=0)
    if not (root/'trial.json').exists():
        check(row.get('preflight')=='assert-scope','missing or unknown trial')
        result.update(stage='operator-import',owner='factory',implementationAttempts=0,failedImplementations=0,measuredEstimate=0)
        return result
    for a in row['artifacts']:
        name=a['name']
        path=folder/(name if name.startswith(('independent-','governed-','linux-rebuild')) else name.split('-')[0])/'archive.zip'
        check('sha256:'+digest(path)==a['digest'],'archive changed')
    trial=read(root/'trial.json')
    check(trial['factory']==row['sha'] and trial['run']==run and trial['attempt']==str(row['attempt']),'wrong trial')
    result.update(stage=trial['stage'],contract=digest(root/'contract.json'),trialHash=digest(root/'trial.json'))
    traces=list(trial['dispatch'])
    if (root/'delivery.json').exists():
        d=read(root/'delivery.json')
        check(d['factorySha']==row['sha'] and d['runId']==run and d['contractDigest']=='sha256:'+result['contract'] and
              d['bundleSha256']==digest(root/'delivered.bundle') and
              d['windowsBinarySha256']==digest(root/'native-executable/windows'/d['windowsBinary']),'wrong delivery')
        result.update(product=d['mergedSha'],tree=d['mergedTreeSha'],bundle=d['bundleSha256'],windowsBinary=d['windowsBinarySha256'])
    v=folder/'visual/telemetry/session-traces.jsonl'
    if v.exists():
        for line in v.read_bytes().splitlines():
            trace=json.loads(line)
            check(trace['WorkItemId']['Value']==d['workItemId'] and trace['AgentDefinitionId']['Value']=='factory.delivery-qa','vision scope')
            traces.append(trace)
    samples=[]
    for t in traces:
        if not t.get('Requests'): continue
        points=t['Requests']
        fields=['Ordinal','LedgerMessages','ActiveMessages','Input','Output','CacheHit','CacheMiss','Milliseconds','ToolResults']
        points=[{k:o.get(k) for k in fields} for o in points]
        check(all(o['Ordinal']>=1 and o['Milliseconds']>=0 for o in points),'malformed telemetry')
        samples.append(dict(session=t['SessionId']['Value'],treatment=t['Treatment'],observations=points))
    if samples:
        result['context']=samples
    cost=measure(trial,traces)
    for key in ['sessions','implementationAttempts','failedImplementations','measuredEstimate','unpriced','designRounds']:
        result[key]=cost[key]
    sessions=[s for s in cost['sessions'] if s['kind']=='session']
    impl=[s for s in sessions if s['role']=='factory.implementations-analyst']
    result.update(input=sum(s['input'] for s in sessions),cached=sum(s['hit'] or 0 for s in sessions),
                  output=sum(s['output'] for s in sessions),failedUSD=sum(s['estimate'] or 0 for s in sessions if s['outcome']=='Failed'),
                  laterImplementationUSD=sum(s['estimate'] or 0 for s in impl[1:]),
                  byRole={k:sum(s['estimate'] or 0 for s in sessions if s['role']==k) for k in {s['role'] for s in sessions}},
                  hypothesisUse=None,providerRetries=None,contextWindows=sorted({t['LedgerWindowTokens'] for t in traces if t.get('LedgerWindowTokens')}),
                  upstreamDesignUSD=None)
    retrospective=folder/'factory/retrospective.json'
    result['reconciled']=False
    if retrospective.exists():
        r=read(retrospective)
        result['reconciled']=r['bound'] and r['run']==run and r['factory']==row['sha'] and r['inputTokens']==result['input'] and r['outputTokens']==result['output'] and r['dispatches']==len(traces)
    repair=root/'remediation.json'
    if repair.exists():
        p=read(repair)
        result.update(start=p['product'],startTree=p['tree'],diagnosisSeconds=p['diagnosisSeconds'],
                      findings=p['findings'],assets=p['assets'],repairHash=digest(repair))
    for platform,path in [('windows',folder/'windows/windows-faults.json'),('linux',folder/'native/faults.json')]:
        if path.exists():
            raw=read(path)
            if platform=='windows':
                check(raw['product']==result['product'] and raw['binary']==result['windowsBinary'] and raw['run']==run,'wrong Windows receipt')
            result[platform]=dict(binary=raw['binary'],checks={k:v['passed'] for k,v in raw['checks'].items()},hash=digest(path))
            if raw['passed'] is False: result['independent']=False
    decision=folder/'governed-decision/decision.json'
    if decision.exists():
        verdict=read(decision)
        state=verdict['state']
        check(state['block']==run and state['contract']==result['contract'] and state['product']==result['product']
              and state['tree']==result['tree'],'governed verdict identity')
        result['governance']=dict(hash=digest(decision),path=verdict['route'],verified=state['V'],defects=state['D'],unknown=state['U'])
        if verdict['nativeRejected']:result['independent']=False
        if (row['conclusion']=='success' and result['independent'] is None and result['reconciled']
            and verdict['route']=='remaining-release-gates' and not state['D'] and not state['U']
            and {j['name'] for j in jobs if j['result']=='success'} >= {'correlate','visual-release','linux-native','windows-integrity'}):
            from qualify import qualify
            from tempfile import TemporaryDirectory
            with TemporaryDirectory() as tmp:
                root=Path(tmp)
                for name,short in [('operator-ui-probe-evidence','operator'),('native-linux-delivery-evidence','native'),
                                   ('independent-windows','independent-windows'),('independent-linux','independent-linux'),
                                   ('governed-decision','governed-decision')]:
                    (root/name).symlink_to((folder/short).resolve(),target_is_directory=True)
                version=6 if row['sha']=='2186ef4df19d01d188a3ad5edd90a00ef5abea1d' else None
                joint=qualify(root,run,row['sha'],read(root/'operator-ui-probe-evidence/remediation.json')['format'],version=version)
            for phase,platform in [('release','windows'),('linux','linux')]:
                review=read(folder/'visual'/(phase+'.json'))
                v=review['verdict']
                check(review['runId']==run and review['factorySha']==row['sha'] and review['mergedSha']==result['product']
                      and v['Passed'] is True and v['Phase']==phase and v['Binary']==joint[platform]
                      and v['Head']==d['reviewedSha'] and v['Design']==d['designDigest'] and v['Contract']==d['contractDigest'],
                      'wrong release evidence')
            result.update(independent=True,autonomousAcceptance=True)
    return result

def append(path,rows):
    original=[json.loads(line) for line in path.read_bytes().splitlines()] if path.exists() else []
    if original: verify(original,original[-1]['digest'])
    prior={r['data']['run']:r['data'] for r in original}
    additions=[]
    for row in rows:
        if row['run'] in prior:
            check(row==prior[row['run']],'record mutation')
        else: additions.append(row)
    merged=list(chain([r['data'] for r in original]+additions))
    check(merged[:len(original)]==original,'changed history')
    with path.open('a',encoding='utf8',newline='\n') as f:
        for envelope in merged[len(original):]: print(json.dumps(envelope,sort_keys=True,separators=(',',':')),file=f)
    return merged[-1]['digest']

if __name__=='__main__':
    folder=Path(sys.argv[1])
    rows=[]
    for r in reversed(read(folder/'index.json')):
        if not r['conclusion'] or r['workflow'] not in ('Factory Rust todo delivery','Governed production repair'): continue
        if r['id'] in [50459135597,50459319565,50459314051,50459309628]:
            r['preflight']='assert-scope'
        result=report(r,folder)
        print(result['run'],result['condition'],result['stage'],result['product'],result.get('reconciled'),result['measuredEstimate'])
        rows.append(result)
    print(append(HERE/'executions.jsonl',rows))
