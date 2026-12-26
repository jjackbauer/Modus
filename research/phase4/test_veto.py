import json
import os
import unittest
from decimal import Decimal
from pathlib import Path
from audit_veto import apply_change, digest, replay


class RepairTests(unittest.TestCase):
    def setUp(self):
        self.data = {'architecture': {'protocol': ['old']}}
        self.change = dict(origin='architecture', owner='strategic',
                           before=digest(self.data['architecture']), after=digest({'protocol': ['new']}),
                           proposal=dict(rationale='resolve', edits={'protocol/0': 'new'}))

    def test_rejects_wrong_owner(self):
        self.change['owner'] = 'designer'
        with self.assertRaisesRegex(ValueError, 'producer'):
            apply_change(self.data, self.change, True)

    def test_rejects_stale_replay(self):
        apply_change(self.data, self.change, True)
        with self.assertRaisesRegex(ValueError, 'producer'):
            apply_change(self.data, self.change, True)

    def test_prohibits_no_op_for_direct_finding(self):
        self.change['after'] = self.change['before']
        self.change['proposal']['edits'] = {}
        with self.assertRaisesRegex(ValueError, 'repair'):
            apply_change(self.data, self.change, True)


@unittest.skipUnless(os.getenv('WIP_EXPERIMENT_EXPORT'), 'requires the public C# fixture')
class AuditTests(unittest.TestCase):
    def setUp(self):
        folder = Path(os.environ['WIP_EXPERIMENT_EXPORT'])
        self.request = json.loads((folder / 'veto-request.json').read_bytes())
        self.response = json.loads((folder / 'veto-response.json').read_bytes())
        self.panel = self.response['results']['resolution']['artifacts']['reviews']

    def verify(self):
        return replay(self.request, self.response, 'run', 'revision', Decimal('0.75'))

    def test_retained_approval_requires_current_assessment_and_original_ballot(self):
        folder = Path(os.environ['WIP_EXPERIMENT_EXPORT'])
        request = json.loads((folder / 'conditional-request.json').read_bytes())
        response = json.loads((folder / 'conditional-response.json').read_bytes())
        def verify():
            return replay(request, response, 'run', 'revision', Decimal('0.75'))
        self.assertTrue(verify()['approved'])
        record = response['results']['resolution']['artifacts']['reviews'][0]
        record['votes']['review']['evidence'] = ['replacement']
        with self.assertRaisesRegex(ValueError, 'substituted vote'):
            verify()
        record['votes']['review'] = request['rejectedPanel']['votes']['review']
        record['assessments']['review']['quotes'] = ['fabricated quotation']
        with self.assertRaisesRegex(ValueError, 'impact citations'):
            verify()

    def test_recovered_panel_replays_producers_and_checks_current_votes(self):
        folder = Path(os.environ['WIP_EXPERIMENT_EXPORT'])
        request = json.loads((folder / 'recovered-request.json').read_bytes())
        response = json.loads((folder / 'recovered-response.json').read_bytes())
        result = replay(request, response, 'run', 'revision', Decimal('0.75'))
        self.assertTrue(result['approved'])
        self.assertEqual(3, result['calls'])

    def test_decision_gate_and_tampering(self):
        folder = Path(os.environ['WIP_EXPERIMENT_EXPORT'])
        request = json.loads((folder / 'decision-request.json').read_bytes())
        response = json.loads((folder / 'decision-response.json').read_bytes())
        def verify():
            return replay(request, response, 'run', 'r', Decimal('0.75'))
        result = verify()
        self.assertTrue(result['approved'])
        self.assertEqual([1, 0], [p['blockers'] for p in result['panels']])
        data = response['results']['resolution']['artifacts']
        data['decisionHistory'][1]['panel']['approvals'] = 2
        with self.assertRaisesRegex(ValueError, 'convergence receipt'):
            verify()
        data['decisionHistory'][1]['panel']['approvals'] = 3
        data['decisionHistory'][0]['evidence']['decisions'][0]['checks'][0]['passed'] = True
        with self.assertRaisesRegex(ValueError, 'decision receipt'):
            verify()

    def test_restored_score(self):
        folder = Path(os.environ['WIP_EXPERIMENT_EXPORT'])
        req = json.loads((folder / 'prefix-request.json').read_bytes())
        res = json.loads((folder / 'prefix-response.json').read_bytes())
        result = replay(req, res, 'run', 'r', Decimal('0.75'))
        self.assertFalse(result['approved'])
        self.assertEqual(len(result['panels']), 2)
        res['results']['resolution']['artifacts']['decisionHistory'][0]['stagnant'] = 0
        with self.assertRaisesRegex(ValueError, 'convergence receipt'):
            replay(req, res, 'run', 'r', Decimal('0.75'))

    def test_individual_convergence(self):
        folder = Path(os.environ['WIP_EXPERIMENT_EXPORT'])
        req = json.loads((folder / 'individual-request.json').read_bytes())
        res = json.loads((folder / 'individual-response.json').read_bytes())
        result = replay(req, res, 'run', 'r', Decimal('0.95'))
        self.assertFalse(result['approved'])
        self.assertEqual(len(result['panels']), 5)
        res['results']['resolution']['artifacts']['decisionHistory'][2]['individual']['reached'] = []
        with self.assertRaisesRegex(ValueError, 'convergence receipt'):
            replay(req, res, 'run', 'r', Decimal('0.95'))

    def test_approved_fixture(self):
        self.assertTrue(self.verify()['approved'])

    def test_stale_snapshot(self):
        self.panel[-1]['snapshot'] = self.panel[0]['snapshot']
        with self.assertRaisesRegex(ValueError, 'stale panel'):
            self.verify()

    def test_missing_vote(self):
        del self.panel[-1]['votes']['strategic']
        with self.assertRaisesRegex(ValueError, 'missing reviewer'):
            self.verify()

    def test_stale_dissent(self):
        self.panel[-1]['votes']['tactical'] = self.panel[0]['votes']['tactical']
        with self.assertRaisesRegex(ValueError, 'model output'):
            self.verify()
