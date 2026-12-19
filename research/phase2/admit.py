import os, json, time
from recover import HERE, check, load
from govern import adjudicate, directive

request=json.loads((HERE/'dispatch.json').read_bytes())
key=request['key']
spec=load(key)
check(request['source']==spec['product'] and request['contract']==spec['contract'],'unfrozen request')
check(os.environ['GITHUB_RUN_ATTEMPT']=='1','use a fresh ledger entry, never a rerun')
directive(spec,adjudicate(key))
with open(os.environ['GITHUB_OUTPUT'],'a') as f:
    print('key='+key,'prior='+spec['run'],sep='\n',file=f)
