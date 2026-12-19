import unittest
from implement import review_input,validate_review

class ReviewDelta(unittest.TestCase):
    def test_review_keeps_whole_candidate_and_derives_only_real_changes(self):
        base={'z':'old','stable':'same','unrelated':'keep'}
        result=review_input({'id':'M'},base,{'z':'new','a':'','stable':'same'},'design','rules')
        self.assertEqual(result['changedPaths'],['a','z'])
        self.assertEqual(result['files'],dict(base,z='new',a=''))
        self.assertEqual(base['z'],'old')
        self.assertEqual(result['amendments'],'rules')

    def test_veto_is_not_filtered_by_delta(self):
        verdict=dict(approve=False,blockers=[dict(path='unrelated',defect='unsafe')],evidence=['inspection'],unverified=[])
        self.assertEqual(validate_review(verdict,None),'review-veto')
        verdict['approve']=True
        with self.assertRaises(ValueError):
            validate_review(verdict,None)
