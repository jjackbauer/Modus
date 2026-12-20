"""Deletion boundaries need context from the resulting file, especially for moves."""
import json, unittest
from implement import review_input
from production import focused_lines
from broker import WINDOW

class CandidateContext(unittest.TestCase):
    def focus(self,old,new,prompt=''):
        ctx=review_input(None,{'file.rs':old},{'file.rs':new},None,None)
        text=focused_lines(ctx,prompt,'prefix',8200)
        return json.loads(text.splitlines()[2]) if text else None

    def test_reorder(self):
        old='a\npublish_orders()\npublish_times()\nclear_loading()\n'
        new='a\npublish_times()\npublish_orders()\nclear_loading()\n'
        changes=self.focus(old,new)
        deletion,=[r for r in changes if r['candidate']==[]]
        self.assertEqual(deletion['preceding'],['publish_times()\n','publish_orders()\n'])
        self.assertEqual(deletion['following'],['clear_loading()\n'])
        self.assertEqual(deletion['start'],4)

    def test_boundaries(self):
        first,=self.focus('removed\nnext\n','next\n')
        self.assertEqual(first['preceding'],[])
        self.assertEqual(first['following'],['next\n'])
        last,=self.focus('linha\nremoved','linha\n')
        self.assertEqual(last['following'],[])
        self.assertEqual(last['preceding'],['linha\n'])
        self.assertNotIn('removed',last['candidate'])

    def test_headroom_and_long_neighbor(self):
        tail='x'*9000
        result,=self.focus('a\n'+tail,'b\n'+tail)
        self.assertEqual(result['candidate'],['b\n'])
        self.assertNotIn('following',result)
        self.assertIsNone(self.focus('a\n','b\n','x'*WINDOW))

if __name__=='__main__':
    unittest.main()
