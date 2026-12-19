"""In-memory image fixtures for deterministic visual QA. No provider requests."""
import json
import runpy
import sys
from pathlib import Path
from PIL import Image

checker=runpy.run_path(str(Path(__file__).resolve().parents[2]/'WIP/Wip.Factory.Host/Factory/design_review.py'))
states={'empty':'empty','editor':'editor','required':'invalid','created':'unchecked',
        'completed':'checked','active-empty':'empty','completed-view':'checked',
        'reopened-empty':'empty','reopened':'unchecked'}
# Region perturbations in the fixed profile's client coordinates.
mutations={
    'missing-control':('editor',(718,528,856,570),'white'),
    'wrong-accent':('empty',(748,32,888,74),'red'),
    'missing-feedback':('required',(260,450,856,492),'white'),
    'truncated-title':('created',(315,230,449,269),'white'),
    'missing-checkbox':('created',(248,235,277,269),'white'),
    'overlap':('created',(366,216,532,273),'black'),
    'missing-filter-input':('empty',(306,102,779,146),'white'),
    'missing-navigation-text':('empty',(57,153,171,296),'#19223c'),
    'clipped-canvas':('empty',None,None),
    'incorrect-state':('completed',None,None),
}


def evaluate(home):
    binding=json.loads((home/'approved.json').read_bytes())
    colors=json.loads(binding['Design'])['designSystem']['colors']
    def accepts(image,state):
        try:
            checker['check'](image,colors,state,binding['priority'])
            return True
        except RuntimeError:
            return False
    frames={k:Image.open(home/('qa-'+k+'.png')).convert('RGB') for k in states}
    controls={k:accepts(im,states[k]) for k,im in frames.items()}
    outcomes={}
    for defect,(key,box,color) in mutations.items():
        im,offset=checker['client'](frames[key])
        if box:
            im.paste(color,box)
        elif defect=='clipped-canvas':
            im=im.crop((0,0,815,640))
        else:
            im=frames['created']
        outcomes[defect]=accepts(im,states[key])
    return dict(controls=controls,mutantAccepted=outcomes)


if __name__=='__main__':
    print(json.dumps(evaluate(Path(sys.argv[1])),indent=2))
