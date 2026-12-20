import json,re,unittest
from production import review_frame,digest

class DenseDelta(unittest.TestCase):
    def test_keep_spans_and_deletion_edges_literal(self):
        text=''.join('            λ '+str(n)+'\r\n' for n in range(1,850))+'    final'
        ranges=[dict(start=17,count=2),dict(start=401,count=0)]
        def frame(s): return review_frame('p.rs',s,{'p.rs'},ranges,dense=True)
        head,data=frame(text).split('\n',1)
        _,size,rule,pin=json.loads(head)
        self.assertEqual((size,pin,rule),(len(data[:-1].encode()),digest(text),'N|=N groups of four spaces'))
        self.assertEqual(re.sub(r'(?m)^([1-9][0-9]*)[|]',lambda m:'    '*int(m[1]),data[:-1]),text)
        for line in [16,17,18,19,400,401]:
            self.assertEqual(data.splitlines()[line-1],text.splitlines()[line-1])
        self.assertTrue(data.startswith('3|'))
        for collision in ['\t','\n12|literal','\n    2|literal\n4|']:
            self.assertEqual(frame(text+collision),review_frame('p.rs',text+collision,{'p.rs'},ranges))
        self.assertRaises(ValueError,review_frame,'p.rs',text,{'p.rs'},[dict(start=0,count=1)],dense=True)
