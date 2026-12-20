import unittest, json
from unittest.mock import patch
from production import dispatch_cap,produce
from test_framing_recovery import request

class DispatchCap(unittest.TestCase):
    def test_exact_cents_and_legacy_default(self):
        self.assertEqual(dispatch_cap({}),'1.00')
        for c,x in [(1,'0.01'),(50,'0.50'),(100,'1.00')]:
            self.assertEqual(dispatch_cap({'dispatchCents':c}),x)
        for invalid in [0,-1,101,True,False,None,0.99,1.0,'1',[],{}]:
            with self.assertRaises(ValueError):
                dispatch_cap({'dispatchCents':invalid})

    def test_ledger_binds_smaller_policy_and_refuses_before_network(self):
        with patch('broker._credentials',return_value=('fake','/')),patch('broker._post') as post:
            o=produce(dict(request(),dispatchCents=1))
            post.assert_not_called()
        self.assertEqual(o['events'][-1]['message'],'budget exhausted')
        self.assertEqual(o['usage']['sessions'],0)
        self.assertEqual(json.loads(o['ledger'])['data']['budgetNano'],10000000)
        self.assertFalse(o['accepted'])
