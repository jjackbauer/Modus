"""Read-only disclosure audit. Never execute or check out repository code."""
from collections import Counter
from difflib import SequenceMatcher
from pathlib import Path
import json, subprocess, tempfile, sys
from recover import check, digest, HERE
from report import build

def overlap(bundle,revision,template):
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run(['git','clone','--quiet','--bare','--single-branch','--branch','main',bundle,tmp],check=True)
        def git(*args):
            return subprocess.check_output(['git','-C',tmp,*args])
        check(git('rev-parse','HEAD').decode().strip()==revision,'wrong product')
        board=git('show','HEAD:src/daymark.rs').splitlines()
        compare=SequenceMatcher(None,template,board,autojunk=False)
        matched=sum(block.size for block in compare.get_matching_blocks())
        return dict(templateLines=len(template),productLines=len(board),equalInOrder=matched,
                    samePosition=sum(a==b for a,b in zip(template,board)))

def retries(row):
    attempts=[s for s in row['sessions'] if s['kind']=='session' and s['role']=='factory.implementations-analyst']
    check(len(attempts)==row['implementationAttempts'],'attempt count mismatch')
    indicators=[]
    red=0
    longest=0
    for i,s in enumerate(attempts):
        red=red+1 if s['checks'] and 0 not in s['checks'] else 0
        longest=max(red,longest)
        shared=sorted(set(s['errors'])&set(attempts[i-1]['errors'])) if i else []
        indicators.append(dict(attempt=i+1,redStreak=red,sharedCompilerCodes=shared))
    first=next((v['attempt'] for v in indicators if v['redStreak']==3),None)
    return dict(observations=indicators,longest=longest,firstTrigger=first,
        subsequentUSD=sum(s['estimate'] for s in attempts[first:]) if first else 0,
        repeatedCodeTransitions=sum(bool(v['sharedCompilerCodes']) for v in indicators))

def audit(data):
    report=build()
    rows=report['current']
    sessions=[s for row in rows for s in row['sessions'] if s['kind']=='session']
    roles={}
    for role in sorted(set(s['role'] for s in sessions)):
        items=[s for s in sessions if s['role']==role]
        roles[role]=dict(sessions=len(items),failed=sum(x['outcome']=='Failed' for x in items),
                         estimatedUSD=sum(x['estimate'] or 0 for x in items),
                         tokens=sum(x['input'] or 0 for x in items))
    details=[]
    template=(HERE.parents[1]/'WIP/Wip.Factory.Host/Factory/board.rs.in').read_bytes().splitlines()
    for row in rows:
        root=data/row['run']
        op=root/'operator'
        item=dict(run=row['run'],start=row.get('start'),stage=row['stage'],product=row['product'],
                  condition=row['condition'],independent=row['independent'],workflow=row['outcome'])
        if row['product']:
            bundle=op/'delivered.bundle'
            check(digest(bundle)==row['bundle'],'unbound source')
            item['view']=overlap(bundle,row['product'],template)
            linux=root/'native/native-executable/daymark'
            if linux.exists():
                item['releaseLinux']=digest(linux)
                proof=json.loads((root/'native/linux-proof.json').read_bytes())
                check(proof['mergedSha']==row['product'] and proof['binarySha256']==item['releaseLinux'],'wrong release')
                item['connected']=proof.get('integrity',{}).get('rollback')
                item['sameLinux']=[r['run'] for r in report['native'] if r['product']==row['product']
                                    and r['platform']=='linux' and r['binary']==item['releaseLinux']]
        if row['sessions']:
            trial=json.loads((op/'trial.json').read_bytes())
            check(digest(op/'trial.json')==row['trialHash'],'wrong trial')
            item['candidates']=[dict(head=t['head'],digest=t['sourceHash'],pending=t['pendingHash'])
                                for t in trial['trees'] if t['head']!=t['base'] or t.get('files')]
            item['retryEvidence']=retries(row)
            item['outcomeCounts']=dict(Counter(s['Outcome'] for s in trial['dispatch']))
            history=op/'remediation.jsonl'
            if history.exists():
                choices=[json.loads(line) for line in history.read_bytes().splitlines()]
                item['interventions']=[{k:c[k] for k in ('allowed','kind','rationale','strategy','streak') if k in c} for c in choices]
        details.append(item)
    total=sum(row['measuredEstimate'] for row in rows)
    wins=sum(row['independent'] is True for row in rows)
    bands=[r['retryEvidence'] for r in details if 'retryEvidence' in r]
    signals=dict(triggered=sum(b['firstTrigger'] is not None for b in bands),
        subsequentUSD=sum(b['subsequentUSD'] for b in bands),
        repeatedCodeTransitions=sum(b['repeatedCodeTransitions'] for b in bands),
        transitions=sum(len(b['observations'])-1 for b in bands),savings=None)
    return dict(retrySignals=signals,anchoredAt=(HERE/'execution-anchor.txt').read_text().strip(),runs=details,roles=roles,
                sessions=len(sessions),failed=sum(s['outcome']=='Failed' for s in sessions),
                implementations=sum(r['implementationAttempts'] for r in rows),estimatedUSD=total,
                failedUSD=sum(r.get('failedUSD',0) for r in rows),laterUSD=sum(r.get('laterImplementationUSD',0) for r in rows),
                input=sum(s['input'] or 0 for s in sessions),output=sum(s['output'] or 0 for s in sessions),
                hit=sum(s['hit'] or 0 for s in sessions),unpriced=sum(r.get('unpriced',0) for r in rows),
                queueSeconds=sum(r['waitingSeconds'] for r in rows),jobSeconds=sum(r['ciSeconds'] for r in rows),
                acceptance=wins,costPerAcceptance=total/wins if wins else None)

if __name__=='__main__':
    output=audit(Path(sys.argv[1]))
    Path(sys.argv[2]).write_text(json.dumps(output,indent=2)+'\n')
    print({k:v for k,v in output.items() if k not in ('runs','roles')})
    print([(r['product'][:7],r['view'],r.get('sameLinux')) for r in output['runs'] if r['product']])
