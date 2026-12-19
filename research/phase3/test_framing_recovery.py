"""Synthetic, offline replay through production, the broker and private staging."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

from governance import digest
from materialize import apply
from production import FILES, PIN, produce
from test_broker import reply

BAD = '@@FILE src/a\n@@SEARCH\na\n@@REPLACE\nb\n@@REPLACE\nd\n@@END\n'
GOOD = BAD.replace('b\n@@REPLACE', 'b\n@@SEARCH\nc\n@@REPLACE')
VETO = json.dumps(dict(approve=False, blockers=['unverified launch'], unverified=[],
                      evidence=[dict(path='src/a',line=1,trace='changed',negative='invalid')]))


def request():
    work = [dict(id=k, requires=deps, cases=[k]) for k,deps in
            [('start',[]),('build',['start']),('end',['build'])]]
    docs = dict.fromkeys(FILES, 'fixture')
    docs[FILES[1]] = json.dumps(dict(proposedClass='rust-web-local', localOnly=True, work=work))
    docs[FILES[2]] = json.dumps(dict(cases=[dict(id=w['id'],work=w['id']) for w in work]))
    contract = hashlib.sha256(''.join(docs[k] for k in FILES).encode()).hexdigest()
    votes = {k:dict(approve=True,blockers=[],evidence=['ok']) for k in ('strategic','tactical','review')}
    plan = dict(approved=digest({}),inventory=dict(roleMatrix={}),architecture={},
                reviews=[dict(design={},digest=digest({}),votes=votes)])
    files = {'src/a':'a\nc\n'}
    return dict(event='implement', work='build', verified=['start'], docs=docs, digest=contract,
                proof=dict(fixture=PIN,controls=['C01','C02']), files=files, base=digest(files),
                scope=dict(owned=['src/a'],outcome='repair'),exactEdits=True,
                planning=dict(contract=contract,state='design-approved',artifacts=plan),
                findings=[dict(case='build',origin='product',invariant='input',hypothesis='repair',proof='sample')])


class Recovery(unittest.TestCase):
    def run_fixture(self, *responses):
        with patch('broker._credentials',return_value=('fake','/')), \
             patch('broker._post',side_effect=[reply(x) for x in responses]) as post, \
             patch.dict('os.environ',GITHUB_SHA='fixture',GITHUB_RUN_ID='1'):
            out=produce(request())
        self.assertEqual(post.call_count,len(responses))
        self.assertFalse(out['accepted'])
        return out

    def test_one_reformat_still_requires_review_and_replays(self):
        out=self.run_fixture(BAD,GOOD,VETO)
        self.assertEqual(out['state'],'review-veto')
        self.assertEqual(out['usage']['sessions'],3)
        generated=[e['session'] for e in out['events'] if e['kind']=='generated']
        self.assertEqual(generated,[2,3])
        rows=[json.loads(r)['data'] for r in out['ledger'].splitlines()]
        self.assertEqual(rows[3]['retryOf'],1)
        self.assertEqual(rows[2]['error'],'record-format')
        with tempfile.TemporaryDirectory() as root:
            folder=Path(root)/'out'
            apply(request(),out,'1','fixture',folder)
            self.assertEqual((folder/'src/a').read_text(),'b\nd\n')

    def test_repeat_error_stops_without_proposal(self):
        out=self.run_fixture(BAD,BAD)
        self.assertEqual(out['state'],'hold')
        self.assertEqual(out['usage']['roles']['implementation']['failed'],2)
        self.assertFalse(out['artifacts'])

    def test_valid_frame_with_stale_content_is_not_retried(self):
        out=self.run_fixture(GOOD.replace('a\n@@REPLACE','stale\n@@REPLACE'))
        self.assertEqual(out['state'],'hold')
        self.assertNotIn('proposal',out['artifacts'])
        self.assertIn('ambiguous or stale',out['events'][-1]['message'])
