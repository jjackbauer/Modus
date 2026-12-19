"""No provider access. Shape of this counter and its oracles belongs to this test only."""
import base64, concurrent.futures, shutil, tempfile
from web import CLASS,HERE,Worker,edit,require,run,json,os,Path,time,hashlib

def bind(obs,sha,wasm):
    require(obs['source']==sha and obs['wasm']==wasm,'stale_receipt')

def main(out):
    out.mkdir(exist_ok=False)
    sha=run('git','rev-parse','HEAD')
    report={'class':CLASS,'fixtureCommit':sha,'instances':[],'controls':{},
            'tools':{'devcontainer':run('devcontainer','--version'),'docker':run('docker','version','--format','{{.Server.Version}}')}}
    def reject(name,reason,action):
        try: action()
        except (RuntimeError,ValueError) as e:
            require(reason in str(e),str(e))
            report['controls'][name]=dict(detected='browser_absent' if name=='missing_browser' else reason,delivered=False)
        else: raise RuntimeError('undetected '+name)

    def trial(w,stage,step):
        sources={str(p.relative_to(w.root)): hashlib.sha256(p.read_bytes()).hexdigest()
                 for p in sorted(w.root.rglob('*')) if p.is_file() and '.devcontainer' not in p.parts}
        tree=hashlib.sha256(json.dumps(sources,sort_keys=True).encode()).hexdigest()
        hashes=w.build()
        w.start()
        result=w.probe('click',step)
        for key,ext in [('png','png'),('video','webm')]:
            raw=base64.b64decode(result.pop(key),validate=True)
            require(len(raw)>100,'empty capture')
            filename=f'{w.port}-{stage}.{ext}'
            (out/filename).write_bytes(raw)
            result[key+'Sha256']=hashlib.sha256(raw).hexdigest()
        result.update(api=hashes[0],source=sha,workspaceDigest=tree,files=sources)
        bind(result,sha,hashes[1])
        require(result['http']==result['browser']==result['start']+step,'wrong step')
        w.kill()
        w.start()
        result['restart']=w.probe('read')['start']
        require(result['restart']==result['http'],'lost_write')
        return result

    with tempfile.TemporaryDirectory() as temp, concurrent.futures.ThreadPoolExecutor(2) as pool:
        workers=[Worker(Path(temp)/name,port) for name,port in [('a',8123),('b',8124)]]
        a,b=workers
        try:
            for w in workers:
                shutil.copytree(HERE/'fixture',w.root)
                w.up()
            report['tools'].update(cargo=a.exec('cargo','--version'),rustc=a.exec('rustc','--version'))
            for stage,step in [('before',1),('after',3)]:
                if stage=='after':
                    for w in workers:
                        w.kill()
                        edit(w.root,'client/src/lib.rs','{ 1 }','{ 3 }')
                results=list(pool.map(lambda w:trial(w,stage,step),workers))
                for idx,(w,obs) in enumerate(zip(workers,results)):
                    if stage=='before':
                        report['instances'].append(dict(workspace=w.name,volume=w.volume,port=w.port,image=w.image))
                    row=report['instances'][idx]
                    row[stage]=obs
                    if stage=='after':
                        require(obs['start']==row['before']['http'] and obs['wasm']!=row['before']['wasm'],'stale change')
                    report['tools']['browser']=obs['version']
            reject('missing_browser','/absent/chromium',lambda:a.probe('missing'))
            reject('denied_path','denied',lambda:edit(a.root,'../b/client/src/lib.rs','{ 3 }','{ 4 }'))
            reject('stale_receipt','stale_receipt',lambda:bind(report['instances'][0]['before'],sha,results[0]['wasm']))
            extra=a.probe('click',3)
            require(extra['http']==extra['browser']==results[0]['http']+3 and
                    b.probe('read')['start']==results[1]['http'],'shared store')
            report['asymmetric']=[extra['http'], results[1]['http']]
            a.kill()
            edit(a.root,'server/src/main.rs','commit(path,count);','/* discard */')
            reject('broken_write','lost_write',lambda:trial(a,'mutant',3))
            a.close()
            require(b.probe('read')['start']==results[1]['http'],'isolation')
            report['peerAfterTeardown']=results[1]['http']
        finally:
            for w in workers: w.close()
    print('OBSERVATIONS '+json.dumps(report),flush=True)
    (out/'observations.json').write_text(json.dumps(report,indent=2))

if __name__=='__main__': main(Path('observations'))
