"""Repackage approved disclosure fields and unmodified experimental inputs. Excludes executables and model traces."""
from pathlib import Path
import hashlib,json,sys,zipfile
from recover import check, digest, HERE
from report import build

def export(base,old,target):
    known={}
    def write(key,data):
        info=zipfile.ZipInfo(key,(2026,12,19,0,0,0))
        info.compress_type=zipfile.ZIP_DEFLATED
        check(key not in known,'duplicate')
        known[key]=hashlib.sha256(data).hexdigest()
        z.writestr(info,data)
    def put(file,key):
        check(file.is_file() and not file.is_symlink() and '..' not in key and not key.startswith('/'),'unsafe member')
        write(key,file.read_bytes())
    with zipfile.ZipFile(target,'w',zipfile.ZIP_DEFLATED) as z:
        write('README.txt',b'Research evidence only. No release is implied. Never run untrusted Cargo builds on a personal machine.\n'
            b'Use offline git clone --branch main PATH/delivered.bundle DEST in an isolated workspace. For 1785762 use the original Git archive with its PAX revision.\n'
            b'See study/README.md and fixtures.json for exact bindings. SHA256SUMS covers research records and source objects.\n')
        for f in sorted(HERE.iterdir()):
            if f.suffix in ('.md','.jsonl','.json','.txt') and f.name not in ('dispatch.json','sealed.json'):
                put(f,'study/'+f.name)
        for f in sorted((HERE/'evidence').iterdir()):put(f,'study/evidence/'+f.name)
        for key,spec in json.loads((HERE/'fixtures.json').read_bytes()).items():
            if key not in ('1785762','e8f432b','ac3da4f','f3b9546'):continue
            path=old/key[:2]
            for name,pin in [('contract.json','contract'),(spec['design'],'approval'),(spec['input'],'hash')]:
                check(digest(path/name)==spec[pin],'historic identity')
                put(path/name,'inputs/'+key+'/'+name)
        for row in build()['current']:
            if not row['sessions']:continue
            run=row['run']
            op=base/run/'operator'
            check(digest(op/'trial.json')==row['trialHash'],'wrong trial')
            if row['product']:
                check(digest(op/'delivered.bundle')==row['bundle'],'source mismatch')
            for name in ('delivered.bundle','delivery.json','contract.json','design-*-1.json','remediation.json','remediation.jsonl','states.jsonl'):
                for f in sorted(op.glob(name)):put(f,'production/'+run+'/'+f.name)
            trial=json.loads((op/'trial.json').read_bytes())
            write('production/'+run+'/trees.json',json.dumps(trial['trees'],sort_keys=True,indent=2).encode())
            for f in sorted((op/'lesson-use').glob('*.json')):
                put(f,'production/'+run+'/lesson-use/'+f.name)
            for i,t in enumerate(trial['trees']):
                for commit in t['commits']:
                    f=op/('tree-'+str(i)+'-'+commit['sha']+'.patch')
                    check(digest(f)==commit['patchHash'],'commit patch mismatch')
                    if f.stat().st_size:put(f,'production/'+run+'/'+f.name)
                for key,ending in [('deltaHash','.patch'),('sourceHash','-'+t['head']+'.tar'),('pendingHash','-uncommitted.patch'),('stagedHash','-staged.patch')]:
                    f=op/('tree-'+str(i)+ending)
                    if not t.get(key):continue
                    check(digest(f)==t[key].removeprefix('sha256:'),'source receipt mismatch')
                    if f.stat().st_size:put(f,'production/'+run+'/'+f.name)
            record=HERE/'evidence'/(run+'-rejection.json')
            if record.exists():
                for observation in json.loads(record.read_bytes())['evidence']:
                    prefix=observation['scenario']+'-'+str(observation['step'])
                    for ext,field in [('png','frame'),('txt','ocr')]:
                        panel=op/'windows'/observation['folder']/(prefix+'.'+ext)
                        check(digest(panel)==observation[field],'review evidence changed')
                        put(panel,'production/'+run+'/review/'+observation['stepRevision']+'-'+panel.name)
            for name in ('visual/release.json','visual/linux.json','operator/delivery-qa.json','native/linux-proof.json','native/rollback-mutations.json','native/faults.json','windows/windows-faults.json'):
                f=op.parent/name
                if f.exists():put(f,'production/'+run+'/'+name)
        write('SHA256SUMS',''.join(v+'  '+k+'\n' for k,v in sorted(known.items())).encode())
    with zipfile.ZipFile(target) as reader:
        check(reader.testzip()==None and all(hashlib.sha256(reader.read(k)).hexdigest()==v for k,v in known.items()),'archive error')
    print(len(known),digest(target))

if __name__=='__main__':export(*map(Path,sys.argv[1:]))
