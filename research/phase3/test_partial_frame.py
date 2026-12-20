import unittest,json
from production import review_frame,digest

class PartialFrame(unittest.TestCase):
    def test_preserve_edits_and_deletions(self):
        text='        let a = "雪";\n'*400+'    end'
        spans=[dict(start=1,count=1),dict(start=90,count=0),dict(start=396,count=6)]
        header,payload=review_frame('x.rs',text,{'x.rs'},spans).split('\n',1)
        self.assertEqual(json.loads(header),['x.rs',len(payload[:-1].encode()),'tab=4 spaces',digest(text)])
        self.assertEqual(payload[:-1].replace('\t','    '),text)
        for line in (1,2,89,90,395,396,401):
            self.assertEqual(payload.splitlines()[line-1],text.splitlines()[line-1])
        for raw,hints in [(text,None),(text,[]),(text+'\t',spans)]:
            self.assertEqual(review_frame('x.rs',raw,{'x.rs'},hints).split('\n',1)[1],raw+'\n')

    def test_oversized_local_edit_coordinates(self):
        from implement import review_spans
        edge='x\n'*3000
        for a,b in [('a\n','b\n'),('a\n',''),('','b\n')]:
            self.assertEqual(review_spans(edge+a+edge,edge+b+edge),
                dict(spans=[dict(start=3001,count=int(bool(b)),removed=int(bool(a)))]))
