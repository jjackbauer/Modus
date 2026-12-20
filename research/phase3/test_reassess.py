import unittest
from copy import deepcopy
from reassess import validate

class Audit(unittest.TestCase):
    def setUp(self):
        self.keys=['a','b']
        self.record=dict(approve=True,blockers=[],judgments={key:dict(status='refuted',basis='example assertion') for key in self.keys})
    def test_complete(self):
        validate(self.record,self.keys)
    def test_fail_closed(self):
        for defect in ('missing','extra','open','unsupported','empty','active'):
            with self.subTest(defect=defect):
                vote=deepcopy(self.record)
                j=vote['judgments']
                if defect=='missing':del j['a']
                if defect=='extra':j['c']=j['b']
                if defect=='open':j['b']['status']='open'
                if defect=='unsupported':j['a']['status']='ignored'
                if defect=='empty':j['b']['basis']=' '
                if defect=='active':vote['blockers']=['contradiction']
                with self.assertRaises(ValueError):validate(vote,self.keys)
    def test_veto(self):
        self.record.update(approve=False,blockers=['b unresolved'])
        self.record['judgments']['b']['status']='open'
        validate(self.record,self.keys)
