"""Reproduce a managed Cargo artifact without synthesizing dependency data.

Controller must authenticate the artifact's workflow, revision, job and digest.
Only the selected Cargo.lock crosses from the trusted preparation step.
"""
from pathlib import Path
import re,hashlib,json,sys,tomllib,zipfile
from governance import digest,fileset
from web import require

def resolve(base,blob,expected):
    fileset(base)
    require(hashlib.sha256(blob).hexdigest()==expected,'worker digest')
    lock=tomllib.loads(blob.decode())
    require(lock['version'] in (3,4) and lock['package'],'Cargo lock schema')
    root=tomllib.loads(base['Cargo.toml'])['workspace']
    expected_members={tomllib.loads(base[k+'/Cargo.toml'])['package']['name'] for k in root['members']}
    actual=set()
    for row in lock['package']:
        if 'source' in row:
            require(row['source']=='registry+https://github.com/rust-lang/crates.io-index' and
                    re.fullmatch('[0-9a-f]{64}',row['checksum']),'unsupported package source')
        else:
            actual.add(row['name'])
    require(actual==expected_members,'wrong workspace')
    after=base|{'Cargo.lock':blob.decode()}
    fileset(after)
    require(after!=base,'unchanged resolution')
    return after

def replay(base,blob,record,previous,commit):
    """Bind the exact historical resolution to the adjacent source and job.
    The caller authenticates the checkpoint and its workflow independently.
    """
    require(record['kind']==commit['kind']=='cargo-resolved' and
            record['accepted'] is False,'resolution cannot grant acceptance')
    job=record['job']
    require(type(job['job']) is int and job['job']>0 and type(commit['run']) is int
            and job['job']==commit['run'],'resolution run')
    require(job['product']==previous['sha'] and job['tree']==previous['tree']
            and all(re.fullmatch(r'[0-9a-f]{40}',job[k]) for k in ('product','tree')),
            'resolution parent')
    require(job['base']==record['base']==commit['base']==digest(base),'resolution baseline')
    require(job['lock']==commit['lock'],'resolution digest')
    after=resolve(base,blob,commit['lock'])
    require(record['files']==commit['files']==digest(after),'resolution output')
    return after


def stage(root,archive,metadata,out):
    m=json.loads(metadata.read_bytes())
    require(m['archive']==hashlib.sha256(archive.read_bytes()).hexdigest(),'artifact hash')
    with zipfile.ZipFile(archive) as z:
        entry,=[p for p in z.infolist() if p.filename=='Cargo.lock']
        require(0<entry.file_size<=100000,'lock size')
        blob=z.read(entry)
    paths=list(root.rglob('*'))
    require(not any(p.is_symlink() for p in paths),'unsafe baseline')
    base={p.relative_to(root).as_posix():p.read_bytes().decode() for p in paths if p.is_file()}
    require(m['base']==digest(base),'tree binding')
    files=resolve(base,blob,m['lock'])
    out.mkdir(exist_ok=False,mode=0o700)
    (out/'Cargo.lock').write_bytes(blob)
    event=dict(kind='cargo-resolved',base=m['base'],files=digest(files),job=m,accepted=False)
    (out/'event.json').write_text(json.dumps(event,indent=2))
    return event

if __name__=='__main__':print(json.dumps(stage(*map(Path,sys.argv[1:]))))
