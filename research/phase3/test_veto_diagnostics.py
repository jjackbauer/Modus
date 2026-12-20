import copy,json,unittest
from implement import supplement_veto,review_input

class VetoDiagnostics(unittest.TestCase):
    before={'p':'a','q':'b'}
    after={'p':'A','q':'B'}
    row=dict(path='p',line=1,trace='edit',negative='counterexample')
    def check(self,evidence,blockers=(),approve=False):
        events=[]
        context=review_input({},self.before,self.after,None,None)
        review=dict(approve=approve,evidence=evidence,blockers=list(blockers))
        saved=copy.deepcopy(review)
        try:
            supplement_veto(review,context,self.before,self.after,{},self.fail,
                            lambda kind,**details:events.append((kind,details)))
        finally:
            self.assertEqual(review,saved)
        return events
    def test_veto_gap_remains(self):
        events=self.check([json.dumps(self.row),json.dumps(dict(self.row,path='q'))],
                          [dict(path='p',defect='missing',requirement=' ')])
        self.assertEqual(events,[('review-coverage-gap',dict(paths=['p','q'],veto=True)),
             ('veto-blocker-incomplete',dict(index=0,missing=['requirement'])),
             ('veto-encoded-trace',dict(paths=['p','q']))])
    def test_encoded_approval_still_fails(self):
        with self.assertRaises(ValueError):
            self.check([json.dumps(self.row),json.dumps(dict(self.row,path='q'))],approve=True)
    def test_ignore_invalid_coordinates_and_ambiguous_data(self):
        raw=json.dumps(self.row)
        rows=[raw[:-1],raw[:-1]+',"line":1}',raw+' '*17000,'{'+'['*5000,
              json.dumps([self.row]),json.dumps(dict(self.row,line=True)),
              json.dumps(dict(self.row,path='s')),json.dumps(dict(self.row,line=2)),
              json.dumps(dict(self.row,negative='')),json.dumps(dict(self.row,extra=True))]
        self.assertEqual(len(self.check(rows)),1)
    def test_only_actual_gaps_and_incomplete_blockers(self):
        events=self.check([self.row,json.dumps(self.row),json.dumps(dict(self.row,path='q'))],
                          [dict(path='p',defect='fail',requirement='safety'),None])
        self.assertEqual(events[-1],('veto-encoded-trace',dict(paths=['q'])))
        self.assertEqual(events[1],('veto-blocker-incomplete',dict(index=1,missing=['path','defect','requirement'])))
