"""Keep the private original. Only send history used by dispatch and stagnation checks."""
from pathlib import Path
import json,sys
from governance import digest,route,enc
from web import require

def project(request):
    require(request.get('event')=='implement' and 'historyProjection' not in request,'need original implementation input')
    history=request.get('findings',[])
    require(len(history)>1,'nothing to project')
    before=route(history[:-1],history[-1])
    summary=[dict(case=e['case'],invariant=e['invariant'],hypothesis=e['hypothesis'],
                  intervention=e['intervention'],originalDigest=digest(e)) for e in history[:-1]]
    require(before==route(summary,history[-1]),'routing drift')
    return dict(request,findings=summary+[history[-1]],historyProjection=digest(history))

if __name__=='__main__':
    src,dst=map(Path,sys.argv[1:])
    req=json.loads(src.read_bytes())
    data=enc(project(req)).encode()
    with dst.open('xb') as out: out.write(data)
    print('full bytes',len(enc(req).encode()),'projected bytes',len(data))
