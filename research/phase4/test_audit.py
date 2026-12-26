import unittest
from audit import design_coverage, audit_arm, check_rounds, digest


class CoverageTests(unittest.TestCase):
    def test_prefixes_are_not_routes(self):
        inventory = {'routes': [{'path': p} for p in ['/', '/setup', '/setup/menu']]}
        screen = dict(route='/setup/menu', viewport='390 × 844')
        result = design_coverage(dict(screens=[screen]), inventory)
        self.assertEqual(result, dict(routes=1, requiredRoutes=3, diner=True, staff=False))

    def test_grouped_route_mentions(self):
        inventory = {'routes': [{'path': '/q/{code}'}, {'path': '/qr/{code}'}]}
        screen = dict(route='/q/{code} and /qr/{code}', viewport='1024x768')
        result = design_coverage(dict(screens=[screen]), inventory)
        self.assertEqual(result, dict(routes=2, requiredRoutes=2, diner=False, staff=True))

    def test_incomplete_panel_is_not_a_valid_design_hold(self):
        arm = dict(run='run', factory='revision', accepted=False, contract='contract', ledger='',
                   usage=dict(head='0'*64, sessions=0, input=0, output=0, hit=0, miss=0,
                              estimateLowUSD='0', estimateHighUSD='0', heldUSD='0', remainingUSD='0.45'),
                   events=[], artifacts={'reviews': [], 'inventory': {}}, state='design-hold')
        with self.assertRaisesRegex(ValueError, 'partial panel'):
            audit_arm('baseline', arm, 'contract', 'run', 'revision', 450000000)

    def test_each_vote_belongs_to_its_own_round_even_when_roles_finish_out_of_order(self):
        events, reviews = [], []
        for n in range(2):
            votes = {role: dict(approve=False, evidence=str(n)) for role in ('strategic', 'tactical', 'review')}
            reviews.append(dict(digest=str(n), votes=votes))
            events.append(dict(kind='generated', role='designer', artifact=str(n), session=4*n+1))
            for i, (role, vote) in enumerate(reversed(list(votes.items()))):
                events.append(dict(kind='generated', role=role, artifact=digest(vote), session=4*n+2+i))
            events.append(dict(kind='design-rejected', attempt=n+1))
        check_rounds(events, reviews)
        events[1], events[6] = events[6], events[1]
        with self.assertRaisesRegex(ValueError, 'wrong vote round'):
            check_rounds(events, reviews)
