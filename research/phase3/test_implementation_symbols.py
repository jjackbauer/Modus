"""Read-only identifiers may be encoded. Owned source must remain literal."""
import json,re,unittest
from production import role_prompt,review_frame,compact_symbols,restore_lines,digest

class ImplementationFrames(unittest.TestCase):
    def setUp(self):
        self.code=''.join(f'        confirmation_queue_snapshot({n}, "cozinha à vista");\n'
                          for n in range(1300))
        self.files={'guest.rs':self.code,'owned/helper.py':self.code,'read.rs':self.code,
                    'notes.txt':'x'*800000}

    def test_read_only_symbols_round_trip(self):
        frame=compact_symbols(review_frame('read.rs',self.code,set(),dense=True))
        header,data=frame[:-1].split('\n',1)
        path,size,rule,sha=json.loads(header)
        self.assertEqual((path,size,sha),('read.rs',len(data.encode()),digest(self.code)))
        data=re.sub('@S([0-9]+)',lambda m:rule['symbols'][int(m[1])],data)
        if '@R' in rule['then']:
            data=restore_lines(data)
        decoded=re.sub(r'(?m)^([1-9][0-9]*)[|]',lambda m:'    '*int(m[1]),data)
        self.assertEqual(decoded,self.code)

    def test_ownership_and_prefix(self):
        context={'scope':{'owned':['guest.rs','owned/']},'files':self.files}
        args=('implementation','preserve instructions',context)
        plain=role_prompt(*args,dense=True)
        packed=role_prompt(*args,dense=True,implementation_symbols=True)
        self.assertLess(len(packed.encode()),len(plain.encode()))
        self.assertEqual(packed.count(self.code),2)
        self.assertTrue(packed.endswith('preserve instructions'))
        self.assertEqual(plain,role_prompt(*args,dense=True))

    def test_collision_and_unscoped(self):
        frame=review_frame('read.rs',self.code+'@S2',set(),dense=True)
        self.assertEqual(compact_symbols(frame),frame)
        ctx={'files':self.files}
        self.assertEqual(role_prompt('implementation','task',ctx,dense=True,implementation_symbols=True).count(self.code),3)

if __name__=='__main__':
    unittest.main()
