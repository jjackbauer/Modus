"""Offline projection. No untrusted prompt, model output or tool arguments in the ledger."""
import hashlib
import json
import re

IMPL = 'factory.implementations-analyst'
RATES = dict(hit=.003, miss=.15, output=.60)


def project(s):
    summary = s.get('Summary') or ''
    steps = re.search(r'\bsteps=(\d+)', summary)
    hit, miss, output = (s.get(k) for k in ('PromptCacheHitTokens','PromptCacheMissTokens','OutputTokens'))
    total = s.get('InputTokens')
    cost = None
    model = s.get('ModelId',{}).get('Value')
    if all(type(v) is int and v >= 0 for v in (hit,miss,output,total)):
        if hit+miss != total:
            raise ValueError('inconsistent cache counters')
        if model == 'deepseek-flash':
            cost = (hit*RATES['hit'] + miss*RATES['miss'] + output*RATES['output'])/1e6
    return dict(id=s['SessionId']['Value'], role=s['AgentDefinitionId']['Value'], model=model,
                input=total, hit=hit, miss=miss, output=output, estimate=cost,
                outcome=s.get('Outcome'), steps=int(steps[1]) if steps else None,
                tools=len(s['ToolNames']) if isinstance(s.get('ToolNames'),list) else None,
                checks=[int(x) for x in re.findall(r'\bcheck=(\d+)',summary)],
                errors=sorted(set(re.findall(r'\bE\d{4}\b',summary))),
                recorded=s.get('RecordedAtUtc'), requests=s.get('ModelRequests'), invocations=s.get('ToolInvocations'),
                toolMs=s.get('ToolMilliseconds'), loopMs=s.get('LoopMilliseconds'))


def measure(trial, sessions):
    rows = [project(s) for s in sessions]
    for i, r in enumerate(rows):
        r['dispatchOrdinal'] = i+1
    seen = set()
    for row in rows:
        if row['id'] in seen:
            if (row['input'],row['output'],row['outcome'],row['steps']) != (0,0,'Failed',None):
                raise ValueError("ambiguous duplicate trace")
            row['kind'] = 'host-postcondition'
        else:
            row['kind'] = 'session'
        seen.add(row['id'])
    unique = len(seen)
    attempts = [r for r in rows if r['role']==IMPL]
    reviews = trial.get('designReviews',[])
    return dict(sessions=rows, uniqueSessionIds=unique, repeatedIds=len(rows)-unique,
                implementationDispatches=len(attempts), implementationAttempts=len(set(s['id'] for s in attempts)),
                failedImplementations=sum(s['outcome']=='Failed' and s['kind']=='session' for s in attempts),
                designRejections=sum(r['approved'] is False for r in reviews),
                designRounds=len(reviews), unpriced=sum(s['estimate'] is None and s['kind']=='session' for s in rows),
                measuredEstimate=sum(s['estimate'] or 0 for s in rows),
                estimateBasis=RATES, providerUSD=None, humanInterventions=None,
                independent=None, ciSeconds=None, waitingSeconds=None, activeSeconds=None)


def chain(records):
    previous = '0'*64
    for data in records:
        envelope = dict(previous=previous, data=data)
        previous = hashlib.sha256(json.dumps(envelope,sort_keys=True,separators=(',',':')).encode()).hexdigest()
        yield dict(**envelope, digest=previous)


def verify(records, pinned):
    rebuilt = list(chain(r['data'] for r in records))
    if not rebuilt or rebuilt != records or rebuilt[-1]['digest'] != pinned:
        raise ValueError('ledger differs from anchor')
