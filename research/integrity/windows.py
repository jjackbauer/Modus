"""Credential-free Windows verifier. Accept only an identity-bound reviewed binary."""
from pathlib import Path
import hashlib
import json
import os
import re
import runpy
import sys

def evaluate(folder, output, run, sha):
    delivery = json.loads((folder/'delivery.json').read_bytes())
    name=delivery['windowsBinary']
    if delivery['factorySha']!=sha or delivery['runId']!=run or not re.fullmatch('[A-Za-z0-9_-]+[.]exe',name):
        raise ValueError('unexpected Windows delivery')
    executable=folder/'native-executable/windows'/name
    expected=delivery['windowsBinarySha256']
    def verify():
        if executable.is_symlink() or hashlib.sha256(executable.read_bytes()).hexdigest()!=expected:
            raise ValueError('Windows binary changed')
    verify()
    result=runpy.run_path(str(Path(__file__).with_name('daymark.py')))['probe'](executable.resolve(),legacy_tsv=os.environ.get('MODUS_STORAGE')=='tsv')
    verify()
    result.update(run=run,factory=sha,product=delivery['mergedSha'],contract=delivery['contractDigest'])
    output.write_text(json.dumps(result,indent=2))
    runpy.run_path(str(Path(__file__).with_name('integrity.py')))['validate'](
        ['durable-write','recoverable-read','schema','atomic-replace'],expected,result)


if __name__=='__main__':
    evaluate(Path(sys.argv[1]),Path(sys.argv[2]),os.environ['GITHUB_RUN_ID'],os.environ['GITHUB_SHA'])
