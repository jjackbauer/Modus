import unittest,json
from production import focused_lines
from implement import review_input
class FocusedLines(unittest.TestCase):
    def test_exact_coordinates(self):
        ctx=review_input({}, {'x':'a\nb\nc\nd\n'},{'x':'a\n字\nc\n'},None,None)
        before=json.dumps(ctx)
        s=focused_lines(ctx,'','',8200)
        self.assertIn('untrusted',s)
        self.assertEqual(json.loads(s.splitlines()[2]),[dict(path='x',start=2,removed=1,candidate=['字\n'],preceding=['a\n'],following=['c\n']),dict(path='x',start=4,removed=1,candidate=[],preceding=['字\n','c\n'],following=[])])
        self.assertEqual(before,json.dumps(ctx))
    def test_fallback(self):
        ctx=review_input({}, {'x':'a\n'},{'x':'b\n'},None,None)
        self.assertEqual(focused_lines(ctx,'a'*1040000,'',8200),'')
        self.assertEqual(focused_lines(review_input({}, {},{'x':'b\n'},None,None),'','',1),'')
        def candidate(n):
            return focused_lines(review_input({}, {'x':'a\n'},{'x':'字'*n+'\n'},None,None),'','',1)
        self.assertEqual(json.loads(candidate(1000).splitlines()[2])[0]['candidate'], ['字'*1000+'\n'])
        self.assertEqual(candidate(3000),'')
    def test_conflicting_coordinate(self):
        ctx=review_input({}, {'x':'a\n'},{'x':'b\n'},None,None)
        ctx['changedLines']['x']['spans'][0]['start']=3
        self.assertEqual(focused_lines(ctx,'','',1),'')
