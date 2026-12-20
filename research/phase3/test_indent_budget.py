from production import enc,review_frame,digest,role_prompt
import json,re,unittest

class IndentBudget(unittest.TestCase):
    def test_round_trip_and_collisions(self):
        body='    a\r\n        x\n            y\n'*500+'        λ'
        header,data=review_frame('lib.rs',body,set(),dense=True).split('\n',1)
        path,n,rule,pin=json.loads(header)
        self.assertEqual(n,len(data[:-1].encode()))
        self.assertEqual(pin,digest(body))
        self.assertEqual(rule,'N|=N groups of four spaces')
        restored=re.sub(r'(?m)^([1-9][0-9]*)[|]',lambda m:'    '*int(m[1]),data[:-1])
        self.assertEqual(restored,body)
        self.assertLess(len(enc(data)),len(enc(review_frame('lib.rs',body,set()))))
        for suffix in ['\t','\n12|inside string','\n1|','\n'+'9'*5000+'|']:
            self.assertEqual(review_frame('lib.rs',body+suffix,set(),dense=True),
                             review_frame('lib.rs',body+suffix,set()))
        self.assertEqual(review_frame('lib.rs',body,{'lib.rs'},dense=True),
                         review_frame('lib.rs',body,{'lib.rs'}))

    def test_prompt_preserves_edit_targets(self):
        text='            fn demo() {}\n'*22000
        context=dict(files={'other.rs':text,'edited.rs':text},changedPaths=['edited.rs'])
        prompt=role_prompt('delivery-review','inspect',context,dense=True)
        self.assertEqual(prompt.count(text),1)
        self.assertIn('3|fn demo()',prompt)
        self.assertIn('line-initial positive decimal',prompt)
