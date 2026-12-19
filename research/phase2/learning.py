"""Append-only lesson transitions. A declaration of utility cannot authorize retrieval."""
from account import chain, verify, read
from recover import HERE, check
from progress import pair
import json

FLOW={'proposed':{'experimental','retired'},'experimental':{'validated','disputed','retired'},
      'validated':{'promoted','disputed','retired'},'promoted':{'disputed','demoted','retired'},
      'disputed':{'experimental','demoted','retired'},'demoted':{'experimental','retired'},'retired':set()}
REQUIRED={'id','version','state','observation','evidence','hypothesis','scope','intervention','expected',
          'verification','experiments','counterexamples','risk'}

def authorize(trials,index):
    outcomes=[]
    used=set()
    for t in trials:
        off,on=(index[t[k]] for k in ('off','on'))
        check(off['run']!=on['run'] and not used.intersection({off['run'],on['run']}),'duplicate trial')
        used.update([off['run'],on['run']])
        check(off['matchedConfig']==on['matchedConfig'] and off['matchedConfig'] and
              off['retrieved']==[] and on['retrieved']==[t['lesson']] and
              all(x['independentReceipt'] and x['complete'] is True for x in (off,on)),'unverified experiment')
        outcomes.append((t['block'],off['independent'],on['independent']))
    result=pair(outcomes)
    check(result['wins']>result['losses'] and result['exactP'] is not None and result['exactP']<.05,'insufficient transfer')
    return result

def transition(previous,new,index):
    check(REQUIRED==set(new) and all(new[k] for k in REQUIRED-{'experiments','counterexamples'}),'incomplete lesson')
    if previous:
        check(new['state'] in FLOW[previous['state']] and new['id']==previous['id'] and
              new['version']==previous['version']+1,'invalid transition')
        for k in ('experiments','counterexamples','evidence'):
            check(previous[k]==new[k][:len(previous[k])],'history dropped')
    else:
        check(new['state']=='proposed' and new['version']==1,'proposal required')
    if new['state'] in ('validated','promoted'):
        check(all(t['lesson']==new['id'] for t in new['experiments']),'wrong lesson')
        check(all(new[k]==previous[k] for k in ('scope','intervention','hypothesis')),'changed treatment')
        authorize(new['experiments'],index)

def ledger(path,anchor,index):
    data=[json.loads(line) for line in path.read_bytes().splitlines()]
    verify(data,anchor)
    latest={}
    for e in data:
        row=e['data']
        transition(latest.get(row['id']),row,index)
        latest[row['id']]=row
    return latest

def retrieve(latest,scope,enabled):
    return {key:r['intervention'] for key,r in latest.items() if enabled and r['state']=='promoted' and set(r['scope'])<=set(scope)}

def study():
    return ledger(HERE/'learning.jsonl',(HERE/'learning-anchor.txt').read_text().strip(),{})

if __name__=='__main__':
    print([(k,r['state']) for k,r in study().items()])
