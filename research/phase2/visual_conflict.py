"""Validate disputed observations and stage just the nine known panels, without a candidate process."""
from pathlib import Path
import json, hashlib, shutil, sys, runpy
from PIL import Image
from recover import check, HERE, digest

def examine(op,run):
    review,=op.glob('qa-review-*.json')
    qa=json.loads(review.read_bytes())
    found=[p for p in (op/'windows').glob('*/visual.json') if json.loads(p.read_bytes())['phase']=='delivery']
    meta,=found
    folder=meta.parent
    visual=json.loads(meta.read_bytes())
    approved=json.loads((folder/'approved.json').read_bytes())
    design=approved['Design']
    check('sha256:'+hashlib.sha256(design.encode()).hexdigest()==qa['Digest']==visual['design']==approved['Digest']
          and qa['head']==visual['head'] and qa['contract']==visual['contract'] and visual['passed'] and visual['pointer'],'binding')
    validator=runpy.run_path(str(HERE.parents[1]/'WIP/Wip.Factory.Host/Factory/design_review.py'))
    measurements={}
    for state in ['editor','required']:
        panel=folder/('qa-'+state+'.png')
        key=qa['vision']['Images'][state]
        check(key==visual['captures'][panel.name]=='sha256:'+digest(panel),'wrong screen')
        im=Image.open(panel)
        check(im.size==(920,640),'client')
        colors=json.loads(design)['designSystem']['colors']
        validator['check'](im,colors,'editor' if state=='editor' else 'invalid')
        error=validator['rgb'](colors['error'])
        f,=[f for f in qa['vision']['Findings'] if f['state']==state]
        measurements[state]=dict(hash=key,choice=f['choice'],finding=f['finding'],
          strip=validator['count'](im,(260,450,856,492),error),badge=validator['count'](im,(320,147,412,169),error))
    return dict(run=run,head=qa['head'],design=qa['Digest'],contract=qa['contract'],review=digest(review),
        meta=digest(meta),approval=digest(folder/'approved.json'),panels=measurements),folder

if __name__=='__main__':
    if len(sys.argv)==2:
        rows=[examine(Path(sys.argv[1])/run/'operator',run)[0] for run in ('50459874109','50459877947','50459884022')]
        check(len({r['design'] for r in rows})==1,'design drift')
        for name in ('editor','required'):
            check(len({r['panels'][name]['hash'] for r in rows})==1 and
                  {r['panels'][name]['choice'] for r in rows}=={'pass','rework'},'no contradiction')
        (HERE/'evidence/visual-conflict.json').write_text(json.dumps(rows,indent=2))
    else:
        row,folder=examine(Path('incoming'),'50459884022')
        check(row==json.loads((HERE/'evidence/visual-conflict.json').read_bytes())[-1],'unbound dispute')
        out=Path('panels')
        out.mkdir()
        for p in [folder/'visual.json',folder/'approved.json',*folder.glob('qa-*.png')]:
            check(p.is_file() and not p.is_symlink(),'unexpected panel')
            shutil.copyfile(p,out/p.name)
