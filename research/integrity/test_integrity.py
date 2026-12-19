import json
import tempfile
import unittest
from pathlib import Path
from integrity import validate, required, link
from rust_target import production_root


class Integrity(unittest.TestCase):
    def test_receipt_must_bind_all_faults(self):
        capabilities=['durable-write','schema','atomic-replace','recoverable-read']
        base=Path(__file__).parent/'results'
        good=json.loads((base/'corrected.json').read_bytes())
        bad=json.loads((base/'faults.json').read_bytes())
        self.assertEqual(set(validate(capabilities,good['binary'],good)),required(capabilities))
        for receipt in [bad,dict(bad,passed=True),dict(good,checks={'control':{'passed':True}})]:
            with self.assertRaises(ValueError):
                validate(capabilities,receipt['binary'],receipt)
        with self.assertRaises(ValueError):
            validate(capabilities,bad['binary'],good)
        with self.assertRaises(ValueError):
            validate(['serialization'],good['binary'],good)
        with self.assertRaises(ValueError):
            required(['unmapped'])
        with self.assertRaises(ValueError):
            link('f'*64,'c'*40,'a'*64,'e'*64,0,['screen'])

    def test_source_graph(self):
        with tempfile.TemporaryDirectory() as home:
            root=Path(home)
            (root/'src').mkdir()
            (root/'src/main.rs').touch()
            binary=root/'fixture'
            binary.with_suffix('.d').write_text('fixture: src/main.rs\n')
            target=dict(kind=['bin'],name='fixture',test=True,src_path=str(root/'src/main.rs'))
            meta=dict(packages=[dict(targets=[target])])
            self.assertEqual(production_root(root,meta,binary),['src/main.rs'])
            for name in ['lib.rs','shadow.rs']:
                shadow=root/'src'/name
                shadow.touch()
                with self.assertRaises(ValueError):
                    production_root(root,meta,binary)
                shadow.unlink()
            target['test']=False
            with self.assertRaises(ValueError):
                production_root(root,meta,binary)
