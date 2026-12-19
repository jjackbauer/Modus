"""Evaluator-only functional adapters. Callers supply a credential-free disposable product boundary."""
import json, random, copy, collections
from recover import check

def evolution(invoke,seed):
    """invoke(old_bytes, command_objects) returns a new snapshot and one reply per command."""
    records=[dict(id=i+1,title=name,project='North',done=False,priority='low',date='2032-02-29')
             for i,name in enumerate(('Café','same','same','a\tb','東京',str(seed)))]
    data=json.dumps(records,ensure_ascii=False).encode()
    v2=dict(schema=2,tasks=[dict(t,tags=[],notes='') for t in records])
    after,answers=invoke(data,[{'action':'list'}])
    result={'upgrade':json.loads(after)==v2 and answers==[v2['tasks']]}
    requests=[dict(action='annotate',id=3,tags=['rare','🌐'],notes='a\n"b'),dict(action='search',text='RARE'),
              dict(action='sort',by='title',tie='id'),dict(action='export')]
    changed,response=invoke(after,requests)
    wanted=copy.deepcopy(v2)
    wanted['tasks'][2].update(tags=['rare','🌐'],notes='a\n"b')
    result.update(newProperties=json.loads(changed)==wanted,search=response[1]==[wanted['tasks'][2]],
        sort=response[2]==sorted(wanted['tasks'],key=lambda t:(t['title'],t['id'])),
        exported=response[3]==wanted)
    restored,_=invoke(b'[]',[dict(action='import',document=response[3])])
    reopened,rows=invoke(restored,[dict(action='list')])
    result['roundTrip']=json.loads(reopened)==wanted and rows==[wanted['tasks']]
    bad=copy.deepcopy(wanted)
    bad['tasks'][0]['id']=3
    recovered,errors=invoke(changed,[dict(action='import',document=bad)])
    result['atomicImport']=recovered==changed and errors==['rejected']
    for name,raw in [('future',b'{"schema":99,"tasks":[]}'),('truncated',data[:-1])]:
        current,errors=invoke(raw,[dict(action='delete',id=1)])
        result[name]=current==raw and errors==['rejected']
    return result

def inspection(invoke,seed,size=100000):
    """Line-delimited JSON, UTC integer seconds. Malformed rows count independently of filters."""
    rng=random.Random(seed)
    events=[dict(timestamp=t,service=s,level=l,message=str(i)+' 🌐')
            for i,(t,s,l) in enumerate([(59,'billing','error'),(60,'billing','error'),(61,'Billing','warn'),(3600,'billing','error'),(3599,'billing','error'),(58,'billing','error'),(62,'billing','error')]+[
                (rng.randrange(7200),rng.choice(['billing','Billing','東京']),rng.choice(['warn','info','error'])) for _ in range(size)])]
    malformed=['{','[]','{}','{"timestamp":true,"service":"billing","level":"error","message":"err"}']
    def test(rows):
        stream='\n'.join(malformed+[json.dumps(row,ensure_ascii=False) for row in rows])
        filtered=[row for row in rows if row['service']=='billing' and row['level']=='error' and 59<=row['timestamp']<3600]
        grouped=collections.Counter(row['timestamp']//60 for row in filtered)
        request=dict(service='billing',level='error',start=59,end=3600,bucket=60,offset=1,limit=7)
        response=invoke(stream,request)
        return dict(malformed=response['invalid']==len(malformed),count=response['total']==len(filtered),
                    inspect=response['rows']==filtered[1:8],time=response['series']==[list(r) for r in sorted(grouped.items())],
                    export=[json.loads(line) for line in response['export'].splitlines()]==filtered)
    return {prefix+'/'+k:v for prefix,rows in [('initial',events),('reversed',events[::-1]),('empty',[])]
            for k,v in test(rows).items()}
