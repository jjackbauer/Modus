import unittest
from implement import review_input,review_spans

class ReviewSpans(unittest.TestCase):
    def test_only_real_edits_and_candidate_coordinates(self):
        before={'run':'a\nb\nc\nd\n','unchanged':'q'}
        after={'run':'a\nx\ny\nc\n','unchanged':'q'}
        ctx=review_input({},before,after,None,None)
        self.assertEqual(ctx['changedLines'],{'run':{'spans':[
            dict(start=2,count=2,removed=1),dict(start=5,count=0,removed=1)]}})
        self.assertEqual(ctx['files'],after)

    def test_final_newline(self):
        self.assertEqual(review_spans('a','a\n')['spans'],[dict(start=1,count=1,removed=1)])

    def test_fallback_is_explicit(self):
        for a,b in [('', 'new'), ('old',''), ('a\n'*2100,'b\n'*2100),
                    ('a\nb\n'*35,'a\nc\n'*35)]:
            self.assertEqual(review_spans(a,b),dict(wholeFile=True,lines=len(b.splitlines())))
