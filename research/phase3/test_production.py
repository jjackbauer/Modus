import unittest
from governance import digest,approved
from production import parse,PIN,FILES
from implement import repair_plan
import hashlib,json

class Contract(unittest.TestCase):
    def make(self):
        docs=dict.fromkeys(FILES,'text')
        docs[FILES[1]]=json.dumps(dict(proposedClass='rust-web-local',localOnly=True,
            work=[dict(id='start',requires=[],cases=['x']),dict(id='next',requires=['start'],cases=['y'])]))
        docs[FILES[2]]=json.dumps(dict(cases=[dict(id='x',work='start'),dict(id='y',work='next')]))
        return dict(docs=docs,digest=hashlib.sha256(''.join(docs.values()).encode()).hexdigest(),proof=dict(fixture=PIN,controls=['C01','C02']))

    def test_pin(self):
        d=self.make()
        self.assertEqual(len(parse(d)[0]),2)
        for key in FILES:
            bad=self.make()
            bad['docs'][key]+='!'
            self.assertRaises(ValueError,parse,bad)
        d['proof']['fixture']='unknown'
        self.assertRaises(ValueError,parse,d)

    def test_planner_never_supplies_shell(self):
        votes={r:dict(approve=True,evidence=['x'],blockers=[]) for r in ('review','strategic','tactical')}
        plan=dict(inventory=dict(milestones=[dict(id=str(i)) for i in range(3)]),
                  approved=digest({'view':'test'}),reviews=[dict(design={'view':'test'},digest=digest({'view':'test'}),votes=votes)])
        req=dict(planning=dict(artifacts=plan),interfaces=['./local verify'],docs={'GOAL.md':'./local verify'})
        def run(command):
            out={'artifacts':{}}
            repair_plan(req,out,lambda *a:dict(commands={'1':[command]}),lambda *a,**kw:None)
            return out['artifacts']['inventory']['milestones'][1]['commands']
        for v in (-1,True,1,'shell'):
            self.assertRaises(ValueError,run,v)
        self.assertEqual(run(0),['./local verify'])
