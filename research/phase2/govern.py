"""Trusted adapter for independent findings. No evaluator output text reaches a model."""
from pathlib import Path
import hashlib, json, sys, time
from recover import check, digest, load, recover, HERE
from assets import repair_assets

I=HERE.parent/'integrity'
ROUTES={'product':'implementation','factory':'factory-maintainer','infrastructure':'evaluation-ops',
        'oracle':'evaluation-review','environment':'runner','requirements':'contract-owner',
        'design':'design-review','agent':'session-recovery','resource':'budget-review','provider':'provider-retry'}
# Fixed vocabulary is also the disclosure boundary. Only product findings may reach implementation.
RULES={
 'propagation':('Isolation of user records','Keep additional fields with their owner and do not copy them to other records',
          'A newly created item inherited a pre-existing record’s private note',
          'A serializer may reuse metadata from unrelated records','subsystem isolation'),
 'futureRecord':('Preserve unknown record data','Retain every field or visibly refuse changes without writing',
          'Creating another item silently removed additional properties on an existing record',
          'Decoding into an older type can discard future fields','interface inspection'),
 'idLimit':('Stable unique identifiers','New IDs must be unique even at numeric exhaustion. Fail visibly and safely if no ID is available',
          'A new item duplicated the largest representable ID and the store no longer opened',
          'Saturating allocation may return an occupied value','minimal reproduction'),
 'stale-feedback':('Accurate feedback after recovery','After correcting a rejected edit, clear obsolete errors on success',
             'A prior repair displayed an obsolete validation error after committing the corrected item',
             'Presentation state may survive a successful transition','minimal reproduction'),
 'schema':('Existing data format','Write the agreed JSON array without adding an envelope',
           'A positive-control edit replaced the existing format with incompatible bytes',
           'An internal version or concurrency token may have changed the external schema','interface inspection'),
 'read':('Recoverable startup','Preserve preexisting bytes and visibly block unsafe mutations',
         'An edit replaced data after a failed read','A failed read can masquerade as an empty store','minimal reproduction'),
 'write':('Atomic publication','Report failure and retain the prior committed state in the UI and on disk',
          'A rejected save failed the recovery check','The UI may publish a tentative edit or hide the error','runtime instrumentation'),
 'coverage':('Connected tests','Test the actual executable transitions',
             'Production behavior can change without breaking tests','The tests may exercise an alternate path','dependency inspection'),
 'replacement':('Safe replacement','Retain the previous destination when replacement fails',
                'A Windows replacement failure destroyed committed bytes in a function probe','Destructive fallback','subsystem isolation'),
 'platform':('Portable failure test','Observe a real write failure on both platforms',
             'One Linux regression expected a save failure but observed a load failure','The fixture may fail before mutation','minimal reproduction'),
 'concurrent':('Concurrent updates','Preserve committed changes made by another instance or surface a conflict',
               'The earlier committed record disappeared','An old snapshot may overwrite newer user data','interface inspection'),
 'hygiene':('Clean handoff','Exclude generated build output without ignoring user files',
            'Untracked build directory stopped QA before dispatch','Build-output policy omitted on import','factory correction'),
 'view':('Accurate status','Use neutral static storage text','Pinned view claims unconditional success',
         'Static copy cannot know the outcome of an attempted write','factory correction')
}
def finding(spec,code,proof,reproduction):
    expected=RULES[code]
    owner='factory' if code in ('hygiene','view') else 'product'
    return dict(code=code,requirement=expected[0],expected=expected[1],observed=expected[2],
                evidence=proof,revision=spec['product'],factory=spec['factory'],tree=spec['tree'],
                contract=spec['contract'],reproduction=reproduction,severity='critical' if code in
                ('read','write','replacement','concurrent','schema','futureRecord','idLimit','propagation') else 'high',confidence='observed failure, provisional cause',
                mechanism=expected[3],constraints='Preserve user data, frozen interactions, reviewed design and tests',
                verify='Locked tests, executable coverage, both native fault suites, restart and QA',
                owner=owner,route=ROUTES[owner],intervention=expected[4])

def diagnose(spec,receipt,proof):
    platform=receipt.get('platform','linux')
    check(platform in ('linux','windows') and receipt['binary'] and receipt['binary']==spec[platform] and receipt['checks']['control']['passed'] is True,'unbound or uncalibrated')
    c=receipt['checks']
    findings=[]
    for code,cases in [('read',['corrupt','truncated','version','unreadable']),('write',['denied']),('concurrent',['concurrent'])]:
        failed=[case for case in cases if case in c and c[case]['passed'] is False]
        if failed:
            if code=='read' and not any(c[k].get('preservedAtFault') is False for k in failed):
                raise ValueError('cannot infer data loss from visual failure')
            if code=='concurrent' and c['concurrent'].get('priorRetained') is not False:
                raise ValueError('unresolved conflict evidence')
            findings.append(finding(spec,code,proof,platform+' native / '+','.join(failed)))
    return findings

