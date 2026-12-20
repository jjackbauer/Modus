import unittest
from production import digest,scoped_input,role_prompt

class MemberScope(unittest.TestCase):
    def test_member_manifest_preserves_resolution_and_owned_text(self):
        api='crates/a/src/main.rs'
        manifest='crates/a/Cargo.toml'
        test='crates/b/tests/flow.rs'
        files={'Cargo.lock':'locked','Cargo.toml':'workspace',manifest:'member',
               api:'    fn owned() {}\n'*500,'other.rs':'            q\n'*60000,test:'α\n'}
        ctx=dict(files=files,scope=dict(owned=[api,manifest]))
        projected=scoped_input('implementation',ctx)
        self.assertEqual(projected['omittedReadOnlyFiles'],{test:dict(sha256=digest('α\n'),bytes=3)})
        self.assertEqual(projected['files'],{k:v for k,v in files.items() if k!=test})
        self.assertIn(files[api],role_prompt('implementation','edit',projected,dense=True))
        self.assertIs(scoped_input('delivery-review',ctx),ctx)
        for extra in ['Cargo.lock','Cargo.toml',test,'crates/b/']:
            other=dict(ctx,scope=dict(owned=[manifest,extra]))
            self.assertIs(scoped_input('implementation',other),other)
        for missing in ('Cargo.lock','Cargo.toml'):
            other=dict(ctx,files={k:v for k,v in files.items() if k!=missing})
            self.assertIs(scoped_input('implementation',other),other)
