import copy,unittest
from implement import veto_diagnostics

class Citations(unittest.TestCase):
    def test_scope_is_descriptive_and_preserves_every_veto(self):
        ctx=dict(item={'id':'A'},caseOwners={'T1':'A','T10':'B','X.7':'C'})
        rows=['T10 / X.7','T1, T10; T1','T100 XT1 X27',' N/a ','security',None,42]
        rev=dict(approve=False,blockers=[dict(path='p',defect='d',requirement=v) for v in rows])
        original=copy.deepcopy(rev)
        events=[]
        veto_diagnostics(rev,ctx,[],lambda kind,**data:events.append((kind,data)))
        self.assertEqual(events,[
            ('veto-citations',dict(index=0,owners={'T10':'B','X.7':'C'},citesCurrent=False)),
            ('veto-citations',dict(index=1,owners={'T1':'A','T10':'B'},citesCurrent=True)),
            ('veto-placeholder',dict(index=3)),
            ('veto-blocker-incomplete',dict(index=5,missing=['requirement'])),
            ('veto-blocker-incomplete',dict(index=6,missing=['requirement']))])
        self.assertEqual(rev,original)
        rev['approve']=True
        veto_diagnostics(rev,ctx,[],self.fail)