def adjudicate(key):
    spec=load(key)
    if 'holdout' in spec:
        ref=spec['holdout']
        path=HERE/'evidence'/ref['path']
        receipt=json.loads(path.read_bytes())
        check(digest(path)==ref['digest'] and receipt['evaluation']==ref['revision'] and receipt['run']==ref['run']
              and receipt['version']==5 and receipt['platform']=='linux' and receipt['production']==spec['run']
              and receipt['binary']==spec['linux'] and receipt['checks']['control']['passed'] is True
              and all(receipt[k]==spec[k] for k in ['product','tree','contract','factory','format']),'unbound holdout')
        c=receipt['checks']
        check(c['futureRecord']['originalRetained'] is False and c['idLimit']['unique'] is False
              and c['idLimit']['reloadError'] is True,'invalid holdout diagnosis')
        return [finding(spec,k,ref['digest'],'Linux create and reopen existing data / '+k)
                for k in ['futureRecord','idLimit'] if c[k]['passed'] is False]
    if 'evaluation' in spec:
        from feedback import bind
        return bind(spec,HERE/'evidence')
    pilot=I/'pilots'/(spec['run']+'.json')
    p=json.loads(pilot.read_bytes()) if pilot.exists() else None
    if p:
        check((p['product'] or p['candidate'])==spec['product'] and p['contract']==spec['contract']
              and p['factory']==spec['factory'],'wrong evidence')
    if key=='1785762':
        check(p['candidateStatus']=='?? target/\n' and p['deliveryQaSessions']==0,'unsupported preflight')
        return [finding(spec,'hygiene',digest(pilot),'Windows build status'),
                finding(spec,'replacement','actions/50437250026','Windows, unavailable replacement source'),
                finding(spec,'platform','actions/50437032234','Linux, original locked test run')]
    if 'receipt' in spec:
        bound=spec['receipt']
        path=HERE/'evidence'/bound['path']
        check(digest(path)==bound['hash'],'changed external verdict')
        receipt=json.loads(path.read_bytes())
        check(receipt['product']==spec['product'] and receipt['contract'].removeprefix('sha256:')==spec['contract']
              and receipt['factory']==spec['factory'],'mismatched external verdict')
        receipt['platform']=bound['os']
        rows=diagnose(spec,receipt,digest(path))
    else:
        path=I/'results/faults.json' if not p else pilot
        receipt=json.loads(path.read_bytes()) if not p else p['nativeFaults']
        rows=diagnose(dict(spec,linux=spec['linux'] or receipt['binary']),receipt,digest(path))
    if key in ('f3b9546','e8f432b'):
        rows.append(finding(spec,'view',spec['hash'],'Approved asset, failure state'))
    if key in ('f3b9546','ac3da4f'):
        mutation=I/'results'/('original-mutation.json' if not p else 'generated.json')
        data=json.loads(mutation.read_bytes())
        check(data.get('errors')=='green' or any(x['result']=='survived' for x in data['sites']),'no survivor')
        rows.append(finding(spec,'coverage',digest(mutation),'Disposable copy, production-path mutation'))
    if 'priorQa' in spec:
        ref=spec['priorQa']
        path=HERE/'evidence'/ref['path']
        qa=json.loads(path.read_bytes())
        check(digest(path)==ref['hash'] and qa['head']==ref['candidate'] and qa['contract']=='sha256:'+spec['contract']
              and qa['decision']=='rework' and qa['vision']['Passed'] is False and
              any(f['state']=='created' and f['choice']=='rework' and 'footer' in f['finding'] for f in qa['vision']['Findings']),
              'unconfirmed prior QA observation')
        row=finding(spec,'stale-feedback',digest(path),'QA after correcting invalid entry, prior repair only')
        rows.append(dict(row,observedRevision=qa['head'],observedRun=ref['run'],scope='regression prevention'))
    return rows

def directive(spec,rows):
    check(rows and all(r['revision']==spec['product'] and r['tree']==spec['tree'] and
          r['contract']==spec['contract'] and r['owner'] in ROUTES and r['route']==ROUTES[r['owner']]
          and r['evidence'] for r in rows),'wrong binding')
    codes=[r['code'] for r in rows if r['owner']=='product']
    check(codes and all(k in RULES and k not in ('view','hygiene') for k in codes),'no product authorization')
    return '\n'.join(' / '.join(RULES[k]) for k in codes)

if __name__=='__main__':
    start=time.monotonic()
    key=sys.argv[1]
    rows=adjudicate(key)
    delay=time.monotonic()-start
    spec=recover(key,*map(Path,sys.argv[2:5]))
    spec.update(findings=rows,brief=directive(spec,rows),diagnosisSeconds=delay,
                source='independent feedback' if 'evaluation' in spec or 'holdout' in spec else 'historical adjudication',assets=repair_assets())
    if 'evaluation' in spec and any(r['code']=='concurrent' for r in rows):
        spec['brief']+='\nPrioritize the unresolved conflict. Test two independent readers across an external commit and a stale save. Assert a visible conflict or successful merge and verify durable records after restart. Address races between validation and publication.'
    Path(sys.argv[5]).write_text(json.dumps(spec,indent=2),encoding='utf8')
