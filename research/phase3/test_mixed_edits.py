"""An explicit new helper can accompany a bounded edit without a full-file rewrite."""
import json,tempfile,unittest
from pathlib import Path
from unittest.mock import patch
from test_framing_recovery import GOOD,request,reply
from wire import decode
from edits import expand
from production import produce
from materialize import apply

ADD='@@FILE src/helper.py\n@@CREATE\nanswer = 42\n@@END\n'
class Mixed(unittest.TestCase):
    def test_atomic_and_fail_closed(self):
        base={'src/a':'a\nc\n'}
        def read(body):
            return expand(base,decode('implementation',body,exact_edits=True))
        self.assertEqual(read(GOOD+ADD)['files'],{'src/a':'b\nd\n','src/helper.py':'answer = 42\n'})
        for bad in ('src/a','src/A','src/a/sub','src','../x','.github/t'):
            with self.subTest(bad=bad),self.assertRaises(ValueError):
                read(ADD.replace('src/helper.py',bad))
        for bad in ('',' ','@@CREATE','@@SEARCH','@@REPLACE','@@BAD'):
            with self.subTest(bad=bad),self.assertRaises(ValueError):
                read(ADD.replace('answer = 42',bad))
        self.assertRaises(ValueError,read,GOOD+ADD+ADD)
        self.assertRaises(ValueError,read,GOOD.replace('a\n@@REPLACE','z\n@@REPLACE')+ADD)
        self.assertEqual(base,{'src/a':'a\nc\n'})
    def test_materializer_replays_and_checks_explicit_ownership(self):
        req=request()
        req['scope']['owned'].append('src/helper.py')
        req['retryStaleAnchor']=True
        veto=dict(approve=False,blockers=['pending'],unverified=[],
            evidence=[dict(path=k,line=1,trace='caller',negative='missing') for k in req['scope']['owned']])
        with patch('broker._credentials',return_value=('fake','/')),patch('broker._post',side_effect=[reply(GOOD+ADD),reply(json.dumps(veto))]),patch.dict('os.environ',GITHUB_SHA='fixture',GITHUB_RUN_ID='1'):
            out=produce(req)
        self.assertEqual(out['state'],'review-veto')
        self.assertFalse(out['accepted'])
        with tempfile.TemporaryDirectory() as root:
            apply(req,out,'1','fixture',Path(root)/'ok')
            self.assertEqual((Path(root)/'ok/src/helper.py').read_text(),'answer = 42\n')
            for owned in (['src/a'],['src/'],[]):
                req['scope']['owned']=owned
                with self.assertRaises(ValueError):apply(req,out,'1','fixture',Path(root)/'bad')
                self.assertFalse((Path(root)/'bad').exists())
