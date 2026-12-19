"""Historical profile for the independent evaluation of cold pilot 1."""
import json
import runpy
import sys
from pathlib import Path

adapter=runpy.run_path(str(Path(__file__).with_name("daymark.py")))
result=adapter['probe'](Path(sys.argv[1]).resolve(),legacy_tsv=True)
Path("tsv-result.json").write_text(json.dumps(result,indent=2))
if not result['checks']['control']['passed']:
    raise RuntimeError('TSV calibration failed')
