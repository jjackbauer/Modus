"""Admission follows the dependency graph, including all verified ancestors."""
import unittest
from governance import milestone

class Prerequisites(unittest.TestCase):
    def setUp(self):
        self.work=[dict(id=name,requires=list(parents)) for name,parents in
                   [('A',''),('B','A'),('C','B'),('X','A'),('D','CX'),('Z','D')]]

    def admit(self,verified,work='C'):
        return milestone(self.work,dict(work=work,verified=verified))

    def test_incomplete_ancestry(self):
        for state in (['B'],['B','X'],['C','X','A']):
            with self.subTest(state=state),self.assertRaises(ValueError):
                self.admit(state,'D' if 'C' in state else 'C')

    def test_branch_order_is_not_execution_order(self):
        self.assertEqual(self.admit(['B','A']),self.work[2])
        self.assertEqual(self.admit(['X','A','B']),self.work[2])
        self.assertEqual(self.admit(['X','B','C','A'],'D'),self.work[4])

    def test_invalid_receipt_shape(self):
        for state in ('AB',{'A':False,'B':False},['A','B','B'],['A','B',[]],['A','B','?'],None):
            with self.subTest(state=state),self.assertRaises(ValueError):
                self.admit(state)

    def test_current_work_cannot_already_be_approved(self):
        for state in (list('ABC'),list('ABCXDZ')):
            with self.subTest(state=state),self.assertRaises(ValueError):
                self.admit(state)
