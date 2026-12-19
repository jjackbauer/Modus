import unittest
from collections import Counter
from design import compare, orders, FIELDS, ARMS, interval

class Study(unittest.TestCase):
    def test_balance_position_and_predecessor(self):
        seq=orders(2197)
        for pos in zip(*seq):self.assertEqual(Counter(pos),Counter(ARMS*2))
        edges=Counter(e for order in seq for e in zip(order,order[1:]))
        self.assertEqual(len(edges),20)
        self.assertEqual(set(edges.values()),{2})
    def test_pairing(self):
        controls=dict.fromkeys(FIELDS,'pin')
        b=dict(id='trial',single=dict(controls,independent=False),adaptive=dict(controls,independent=True))
        self.assertEqual(compare([b])['wins'],1)
        b['single']['independent']=None
        self.assertEqual(compare([b])['incomplete'],['trial'])
        b['single']['tree']='another'
        with self.assertRaises(ValueError):compare([b])
        self.assertIsNone(compare([])['delta'])
        self.assertAlmostEqual(interval(0,10)[1],.2775328,places=5)
