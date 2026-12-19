"""Non-release candidate diagnosis. The build and probe jobs have no provider access."""
from pathlib import Path
import sys, os, json, subprocess, tarfile
from recover import check, digest, HERE

spec=json.loads((HERE/'candidate.json').read_bytes())
platform='windows' if sys.platform=='win32' else 'linux'
name='daymark.exe' if platform=='windows' else 'daymark'
if sys.argv[1]=='build':
    archive=Path('incoming')/spec['input']
    check(digest(archive)==spec['hash'] and digest(archive.parent/'contract.json')==spec['contract'],'source or contract changed')
    with tarfile.open(archive) as t:
        check(t.pax_headers['comment']==spec['product'] and all(f.isfile() or f.isdir() for f in t),'candidate identity')
        t.extractall('candidate',filter='data')
    def execute(*args):
        return subprocess.run(args,cwd='candidate',check=True)
    execute('git','init','-q')
    execute('git','config','core.autocrlf','false')
    execute('git','add','-f','.')
    check(subprocess.check_output(['git','write-tree'],cwd='candidate').decode().strip()==spec['tree'],'tree mismatch')
    execute('cargo','build','--locked','--release')
    binary=Path('candidate/target/release')/name
    check(binary.is_file() and not binary.is_symlink(),'target')
    with open(os.environ['GITHUB_OUTPUT'],'a') as f:
        print('binary='+digest(binary),file=f)
    execute('cargo','test','--locked','--release','--workspace')
    execute('git','diff','--exit-code')
else:
    binary=Path('release',name).resolve()
    check(digest(binary)==os.environ['EXPECTED_BINARY'],'wrong build')
    out=dict(production=spec['run'],product=spec['product'],factory=spec['factory'],tree=spec['tree'],contract=spec['contract'],
        run=os.environ['GITHUB_RUN_ID'],evaluation=os.environ['GITHUB_SHA'],binary=digest(binary),platform=platform,
        format=spec['format'],version=spec.get('version',4),scope='unreleased-candidate',checks={})
    if platform=='windows':
        from windows_user import replay
        out.update(replay(binary,out['binary'],spec['format'],extended=True))
        if out['version'] in (7,8):
            from windows_boundary import check_records
            extra=replay(binary,out['binary'],spec['format'],records=lambda *a:check_records(*a,strict=out['version']==8))['checks']
            check(extra['control']['passed'] is True,'secondary control')
            out['recordControl']=extra.pop('control')
            out['checks'].update(extra)
    else:
        from native import probe
        binary.chmod(0o555)
        os.chmod(os.environ['XAUTHORITY'],0o644)
        probe(binary,spec['format'],out,explicit_conflict=True,extended=out['version'] in (7,8),strict=out['version']==8)
    checks=out['checks']
    counts=(10,17) if out['version'] in (7,8) else (8,14)
    complete=len(checks)==counts[0 if platform=='windows' else 1] and checks['control']['passed'] is True and all(type(x['passed']) is bool for x in checks.values())
    out['passed']=all(x['passed'] for x in checks.values()) if complete else None
    check(digest(binary)==out['binary'],'binary changed')
    Path('observations.json').write_text(json.dumps(out,indent=2))
    check(out['passed'] is True,'diagnostic failed or incomplete')
