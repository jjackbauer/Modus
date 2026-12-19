import unittest
from gate_dependencies import project
from governance import digest, milestone
from implement import implement

class Dependencies(unittest.TestCase):
    def setUp(self):
        self.work=[dict(id=k,requires=list(req),cases=[k.lower()]) for k,req in
                   [('A',''),('B','A'),('C','B'),('D','C'),('E','A'),('F','DE')]]
        self.plan=dict(milestones=[dict(id='B',commands=['./app verify'])])
        self.goal='| ./app verify | full suite |'
        self.gate=dict(command='./app verify',cases=['d','c'])

    def test_no_authority(self):
        original=digest(self.work)
        p=project(self.work,self.work[1],self.gate,self.plan,self.goal)
        self.assertEqual(p['dependencies'],[dict(owner='C',cases=['c']),dict(owner='D',cases=['d'])])
        self.assertEqual(original,digest(self.work))
        with self.assertRaises(ValueError):
            milestone(self.work,dict(work='C',verified=['A'],gateDependencies=self.gate))

    def test_reject_unrelated_and_overreach(self):
        for cases in ([],['c','c'],['a'],['b'],['e'],['f'],['z'],'c'):
            with self.assertRaises(ValueError):
                project(self.work,self.work[1],dict(self.gate,cases=cases),self.plan,self.goal)
        for gate,goal in [(dict(self.gate,accepted=True),self.goal),
                          (self.gate,'| ./app verify extra |'),(dict(self.gate,command='./app'),self.goal)]:
            with self.assertRaises(ValueError):
                project(self.work,self.work[1],gate,self.plan,goal)

    def test_both_roles_see_same_dependencies_and_veto_stands(self):
        votes={r:dict(approve=True,evidence=['ok'],blockers=[]) for r in ('strategic','tactical','review')}
        plan=dict(inventory=dict(self.plan,roleMatrix={}),architecture={},approved=digest({}),
                  reviews=[dict(design={},digest=digest({}),votes=votes)])
        req=dict(work='B',verified=['A'],gateDependencies=self.gate,docs={'GOAL.md':self.goal},
                 planning=dict(contract='pin',state='design-approved',artifacts=plan),files={},base=digest({}))
        out=dict(contract='pin',artifacts={},accepted=False)
        seen=[]
        def call(role,task,ctx,limit):
            seen.append((role,digest(ctx['gateDependencies'])))
            if role=='implementation': return dict(files={'test.rs':'x'})
            return dict(approve=False,blockers=['missing'],unverified=[],
                        evidence=[dict(path='test.rs',line=1,trace='x',negative='y')])
        implement(self.work,req,out,call,lambda *a,**kw:None)
        self.assertEqual([r for r,h in seen],['implementation','delivery-review'])
        self.assertEqual(seen[0][1],seen[1][1])
        self.assertEqual(out['state'],'review-veto')
        self.assertFalse(out['accepted'])
