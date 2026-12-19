import unittest
from trace_review import replay
from governance import digest

class Trace(unittest.TestCase):
    def setUp(self):
        self.req=dict(files={'p':'a\nb','keep':'x'},changes={'p':'a\nc'})
        self.req.update(base=digest(self.req['files']),candidate=digest(self.req['files']|self.req['changes']))
        self.row=dict(path='p',line=2,trace='new return',negative='bad input refused')
        self.out=dict(artifacts={},accepted=False)
    def invoke(self,reply):
        def call(role,task,ctx,limit):
            self.assertEqual(role,'change-trace')
            self.assertEqual(list(ctx['patches']),['p'])
            self.assertIn('-b',ctx['patches']['p'])
            self.assertIn('+c',ctx['patches']['p'])
            self.assertEqual(ctx['requiredOutput'],dict(evidence=[dict(self.row,trace='',negative='')]))
            return reply
        replay(self.req,self.out,call,lambda *a,**kw:None)
    def test_no_delivery_authority(self):
        self.invoke(dict(evidence=[self.row]))
        self.assertEqual(self.out['state'],'trace-only')
        self.assertFalse(self.out['accepted'])
        self.assertEqual(list(self.out['artifacts']),['trace'])
    def test_invalid_or_overreaching_trace(self):
        for reply in [dict(evidence=[]),dict(evidence=[self.row],approve=True),
                      dict(evidence=[dict(self.row,line=1)]),dict(evidence=[dict(self.row,path='keep')]),
                      dict(evidence=[dict(self.row,negative='')]),dict(evidence=[self.row,self.row])]:
            with self.assertRaises(ValueError): self.invoke(reply)
            self.assertEqual(self.out['artifacts']['rawTrace'],reply)
    def test_drift(self):
        self.req['changes']['p']='d'
        with self.assertRaises(ValueError): self.invoke(dict(evidence=[self.row]))

class Supplement(unittest.TestCase):
    def test_supplement_never_modifies_vote(self):
        from implement import review_input,supplement_veto
        from broker import BrokerError
        base={'p':'a'}
        changes={'p':'b'}
        ctx=review_input({},base,changes,None,None)
        row=dict(path='p',line=1,trace='change',negative='denial')
        for outcome in ['valid','malformed','budget','covered','approval']:
            arts={}
            calls=[]
            def call(*args):
                calls.append(args[0])
                if outcome=='budget': raise BrokerError('limit')
                return dict(evidence=[row] if outcome=='valid' else [])
            vote=dict(approve=outcome=='approval',evidence=[row if outcome=='covered' else 'unrelated'])
            original=repr(vote)
            args=(vote,ctx,base,changes,arts,call,lambda *a,**kw:None)
            if outcome=='approval':
                with self.assertRaises(ValueError): supplement_veto(*args)
            else: supplement_veto(*args)
            self.assertEqual(original,repr(vote))
            self.assertEqual('supplement' in arts,outcome=='valid')
            self.assertEqual(calls,[] if outcome in ('covered','approval') else ['change-trace'])
