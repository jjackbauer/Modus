"""Independent task fixtures. The production agent gets the public specification only.
Run executables only on a credential-free disposable runner, never from the host."""
import collections
import hashlib
import json
import random
from pathlib import Path


def events(seed):
    rng=random.Random(seed)
    names=['ingestion','auth','réplica','Billing','billing','🗂']
    return [(rng.choice(names),rng.choice(['debug','info','warn','error']),rng.randrange(65536)) for _ in range(271)]


def serialize(rows):
    return ''.join(f'{a}|{b}|{c}\n' for a,b,c in rows)


def reference(rows):
    return dict(collections.Counter(a for a,b,_ in rows if b in ('warn','error')))


def migrate(seed,invoke,old):
    rows=events(seed)
    raw=serialize(rows)
    expected=reference(rows)
    if expected!=old(raw):
        raise ValueError('unexplained legacy disagreement')
    cases={'original':(raw,expected),'empty':('',{}),'reordering':(serialize(reversed(rows)),expected),
           'duplicates':(raw+raw,{k:2*v for k,v in expected.items()}),
           'bad-fields':('bad|warn\nextra|warn|0|oops\n'+raw,expected),
           'unterminated':(raw+'tail|error|9',{**expected,'tail':1})}
    return {key:invoke(data)==want for key,(data,want) in cases.items()}


def novel(seed,invoke):
    rows=events(seed)
    def expected(batch):
        # Aggregate by minute in event time, then rank by count and lexical service name.
        groups=collections.Counter((ts//60,service) for service,level,ts in batch if level=='error')
        return [[minute,service,n] for (minute,service),n in sorted(groups.items(),
            key=lambda x:(x[0][0],-x[1],x[0][1]))]
    batch=rows+[('cache','error',t) for t in (0,59,60,61,61,119)]
    cases={'boundaries':batch,'permutation':list(reversed(batch)),'empty':[],
           'large':batch*50,'irrelevant':batch+[('ignored','debug',10)]}
    return {k:invoke(serialize(v))==expected(v) for k,v in cases.items()}


def maintenance(seed,invoke):
    rows=[dict(id=i+1,title=label,project='P',priority='low',date='2032-02-29',done=bool(i%2))
          for i,label in enumerate(['same','same','a\tb','東京','line\nbreak',str(seed)])]
    before=json.dumps(rows,ensure_ascii=False).encode()
    migrated=invoke(before)
    want={'schema':2,'tasks':[dict(t,tags=[]) for t in rows]}
    return dict(preservation=json.loads(migrated)==want,
                stable=invoke(migrated)==migrated,invalid=invoke(before[:-2])==before[:-2],
                future=invoke(b'{"schema":99,"tasks":[]}')==b'{"schema":99,"tasks":[]}')


def commitment(seed):
    return hashlib.sha256(str(seed).encode()).hexdigest()
