"""Diagnostic Cargo stage on fresh Linux CI. Never source or run a candidate launcher here."""
import json,os,re,subprocess,tomllib,uuid
from pathlib import Path
from web import require,run

def check(root,out):
    root=root.resolve()
    out.mkdir()
    invalid=[]
    for p in root.rglob('*'):
        require(not p.is_symlink(),'unsupported symlink')
    toolchain=tomllib.loads((root/'rust-toolchain.toml').read_text())['toolchain']['channel']
    require(re.fullmatch(r'1\.\d{2,3}\.\d{1,2}',toolchain),'toolchain pin required')
    image='rust:'+toolchain+'-bookworm'
    manifests=list(root.rglob('Cargo.toml'))
    for p in manifests:
        manifest=tomllib.loads(p.read_text())
        require(not re.search(r'\bgit\s*=|\bregistry\s*=',p.read_text()),'non-registry dependency')
    require(not any(p.name in ('config','config.toml') and p.parent.name=='.cargo' for p in root.rglob('*')),'custom Cargo settings')
    # One disposable volume per job, shared between trusted preparation and offline tests only.
    name='web-'+uuid.uuid4().hex
    run('docker','pull',image)
    print('RESOLVED',run('docker','image','inspect',image,'--format','{{index .RepoDigests 0}}'))
    cfg=root/'.devcontainer/devcontainer.json'
    if cfg.exists():
        for base,pin in re.findall(r'((?:debian|rust):[a-z0-9.\-]+)@sha256:([a-f0-9]+)',cfg.read_text()):
            run('docker','pull',base)
            print('RESOLVED',base,run('docker','image','inspect',base,'--format','{{index .RepoDigests 0}}'))
            try:
                run('docker','manifest','inspect',base+'@sha256:'+pin)
            except RuntimeError as exc:
                invalid.append('base-image')
                print('REFERENCE REJECTED',base,str(exc)[:200])
    print('builder',run('docker','image','inspect',image,'--format','{{.Id}}'))
    run('docker','volume','create',name)
    def stage(network,script):
        return run('docker','run','--rm','--network='+network,'--cap-drop=ALL','--security-opt=no-new-privileges',
                 '--user=15001:15001','--pids-limit=512','--memory=4g','--cpus=2','--read-only',
                 '--tmpfs=/tmp:rw,exec,size=500m','-v',str(root)+':/input:ro','-v',name+':/work',
                 '-e','CARGO_RESOLVER_INCOMPATIBLE_RUST_VERSIONS=fallback','-e','HOME=/work','-e','CARGO_HOME=/work/.cargo','-e','RUSTUP_HOME=/work/.rustup',
                 '-e','RUSTUP_TOOLCHAIN='+toolchain+'-x86_64-unknown-linux-gnu','-w','/work',image,
                 'sh','-euc',script,timeout=700)
    try:
        run('docker','run','--rm','--network=none','-v',name+':/work',image,'sh','-ec','touch /work/.initialized && chown 15001:15001 /work && stat -c %u /work')
        print(stage('bridge','''id; ls -ld /work; test -w /work
cp -r /usr/local/rustup /work/.rustup
rustup target add wasm32-unknown-unknown
cp -r /input /work/src
cd /work/src
if test -f Cargo.lock; then cargo fetch --locked; else cargo fetch; fi
cargo metadata --locked --no-deps --format-version=1 | head -c 1000'''))
        lock=stage('none','cat /work/src/Cargo.lock')
        tomllib.loads(lock)
        if (root/'Cargo.lock').exists():
            require((root/'Cargo.lock').read_bytes()==(lock+'\n').encode(),'lock drift')
        (out/'Cargo.lock').write_text(lock+'\n')
        print('LOCK SHA',stage('none','sha256sum /work/src/Cargo.lock'))
        clients=[]
        for m in manifests:
            d=tomllib.loads(m.read_text())
            if 'package' in d and ('cdylib' in d.get('lib',{}).get('crate-type',[]) or
                                   any(x in d.get('dependencies',{}) for x in ['wasm-bindgen','leptos','yew','web-sys'])):
                n=d['package']['name']
                require(re.fullmatch('[A-Za-z0-9_-]+',n),'package')
                clients.append(n)
        selection=''.join(' --exclude '+name for name in clients)
        try:
            print(stage('none','cd /work/src; cargo test --workspace --frozen --no-fail-fast'+selection)[-3500:])
        except (RuntimeError,ValueError) as e:
            print('NATIVE_FAILURE',str(e)[-12000:])
            invalid.append('native')
        if not clients: invalid.append('missing-client')
        for n in clients:
            try:
                print(stage('none','cd /work/src; cargo build --frozen --target wasm32-unknown-unknown -p '+n)[-1000:])
            except RuntimeError as e:
                print('WASM_FAILURE',str(e)[-18000:])
                invalid.append('wasm')
        if clients and 'wasm' not in invalid:
            hashes=stage('none',"find /work/src/target/wasm32-unknown-unknown/debug -maxdepth 1 -name '*.wasm' -exec sha256sum {} +")
            if not re.search(r'^[0-9a-f]{64}  ',hashes): invalid.append('empty-wasm')
            print('WASM_DIGESTS',hashes)
        if not (root/'Cargo.lock').is_file(): invalid.append('missing-source-lock')
        (out/'diagnosis.json').write_text(json.dumps({'failures':invalid,'acceptance':False}))
        require(not invalid,','.join(invalid))
    finally:
        run('docker','volume','rm',name)

if __name__=='__main__': check(Path('candidate'),Path('diagnostic'))
