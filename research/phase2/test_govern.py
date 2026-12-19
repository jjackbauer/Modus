import json,unittest
from govern import HERE,adjudicate,diagnose,directive,load,ROUTES
class Governance(unittest.TestCase):
    def test_frozen(self):
        for key in json.loads((HERE/'fixtures.json').read_bytes()):
            rows=adjudicate(key)
            spec=load(key)
            text=directive(spec,rows)
            self.assertNotIn('fixture secrets',text)
            for r in rows:
                self.assertEqual(r['revision'],spec['product'])
                self.assertTrue(r['evidence'])
                self.assertEqual(r['expected'] in text,r['owner']=='product')
            with self.assertRaises(ValueError):
                directive(dict(spec,tree='0'*40),rows)
    def test_deny_other_owners(self):
        spec=load('1785762')
        row=adjudicate('1785762')[1]
        for owner,route in ROUTES.items():
            if owner!='product':
                with self.assertRaises(ValueError):
                    directive(spec,[dict(row,owner=owner,route=route)])
        self.assertNotIn('fixture secrets',directive(spec,[dict(row,observed='fixture secrets')]))
    def test_require_calibration(self):
        spec=load('e8f432b')
        with self.assertRaises(ValueError):
            diagnose(spec,dict(binary=spec['linux'],checks=dict(control=dict(passed=None))),'id')
        with self.assertRaises(ValueError):
            diagnose(spec,dict(binary='0'*64,checks=dict(control=dict(passed=True))),'id')
