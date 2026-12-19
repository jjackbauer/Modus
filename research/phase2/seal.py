"""Hand off only fixed-format identities through the reusable workflow boundary."""
import json, os, re
from pathlib import Path
from recover import HERE, check, digest

def pin(data,fmt,run,revision):
    check(fmt in ('tsv','json') and data['factorySha']==revision and data['runId']==run
          and data['windowsBinary']=='daymark.exe','wrong handoff')
    out=dict(format=fmt,runId=run)
    for k,n in [('mergedSha',40),('mergedTreeSha',40),('factorySha',40),('bundleSha256',64),('windowsBinarySha256',64),('contractDigest',64)]:
        check(re.fullmatch(('sha256:' if k=='contractDigest' else '')+'[0-9a-f]{'+str(n)+'}',data[k]),'unexpected identity')
        out[k]=data[k]
    return out

if __name__=='__main__':
    fmt=os.environ.get('STORAGE')
    if fmt:
        delivery=json.loads(Path('incoming/delivery.json').read_bytes())
        data=dict(pin(delivery,fmt,os.environ['GITHUB_RUN_ID'],os.environ['GITHUB_SHA']),version=8 if fmt=='json' else 4)
    else:
        data=json.loads((HERE/'sealed.json').read_bytes())
    check(re.fullmatch('[0-9]+',data['runId']),'bad source')
    with open(os.environ['GITHUB_OUTPUT'],'a') as output:
        print('source='+data['runId'],file=output)
        print('sealed='+json.dumps(data,separators=(',',':')),file=output)
