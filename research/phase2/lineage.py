"""Compare the same observations on prior product snapshots. No causal comparison of factory arms."""
from pathlib import Path
import json,sys
from account import read,verify
from decision import decide
from progress import reduce
from recover import HERE,check,digest

def compare(run,sha,rows,folder):
    history=[]
    cumulative=0
    bindings=read(HERE/'lineage.json')
    for key,b in bindings.items():
        pin=b['pin']
        paths={k:folder/(run+'-'+key+'-'+k+'.json') for k in ('windows','linux')}
        d=decide(pin,paths,run,sha,b['linux'])
        state=d['state']
        check(state['product'][:7]==key and len(state['V'])+len(state['D'])+len(state['U'])==27,'scope drift')
        item,=[x for x in rows if x['run']==pin['runId']]
        check(item['product']==state['product'] and item['revision']==pin['factorySha'],'producer mismatch')
        check(item['tree']==state['tree'] and item['contract']==state['contract'] and item['windowsBinary']==pin['windowsBinarySha256']
              and item['bundle']==pin['bundleSha256'],'handoff changed')
        if history: check(item['start']==history[-1]['product'],'disconnected lineage')
        spec=dict(block=run,product=state['product'],tree=state['tree'],contract=state['contract'],
                  receipts=state['evidence'],version=7)
        cumulative+=item['measuredEstimate']
        state=reduce(history,spec,{k:v for k,v in paths.items() if v.exists()},cost=cumulative)
        state.update(production=item['run'],marginalUSD=item['measuredEstimate'],
             costPerNewPass=item['measuredEstimate']/len(state['eliminated']) if state['eliminated'] else None)
        history.append(state)
    return dict(run=run,revision=sha,version=7,history=history)

if __name__=='__main__':
    data=Path(sys.argv[1])
    run=sys.argv[2]
    source=data/run
    item,=[row for row in read(data/'index.json') if str(row['id'])==run]
    for a in item['artifacts']:
        incoming=source/a['name']
        check('sha256:'+digest(incoming/'archive.zip')==a['digest'],'artifact digest mismatch')
        dest=HERE/'evidence'/(run+'-'+a['name']+'.json')
        check(not dest.exists() or digest(dest)==digest(incoming/'observations.json'),'overwriting observations')
        dest.write_bytes((incoming/'observations.json').read_bytes())
    ledger=[json.loads(line) for line in (HERE/'executions.jsonl').read_bytes().splitlines()]
    verify(ledger,(HERE/'execution-anchor.txt').read_text().strip())
    result=compare(run,item['sha'],[r['data'] for r in ledger],HERE/'evidence')
    (HERE/'trajectory.json').write_text(json.dumps(result,indent=2)+'\n')
    for s in result['history']:print(s['product'][:7],len(s['V']),s['D'],s['U'],s['R'],s['eliminated'])
