import hashlib, json
from recover import HERE,check

def admit(condition,requested):
    config=json.loads((HERE/'assets.json').read_bytes())
    scope=set(config['conditions'][condition])
    allowed={a['id']:a for a in config['assets'] if a['layer']!='evaluation' and set(a['scope'])<=scope}
    check(set(requested)<=allowed.keys(),'asset not declared in condition')
    for key in requested:
        a=allowed[key]
        if 'path' in a:
            body=(HERE.parents[1]/a['path']).read_bytes().replace(b'\r\n',b'\n')
            check(hashlib.sha256(body).hexdigest()==a['sha256'],'asset changed')
    return dict(available=sorted(allowed),selected=sorted(requested))

def repair_assets():
    return admit('historical-repair',['governed-repair','cargo-locked','four-vote-cache',
                 'local-persistence','daymark-fltk','daymark-design'])
