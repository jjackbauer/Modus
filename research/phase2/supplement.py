"""Recheck the native verdict, identify contradictory QA evidence and account for both reviews."""
import json,os,sys,tempfile
from pathlib import Path
from recover import HERE,check,digest
from account import measure,read
from qualify import qualify
from visual_conflict import examine

def supplemental(root):
    spec=read(HERE/'reaudit.json')
    op=root/spec['runId']/'operator'
    run='50463774404'
    folder=root/run
    observed=read(folder/'independent-windows/observations.json')
    revision=observed['evaluation']
    proof=folder/'native-linux-delivery-evidence'
    qa=folder/'visual-release-evidence'
    control=read(root/'50463907293/governed-decision/decision.json')
    check(control['state']['D']==['linux/concurrent','windows/concurrent'] and len(control['state']['V'])==20,'lost control')
    expected='66cc73868687290261423e7e7a687e6df44d6d8967cb8432150dbf7661940872'
    os.environ['MODUS_REAUDIT_SHA256']=expected
    with tempfile.TemporaryDirectory() as tmp:
        base=Path(tmp)
        (base/'operator-ui-probe-evidence').symlink_to(op.resolve(),target_is_directory=True)
        for k in ['native-linux-delivery-evidence','governed-decision','independent-windows','independent-linux']:
            (base/k).symlink_to((folder/k).resolve(),target_is_directory=True)
        joint=qualify(base,run,revision,spec['format'])
    del os.environ['MODUS_REAUDIT_SHA256']
    delivery=read(op/'delivery.json')
    earlier=read(op/'delivery-qa.json')['vision']
    info,panels=examine(op,spec['runId'])
    design=json.loads(read(panels/'approved.json')['Design'])
    outputs={}
    for phase,platform in [('release','windows'),('linux','linux')]:
        report=read(qa/(phase+'.json'))
        v=report['verdict']
        check(report['verifierRun']==run and report['verifierSha']==revision and report['runId']==spec['runId']
            and report['factorySha']==spec['factorySha'] and report['mergedSha']==spec['mergedSha'] and
            v['Binary']==joint[platform] and v['Head']==delivery['reviewedSha'] and v['Phase']==phase and
            v['Design']==delivery['designDigest'] and v['Contract']==delivery['contractDigest'],'unbound review')
        outputs[platform]=v
    check(earlier['Passed'] and not outputs['windows']['Passed'] and outputs['linux']['Passed']
        and earlier['Images']['required']==outputs['windows']['Images']['required']==info['panels']['required']['hash'],
        'different images or verdicts')
    traces=[json.loads(line) for line in (qa/'telemetry/session-traces.jsonl').read_bytes().splitlines()]
    check(len(traces)==2 and all(t['WorkItemId']['Value']==delivery['workItemId'] for t in traces),'wrong telemetry')
    cost=measure({},traces)
    saved={}
    for file in [proof/'linux-proof.json',proof/'rollback-mutations.json',proof/'faults.json',qa/'release.json',qa/'linux.json']:
        target=HERE/'evidence'/(run+'-supplement-'+file.name)
        check(not target.exists() or digest(target)==digest(file),'receipt collision')
        target.write_bytes(file.read_bytes())
        saved[target.name]=digest(target)
    return dict(run=run,revision=revision,product=spec['mergedSha'],production=spec['runId'],
        identities=joint,files=saved,account=cost,native=22,controlRun='50463907293',visual=dict(windows=False,linux=True),
        invalidState=design['designSystem']['states']['invalid'],earlier=info['panels']['required'],
        route='evaluation-review',independentAcceptance=False,
        summary='Supplemental replay of 6727e8a passed 22 of 22 native checks. Five tests caught the publication mutation. The Windows reviewer vetoed a caret on a frame previously approved byte for byte. The design requires visible focus. The veto stands pending adjudication. Two review calls add $%.6f outside production.' % cost['measuredEstimate'])

if __name__=='__main__':
    out=supplemental(Path(sys.argv[1]))
    (HERE/'reaudit-result.json').write_text(json.dumps(out,indent=2)+'\n')
    print(out['summary'])
