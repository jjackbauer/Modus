import copy,json,unittest
import test_continuation as fixtures
from governance import digest
from continuation import validate,bind

class BilledHold(unittest.TestCase):
    def setUp(self):
        self.f=fixtures.Recover()
        self.f.setUp()
    def parent(self,op={},end={},changes=None):
        p=copy.deepcopy(self.f.p)
        err='json-syntax-at-42'
        p['events'][-1:]=[dict(kind='reformat',session=2,reason='session 2 failed ('+err+')'),
                          dict(kind='fault',message='budget exhausted')]
        if changes:changes(p)
        h=p['head']
        for row in [dict(event='reserve',id=2,role='delivery-review',reservedNano=4)|op,
                    dict(event='finish',id=2,status='failed',error=err,estimateHighNano=2)|end]:
            frame=dict(previous=h,data=row,digest=digest([h,row]))
            p['ledger']+='\n'+json.dumps(frame)
            h=frame['digest']
        p['head']=h
        return p
    def test_valid(self):
        p=self.parent()
        validate(p,'C',p['scope'])
        out=copy.deepcopy(self.f.out)
        out['events'][0]['receipt']=digest(p)
        bind(p,out,p['edits'],p['scope'])
        out['events'][2]['context']='different'
        self.assertRaises(ValueError,bind,p,out,p['edits'],p['scope'])
    def test_rejects_reuse_of_any_decision(self):
        for x in [dict(status='succeeded'),dict(result='receipt'),dict(error='json-duplicate-or-invalid'),
                  dict(id=1),dict(error='timeout'),dict(estimateHighNano=5),dict(estimateHighNano=None)]:
            p=self.parent(end=x)
            self.assertRaises(ValueError,validate,p,'C',p['scope'])
        for x in [dict(role='implementation'),dict(id=1),dict(retryOf=1)]:
            p=self.parent(op=x)
            self.assertRaises(ValueError,validate,p,'C',p['scope'])
        for change in [lambda p:p['events'].insert(-2,dict(kind='generated',role='delivery-review')),
                       lambda p:p['events'][-2].update(reason='other'),lambda p:p.update(state='review-veto')]:
            p=self.parent(changes=change)
            self.assertRaises(ValueError,validate,p,'C',p['scope'])
