"""Lossless review framing for unchanged regions of edited files."""
import json,re,unittest
from production import review_frame,restore_lines,repeated_lines

class ReviewLines(unittest.TestCase):
    def test_literal_boundaries(self):
        for start,count in [(1,1),(90,3),(150,0),(201,0)]:
            lines=['        repeated_call("seleção da cozinha");']*200
            body='\n'.join(lines)
            frame=review_frame('src.rs',body,{'src.rs'},[dict(start=start,count=count)],dense=True)
            header,payload=frame[:-1].split('\n',1)
            _,size,rule,_=json.loads(header)
            self.assertIn('@R',rule)
            self.assertEqual(size,len(payload.encode()))
            for n in range(max(1,start-1),min(200,start+count)+1):
                self.assertEqual(payload.split('\n')[n-1],lines[n-1])
            rebuilt=re.sub(r'(?m)^([1-9][0-9]*)[|]',lambda m:'    '*int(m[1]),restore_lines(payload))
            self.assertEqual(body,rebuilt)

    def test_collision(self):
        text='@R1\n'+'long repeated literal content\n'*250
        self.assertEqual(repeated_lines(text,{5}),text)

if __name__=='__main__':
    unittest.main()
