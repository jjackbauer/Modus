"""Frozen legacy log counter. Known defect: final unterminated line is ignored."""
import json
import sys

result={}
for line in sys.stdin:
    if not line.endswith('\n'):
        continue
    fields=line.rstrip('\n').split('|')
    if len(fields)!=3 or fields[1] not in ('warn','error'):
        continue
    key=fields[0]
    result[key]=result.get(key,0)+1
print(json.dumps(result,sort_keys=True))
