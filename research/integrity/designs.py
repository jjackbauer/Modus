"""Audit independent historical votes. Empty votes do not reveal the cause of a pre-vote rejection."""
import json
from pathlib import Path
import sys
import zipfile
import hashlib


def audit(folder):
    for path in sorted(folder.glob('*.json')):
        trial=json.loads(path.read_bytes())
        rounds=trial['designReviews']
        if len(rounds)!=4 or any(d['approved'] for d in rounds):
            continue
        with zipfile.ZipFile(str(path)+'.zip') as z:
            for r in rounds:
                data=next(z.read(f) for f in z.namelist() if f.startswith('design-') and f.endswith('-'+str(r['round'])+'.json'))
                if hashlib.sha256(data).hexdigest()!=r['hash']:
                    raise ValueError('changed design receipt')
                record=json.loads(data)
                votes=record['Votes']
                dissent=[v for v in votes if (v['SystemDecision'],v['ScreenDecision'])!=('approve','approve')]
                yield dict(run=trial['run'],round=r['round'],digest=r['Digest'],votes=len(votes),
                    dissent=[dict(role=v['Role'],system=v['SystemDecision'],screen=v['ScreenDecision'],
                                  finding=v.get('Finding')) for v in dissent])


if __name__=='__main__':
    for r in audit(Path(sys.argv[1])):
        print(json.dumps(r))
