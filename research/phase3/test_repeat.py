import json,re,unittest
from production import repeated_lines,restore_lines,review_frame,digest

class Lines(unittest.TestCase):
    def test_exact(self):
        line='        let x = "é = 12"; // another line\r\n'
        body=(line+'            let x = None; // a different line\n')*80+'    final'
        head,data=review_frame('p.rs',body,set(),dense=True).split('\n',1)
        _,length,rule,pin=json.loads(head)
        self.assertTrue(rule.startswith('@R '))
        self.assertEqual(length,len(data[:-1].encode()))
        self.assertEqual(pin,digest(body))
        original=re.sub(r'(?m)^([1-9][0-9]*)[|]',lambda m:'    '*int(m[1]),restore_lines(data[:-1]))
        self.assertEqual(original,body)
        self.assertEqual(data[:-1].count('\n'),body.count('\n'))
        # Changed and adjacent lines are protected. Read-only siblings may be compressed.
        changed=review_frame('p.rs',body,{'p.rs'},[dict(start=1,count=1)],dense=True).split('\n',1)[1][:-1]
        self.assertEqual(changed.splitlines()[:2],body.splitlines()[:2])
        self.assertEqual(re.sub(r'(?m)^([1-9][0-9]*)[|]',lambda m:'    '*int(m[1]),restore_lines(changed)),body)
        self.assertEqual(repeated_lines(body+'@R2'),body+'@R2')
    def test_malformed(self):
        for v in ['@R2','@R1=a\n@R1=b','@R1\n@R1=late','@R0=bad']:
            self.assertRaises(ValueError,restore_lines,v)
