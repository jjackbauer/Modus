"""Post-qualification adversarial holdout. Never changes earlier qualification results."""
import os,json
from pathlib import Path
from recover import HERE,check,digest
from native import probe

binary=Path('release/daymark').resolve()
receipt=json.loads((HERE/'evidence/50463774404-linux.json').read_bytes())
check(receipt['passed'] and receipt['binary']==digest(binary)==os.environ['EXPECTED_BINARY'],'wrong holdout input')
out={k:receipt[k] for k in ['product','production','tree','factory','contract','binary','platform','format']}
out.update(run=os.environ['GITHUB_RUN_ID'],evaluation=os.environ['GITHUB_SHA'],scope='adversarial holdout',
           checks={},version=5,adapter=digest(HERE/'native.py'))
binary.chmod(0o555)
os.chmod(os.environ['XAUTHORITY'],0o644)
probe(binary,'json',out,explicit_conflict=True,stress=True)
check(digest(binary)==receipt['binary'],'binary drift')
checks=out['checks']
ok=len(checks)==4 and checks['control']['passed'] is True and all(type(v['passed']) is bool for v in checks.values())
out['passed']=all(v['passed'] for v in checks.values()) if ok else None
Path('observations.json').write_text(json.dumps(out,indent=2))
check(out['passed'] is True,'holdout failed or uncalibrated')
