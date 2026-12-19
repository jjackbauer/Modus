"""Offline preregistration only. No runner credentials or dispatch capability."""
import hashlib, random, math
from progress import pair
from recover import check
ARMS=('single','baseline','phase-I','adaptive','adaptive-lessons')
FIELDS=('model','provider','aggregateBudget','tools','tree','requirements','assets','runner','acceptance','access','evaluator')

def orders(seed):
    # Five distinct starting positions followed by the reversed square.
    names=list(ARMS)
    rng=random.Random(seed)
    rng.shuffle(names)
    base=[0,1,4,2,3]
    forward=[[names[(i+j)%5] for j in base] for i in range(5)]
    rows=forward+[row[::-1] for row in forward]
    rng.shuffle(rows)
    return rows

def interval(success,n):
    if not n:return None
    check(0<=success<=n,'counts')
    z=1.959963984540054
    p=success/n
    radius=z*math.sqrt((p*(1-p)+z*z/(4*n))/n)
    center=p+z*z/(2*n)
    return [max(0,(center-radius)/(1+z*z/n)),min(1,(center+radius)/(1+z*z/n))]

def compare(blocks,left='single',right='adaptive'):
    pairs=[]
    incomplete=[]
    for b in blocks:
        a,d=b[left],b[right]
        check(all(a[k] is not None and a[k]==d[k] for k in FIELDS),'confounded comparison')
        if any(t['independent'] is None for t in (a,d)):
            incomplete.append(b['id'])
        else:
            pairs.append((b['id'],a['independent'],d['independent']))
    check(len({b['id'] for b in blocks})==len(blocks),'duplicate assignment')
    result=pair(pairs)
    for name,i in [(left,1),(right,2)]:
        result[name]=dict(marginal95=interval(sum(row[i] for row in pairs),len(pairs)),
                         inclusiveUSD=sum(b[name]['production']+b[name]['upstream'] for b in blocks)
                         if blocks and all(b[name].get(k)!=None for b in blocks for k in ('production','upstream')) else None)
    return dict(**result,incomplete=incomplete,assigned=len(blocks))
