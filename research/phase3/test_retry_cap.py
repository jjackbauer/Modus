import unittest
from unittest.mock import Mock
from production import generate_record,BrokerError

class RetryCap(unittest.TestCase):
    def test_only_truncation_needs_more_review_space(self):
        for role,reason,limit in [('delivery-review','json-duplicate-or-invalid',8200),
              ('delivery-review','json-syntax-at-9',8200),('delivery-review','output-limit',16400),
              ('implementation','record-format',16400)]:
            broker=Mock(sessions=1)
            broker.generate.side_effect=[BrokerError(reason),{'ok':True}]
            result=generate_record(broker,role,'prefix','input',8200,None,False,'',Mock())
            self.assertEqual(result,{'ok':True})
            a,b=broker.generate.call_args_list
            self.assertEqual(a.kwargs['max_tokens'],8200)
            self.assertEqual(b.kwargs['max_tokens'],limit)
            self.assertEqual(b.kwargs['retry_of'],1)
            self.assertEqual(a.args[:3],b.args[:3])
