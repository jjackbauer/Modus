import unittest
from project_history import project
from governance import digest

class Projection(unittest.TestCase):
    def setUp(self):
        self.a=dict(case='x',invariant='build',origin='product',proof={'large':'data'},hypothesis='a',intervention='i')
        self.b=dict(self.a,hypothesis='b',refutes='a',intervention='j')
        self.req=dict(event='implement',findings=[self.a,self.b],docs={'goal':'x'},files={'foo':'data'})
    def test_preserve(self):
        p=project(self.req)
        self.assertEqual(p['historyProjection'],digest(self.req['findings']))
        self.assertEqual(p['findings'][-1],self.b)
        self.assertEqual(p['files'],self.req['files'])
        self.assertEqual(p['docs'],self.req['docs'])
        self.assertNotIn('proof',p['findings'][0])
        self.assertRaises(ValueError,project,p)
    def test_stagnation(self):
        self.assertRaises(ValueError,project,dict(self.req,findings=[self.a,dict(self.b,hypothesis='a')]))
