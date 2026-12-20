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
    def run_fixture(self, *responses, retry_anchor=False):
        with patch('broker._credentials',return_value=('fake','/')), \
             patch('broker._post',side_effect=[reply(x) for x in responses]) as post, \
             patch.dict('os.environ',GITHUB_SHA='fixture',GITHUB_RUN_ID='1'):
            req=request()
            if retry_anchor: req["retryStaleAnchor"]=True
            out=produce(req)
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

    def test_veto_cannot_be_relabelled_or_replaced_before_staging(self):
        from copy import deepcopy
        original=self.run_fixture(GOOD,VETO)
        for change in ('state','artifact','session','position','duplicate','terminal'):
            out=deepcopy(original)
            review=next(e for e in out['events'] if e.get('role')=='delivery-review' and e['kind']=='generated')
            if change=='state':
                out['state']='build-pending'
                out['events'][-1]['kind']='build-pending'
            elif change=='artifact':
                out['artifacts']['review']['blockers']=['different']
                review['artifact']=digest(out['artifacts']['review'])
            elif change=='session':
                review['session']=1
            elif change=='position':
                out['events'].remove(review)
                out['events'].insert(0,review)
            elif change=='duplicate':
                out['events'].insert(0,review)
            else:
                out['events'][-1]['kind']='build-pending'
            with self.subTest(change=change),tempfile.TemporaryDirectory() as root:
                folder=Path(root)/'stage'
                with self.assertRaises(ValueError):
                    apply(request(),out,'1','fixture',folder)
                self.assertFalse(folder.exists())

    def test_positive_record_is_only_build_pending(self):
        positive=dict(json.loads(VETO),approve=True,blockers=[])
        out=self.run_fixture(GOOD,json.dumps(positive))
        with tempfile.TemporaryDirectory() as root:
            receipt=apply(request(),out,'1','fixture',Path(root)/'stage')
            self.assertEqual(receipt['status'],'build-pending')
            self.assertFalse(out['accepted'])

    def test_source_role_and_causal_order_are_bound(self):
        from copy import deepcopy
        original=self.run_fixture(GOOD,VETO)
        for change in ('role','late','bool','negative','outside_scope'):
            out=deepcopy(original)
            req=request()
            events=out['events']
            e=next(e for e in events if e.get('role')=='implementation' and e['kind']=='generated')
            if change=='role':
                e['role']='test-engineering'
            elif change=='late':
                events.remove(e)
                events.insert(-1,e)
            elif change=='bool':
                e['session']=True
            elif change=='negative':
                e['session']=-2
            else:
                req['scope']['owned']=['different']
            with self.subTest(change=change),tempfile.TemporaryDirectory() as root:
                folder=Path(root)/'stage'
                with self.assertRaises(ValueError):
                    apply(req,out,'1','fixture',folder)
                self.assertFalse(folder.exists())

    def test_identical_block_gets_one_bounded_retry_without_partial_edits(self):
        noop=GOOD.replace('@@REPLACE\nd\n','@@REPLACE\nc\n')
        out=self.run_fixture(noop,GOOD,VETO)
        self.assertEqual(out['state'],'review-veto')
        self.assertEqual([e['session'] for e in out['events'] if e['kind']=='generated'],[2,3])
        rows=[json.loads(r)['data'] for r in out['ledger'].splitlines()]
        self.assertEqual(rows[2]['error'],'record-format')
        self.assertEqual(rows[3]['retryOf'],1)
        self.assertEqual(out['artifacts']['proposal']['files'],{'src/a':'b\nd\n'})
        failed=self.run_fixture(noop,noop)
        self.assertEqual(failed['state'],'hold')
        self.assertFalse(failed['artifacts'])

    def test_stale_anchor_before_review_retries_atomic_original(self):
        stale=GOOD.replace('@@SEARCH\nc\n','@@SEARCH\nz\n')
        out=self.run_fixture(stale,GOOD,VETO,retry_anchor=True)
        self.assertEqual(out['state'],'review-veto')
        self.assertEqual(out['artifacts']['proposal']['files'],{'src/a':'b\nd\n'})
        rows=[json.loads(r)['data'] for r in out['ledger'].splitlines()]
        self.assertEqual(rows[2]['error'],'record-format-stale-anchor')
        self.assertEqual(rows[3]['retryOf'],1)
        with tempfile.TemporaryDirectory() as root:
            apply(dict(request(),retryStaleAnchor=True),out,'1','fixture',Path(root)/'stage')
        held=self.run_fixture(stale,stale,retry_anchor=True)
        self.assertEqual(held['state'],'hold')
        self.assertEqual(held['usage']['sessions'],2)
        self.assertFalse(held['artifacts'])

class ByteBudget(unittest.TestCase):
    def test_exact_ceiling_and_utf8_overflow(self):
        from governance import fileset
        fileset({'a':'é'*50000})
        with self.assertRaisesRegex(ValueError,'file byte limit'):
            fileset({'a':'é'*50000+'a'})

    def test_expansion_failure_retries_with_reason(self):
        req=request()
        req['files']['src/a']+='x'*99990
        req['base']=digest(req['files'])
        req['retryStaleAnchor']=True
        too_big=GOOD.replace('b\n','b'*16+'\n')
        with patch('broker._credentials',return_value=('fake','/')), \
             patch('broker._post',side_effect=[reply(x) for x in [too_big,GOOD,VETO]]), \
             patch.dict('os.environ',GITHUB_SHA='fixture',GITHUB_RUN_ID='1'):
            out=produce(req)
        rows=[json.loads(r)['data'] for r in out['ledger'].splitlines()]
        self.assertEqual(rows[2]['error'],'record-format-file-byte-limit')
        self.assertEqual(out['state'],'review-veto')
