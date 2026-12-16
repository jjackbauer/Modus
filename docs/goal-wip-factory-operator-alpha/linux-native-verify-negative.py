"""Negative boundary tests; no fixture is ever an accepted release."""
import os,tempfile,json,hashlib,subprocess,pathlib,sys
driver=pathlib.Path(__file__).with_name("linux-native-verify.py")
with tempfile.TemporaryDirectory() as tmp:
    root=pathlib.Path(tmp); incoming=root/'windows'; incoming.mkdir(); out=root/'linux'
    bundle=incoming/'delivered.bundle'; bundle.write_bytes(b'not-a-real-bundle')
    contract=incoming/'contract.json'
    exe=incoming/'native-executable'/'windows'/'todo.exe'
    exe.parent.mkdir(parents=True); exe.write_bytes(b'MZ-not-a-real-binary')
    sha=lambda p:hashlib.sha256(p.read_bytes()).hexdigest()
    delivery={'factorySha':'trial','runId':'fixture','bundleSha256':sha(bundle),'mergedSha':'none','mergedTreeSha':'none',
              'windowsBinary':'todo.exe','windowsBinarySha256':sha(exe)}
    def check(n,expected,mutate=None):
        contract.write_text(json.dumps({'desktop':[{'id':f'AC-{i}','steps':['see:Tasks']} for i in range(1,n+1)]}))
        data={**delivery,'contractDigest':'sha256:'+sha(contract)}
        if mutate: mutate(data)
        (incoming/'delivery.json').write_text(json.dumps(data))
        result=subprocess.run([sys.executable,'-I',str(driver),str(incoming),str(out)],env={**os.environ,'GITHUB_SHA':'trial','GITHUB_RUN_ID':'fixture'},text=True,capture_output=True)
        assert result.returncode!=0 and expected in result.stderr, result.stderr
        assert not (out/'linux-proof.json').exists()
    check(1, 'six frozen scenario identities required')
    check(6, 'source bundle mismatch',lambda d:d.update(bundleSha256='0'*64))
    check(6, 'Windows executable hash mismatch',lambda d:d.update(windowsBinarySha256='0'*64))
    check(6, 'invalid Windows executable identity',lambda d:d.update(windowsBinary='../todo.exe'))
    print('4 negative artifact/contract verification cases passed; no release proof created.')