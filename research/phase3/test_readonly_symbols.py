import re,json,unittest
from production import compact_symbols,review_frame,restore_lines,role_prompt,digest

class ReadOnlySymbols(unittest.TestCase):
    def test_multibyte_crlf_and_line_identity(self):
        body=''.join(f'        repeated_identifier_{i%11} = repeated_field_name + {i} # λ\r\n' for i in range(900))+'    end'
        body+=body
        raw=review_frame('a.py',body,set(),dense=True)
        smaller=compact_symbols(raw)
        self.assertLess(len(smaller),len(raw))
        head,payload=smaller.split('\n',1)
        path,n,rule,pin=json.loads(head)
        self.assertEqual(n,len(payload[:-1].encode()))
        self.assertEqual(pin,digest(body))
        text=re.sub(r'@S([0-9]+)',lambda m:rule['symbols'][int(m[1])],payload[:-1])
        if rule['then'].startswith('@R'): text=restore_lines(text)
        self.assertEqual(re.sub(r'(?m)^([1-9][0-9]*)[|]',lambda m:'    '*int(m[1]),text),body)
        for sample in [body+'@S2',body+'@Something',body+'\t']:
            frame=review_frame('a.py',sample,set(),dense=True)
            self.assertEqual(compact_symbols(frame),frame)
    def test_untouched_owned_and_changed_files(self):
        body=''.join(f'        very_long_symbol_name_{i%8} = {i}\n' for i in range(16000))
        ctx=dict(files={'one.py':body,'two.py':body},scope={'owned':['one.py']},changedPaths=['one.py'])
        self.assertNotIn('"symbols":',role_prompt('implementation','fix',ctx,dense=True))
        prompt=role_prompt('delivery-review','review',ctx,dense=True)
        self.assertEqual(prompt.count('"symbols":'),1)
        self.assertIn(body,prompt)
