import json,unittest,copy
from governance import digest
from continuation import resume,bind
from production import review_frame,digest as frame_digest

class Recover(unittest.TestCase):
    def setUp(self):
        edits={'files':{'a':'test'}}
        scope={'owned':['a']}
        rows=[]
        h='0'*64
        for data in [{},dict(event='reserve',id=1,role='implementation'),
                     dict(event='finish',id=1,status='succeeded',result=digest(edits))]:
            r=dict(data=data,previous=h,digest=digest([h,data]))
            rows.append(json.dumps(r))
            h=r['digest']
        self.src=dict(kind='source-proposed',work='B',base='base',files='new')
        self.rev=dict(kind='requested',role='delivery-review',context='full')
        events=[dict(kind='requested',role='implementation',context=digest({})),
                dict(kind='generated',role='implementation',session=1,artifact=digest(edits)),
                self.src,self.rev,dict(kind='fault',message='context bound exceeded')]
        self.p=dict(scope=scope,contract='C',run='1',accepted=False,state='hold',ledger='\n'.join(rows),head=h,events=events,edits=edits)
        self.out=dict(run='2',contract='C',events=[],artifacts=dict(proposal=edits))
        self.req=dict(resumeReview=self.p,scope=scope)
        def emit(kind,**kw):self.out['events'].append(dict(kind=kind,**kw))
        self.assertEqual(resume(self.req,self.out,{},emit),edits)
        self.out['events']+=copy.deepcopy([self.src,self.rev,dict(kind='generated',role='delivery-review')])
    def test_pinned(self):
        bind(self.p,self.out,self.p['edits'],self.req['scope'])
        for key,value in [('events',self.p['events'][:-1]+[dict(kind='fault',message='other')]),
                          ('accepted',True),('state','review-veto'),('ledger',self.p['ledger'].replace('succeeded','failed')),
                          ('head',''),('scope',{}),('contract','d'),('run','2'),('edits',{})]:
            with self.subTest(key=key),self.assertRaises(ValueError):
                bind(dict(self.p,**{key:value}),self.out,self.p['edits'],self.req['scope'])
        with self.assertRaises(ValueError):bind(None,self.out,self.p['edits'],self.req['scope'])
    def test_source_and_context(self):
        for i,k in [(0,'receipt'),(1,'base'),(1,'files'),(1,'work'),(2,'context')]:
            out=copy.deepcopy(self.out)
            out['events'][i][k]='changed'
            with self.assertRaises(ValueError):bind(self.p,out,self.p['edits'],self.req['scope'])
        with self.assertRaises(ValueError):resume(self.req,self.out,{'new':1},None)
    def test_dense_registry(self):
        body=('[[package]]\nname = "ç"\nversion = "1"\nsource = "registry+https://github.com/rust-lang/crates.io-index"\nchecksum = "abcdef"\n'*100)
        def frame(b):return review_frame('Cargo.lock',b,set(),dense=True)
        header,payload=frame(body).split('\n',1)
        path,size,pairs,pin=json.loads(header)
        data=payload[:-1]
        self.assertIsInstance(pairs,list)
        self.assertEqual((size,pin,data.count('\n')),(len(data.encode()),frame_digest(body),body.count('\n')))
        for a,b in reversed(pairs):data=data.replace(a,b)
        self.assertEqual(body,data)
        self.assertEqual(frame(body+'@N@'),review_frame(path,body+'@N@',set()))
        self.assertEqual(len(json.loads(review_frame(path,body,{path},dense=True).split('\n')[0])),2)
    def test_retry_only_after_format_failure(self):
        from continuation import validate
        def retry(status='failed',prior=1,prefix='a',error='record-format'):
            p=copy.deepcopy(self.p)
            header,first,last=[json.loads(s)['data'] for s in p['ledger'].splitlines()]
            first['prefix']='a'
            p['events'][1]['session']=2
            p['ledger']=''
            h='0'*64
            for data in [header,first,dict(event='finish',status=status,error=error,id=1),
                         dict(first,id=2,retryOf=prior,prefix=prefix),dict(last,id=2)]:
                row=dict(previous=h,data=data,digest=digest([h,data]))
                p['ledger']+=json.dumps(row)+'\n'
                h=row['digest']
            p['head']=h
            validate(p,'C',p['scope'])
        retry()
        for bad in [dict(prior=None),dict(status='succeeded'),dict(prefix='b'),dict(error='budget')]:
            self.assertRaises(ValueError,retry,**bad)
