import unittest, json
from families import evolution,inspection
class Case(unittest.TestCase):
    def test_ignoring_invalid_records_is_detected(self):
        def empty(body,query):
            return dict(invalid=0,total=0,series=[],rows=[],export='')
        answers=inspection(empty,19,400)
        self.assertFalse(answers['empty/malformed'])
        self.assertFalse(answers['initial/count'])
        self.assertFalse(answers['reversed/time'])
        self.assertTrue(answers['empty/count'])
    def test_destructive_replacement_is_detected(self):
        def empty(store,commands):
            return b'[]',[{} for _ in commands]
        self.assertFalse(any(evolution(empty,51).values()))
    def test_counterexamples_and_original_legacy_binary_boundary(self):
        from family_controls import calibrate
        results=calibrate(20261219,120)
        self.assertFalse(results['legacy']['observations']['unterminated'])
        self.assertIn('atomicImport',results['maintenance']['detected']['duplicates'])
        self.assertIn('initial/count',results['inspection']['detected']['inclusive'])
        self.assertEqual(results['productionExecutions'],0)
