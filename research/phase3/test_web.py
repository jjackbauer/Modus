import tempfile, unittest
from pathlib import Path
from web import edit
from qualify import bind

class Web(unittest.TestCase):
    def test_confined_change(self):
        with tempfile.TemporaryDirectory() as t:
            root=Path(t)/'a'
            root.mkdir()
            outside=Path(t)/'outside.rs'
            outside.write_text("one")
            (root/'link.rs').symlink_to(outside)
            (root/'more.rs').hardlink_to(outside)
            for path in ['../outside.rs','link.rs','more.rs',str(outside),'.git/config']:
                with self.assertRaisesRegex(ValueError,'denied'):
                    edit(root,path,'one','two')
            leaf=root/'file.rs'
            leaf.write_text("one one")
            with self.assertRaisesRegex(ValueError,'patch mismatch'):
                edit(root,'file.rs','one','two')
            edit(root,'file.rs','one one','two')
            self.assertEqual((outside.read_text(),leaf.read_text()),('one','two'))

    def test_stale_binary(self):
        for sha,artifact in [('old','new'),('new','old')]:
            with self.assertRaisesRegex(ValueError,'stale_receipt'):
                bind(dict(source=sha,wasm=artifact),'new','new')
