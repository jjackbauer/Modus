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

class Dissent(unittest.TestCase):
    def test_conflicting_channels(self):
        from reassess import reconcile
        v=dict(approve=False,blockers=['9-1: first','9-1: second','NEW: no ID','8-1: separate'],
               judgments={'9-1':dict(status='resolved',basis='tested'),
                          '9-2':dict(status='open',basis='missing observation')})
        raw=deepcopy(v)
        validate(v,v['judgments'])
        reconcile(v)
        self.assertEqual(v['objections']['ids'],['9-1','9-2'])
        self.assertEqual(v['objections']['summaryOnly'],['9-1'])
        self.assertEqual(v['objections']['rowOnly'],['9-2'])
        self.assertEqual(v['objections']['named']['9-1'],raw['blockers'][:2])
        self.assertEqual(v['objections']['unassigned'],raw['blockers'][2:])
        self.assertEqual(v['blockers'],raw['blockers']+['9-2: missing observation'])
        self.assertEqual(v['judgments'],raw['judgments'])
        self.assertFalse(v['approve'])

    def test_open_row_blocks_even_without_summary(self):
        from reassess import reconcile
        v=dict(approve=True,blockers=[],judgments={'1-1':dict(status='open',basis='missed')})
        with self.assertRaises(ValueError):reconcile(v)

    def test_unassigned_veto(self):
        from reassess import reconcile
        v=dict(approve=False,blockers=['new objection'],judgments={'1-1':dict(status='outside',basis='later')})
        reconcile(v)
        self.assertEqual(v['objections']['unassigned'],['new objection'])
        self.assertFalse(v['approve'])
