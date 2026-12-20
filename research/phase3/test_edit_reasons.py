"""A rejected edit stays atomic and diagnostic labels never echo the payload."""
import unittest,json
from unittest.mock import patch
from test_framing_recovery import BAD,GOOD,VETO,request,reply,produce

class Reasons(unittest.TestCase):
    def test_reason_and_recovery(self):
        cases=[
            (BAD,'markers','Alternate standalone'),
            (GOOD.replace('b\n@@SEARCH','a\n@@SEARCH'),'no-op','Omit unchanged pairs'),
            (GOOD.replace('@@SEARCH\nc\n','@@SEARCH\na\nc\n'),'overlap','Combine intersecting'),
            (GOOD+GOOD,'file-header','exactly one @@FILE'),
            (GOOD.replace('@@END',''),'file-end','Complete every file'),
            ('private sample\n'+GOOD,'file-header','exactly one @@FILE'),
        ]
        for bad,label,hint in cases:
            with self.subTest(label=label),patch('broker._credentials',return_value=('fake','/')),patch('broker._post',side_effect=[reply(x) for x in [bad,GOOD,VETO]]) as post,patch.dict('os.environ',GITHUB_SHA='fixture',GITHUB_RUN_ID='1'):
                out=produce(dict(request(),retryStaleAnchor=True))
                self.assertEqual(out['state'],'review-veto')
                self.assertFalse(out['accepted'])
                rows=[json.loads(r)['data'] for r in out['ledger'].splitlines()]
                self.assertEqual(rows[2]['error'],'record-format-'+label)
                self.assertEqual(rows[3]['retryOf'],1)
                retry=str(post.call_args_list[1])
                self.assertIn(hint,retry)
                self.assertNotIn('private sample',retry+out['ledger'])
                self.assertEqual(out['artifacts']['proposal']['files'],{'src/a':'b\nd\n'})
