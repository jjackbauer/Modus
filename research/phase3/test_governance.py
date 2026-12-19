import unittest
from governance import approved,compare,route,milestone,digest,fileset

class Guard(unittest.TestCase):
    def test_veto(self):
        d={'system':['type']}
        r={'design':d,'digest':digest(d),'votes':{r:dict(approve=True,evidence=['rule'],blockers=[]) for r in ('strategic','tactical','review')}}
        signed=dict(approved=digest(d),reviews=[r])
        self.assertEqual(approved(signed),d)
        r['votes']['review']['blockers']=['divergence']
        self.assertRaises(ValueError,approved,signed)
        r['votes']['review']['blockers']=[]
        d['system'].append('drift')
        self.assertRaises(ValueError,approved,signed)

    def test_no_shell_or_checkout_controls(self):
        fileset({'src/lib.rs':'fn x(){}'})
        for name in ['../x','.git/config','.github/workflows/x','/x','a;id','src//foo','src/./file','a/.git/config','./foo']:
            self.assertRaises(ValueError,fileset,{name:'x'})
        self.assertRaises(ValueError,fileset,{'a':'x','a/a':'y'})

    def test_no_skipping(self):
        w=[dict(id='a'),dict(id='b',requires=['a']),dict(id='c')]
        self.assertRaises(ValueError,milestone,w,dict(work='b',verified=[]))
        self.assertEqual(milestone(w,dict(work='b',verified=['a'])),w[1])
        self.assertRaises(ValueError,milestone,w,dict(work='c',verified=['b']))

    def test_recovery(self):
        h=dict(case='a',origin='product',invariant='lost',proof='observed',hypothesis='collision',intervention='lock')
        self.assertEqual(route([],h),'implementation')
        self.assertRaises(ValueError,route,[h],h)
        self.assertEqual(route([h],dict(h,origin='oracle',hypothesis='wrong target',refutes='collision',intervention='rebind')),'evaluation')

    def test_frontier(self):
        a=dict(contract='x',evaluator='y',scope=['a','b'],results=dict(a='pass',b='fail'),controls=True)
        self.assertFalse(compare(a,dict(a,results=dict(a='fail',b='pass')))['advance'])
        self.assertTrue(compare(a,dict(a,results=dict(a='pass',b='pass')))['advance'])
        self.assertRaises(ValueError,compare,a,dict(a,controls=False))
        self.assertRaises(ValueError,compare,a,dict(a,evaluator='other'))
