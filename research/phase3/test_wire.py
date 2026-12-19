import unittest
from wire import decode
from governance import fileset
from implement import repair_plan

class Records(unittest.TestCase):
    def test_roundtrip(self):
        raw='@@FILE client/lib.rs\nconst QUERY: &str = r#"{"x":1}"#;\n@@END\n'
        self.assertEqual(decode('implementation',raw)['files']['client/lib.rs'],raw.splitlines(True)[1])
        for v in [raw+raw,raw+'extra',raw.split('@@END')[0],'']:
            self.assertRaises(ValueError,decode,'implementation',v)
        self.assertRaises(ValueError,fileset,decode('implementation',raw.replace('client','..'))['files'])

    def test_design(self):
        d='system|type 16\naccessibility|keyboard\nscreen|page|/|480|rows|offline|submit'
        self.assertEqual(decode('designer',d)['screens'][0]['viewport'],'480')
        for v in [d+'|extra',d.rsplit('|',1)[0],d.split('\n',1)[1]]:
            self.assertRaises(ValueError,decode,'designer',v)
