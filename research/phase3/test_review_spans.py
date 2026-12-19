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

from implement import check_change_coverage

class ReviewCoverage(unittest.TestCase):
    def test_incomplete_approval_refused_and_veto_preserved(self):
        ctx=review_input({}, {'a':'one\ntwo\n'}, {'a':'one\nthree\n','b':'new'},None,None)
        row=dict(path='a',line=2,trace='caller',negative='failure')
        other=dict(row,path='b',line=1)
        events=[]
        def event(kind,**kw): events.append((kind,kw))
        check_change_coverage(dict(approve=True,evidence=[row,other]),ctx,event)
        self.assertEqual(events,[])
        for bad in [dict(row,line=1),dict(row,line=True),dict(row,path='z'),dict(row,negative=' '),'unrelated',other]:
            with self.assertRaises(ValueError):
                check_change_coverage(dict(approve=True,evidence=[bad,other]),ctx,event)
            check_change_coverage(dict(approve=False,evidence=[bad,other]),ctx,event)
            self.assertEqual(events[-1],('review-coverage-gap',dict(paths=['a'],veto=True)))
