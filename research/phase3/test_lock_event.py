import unittest,hashlib
from lock_event import resolve
class Resolution(unittest.TestCase):
    root={'Cargo.toml':'[workspace]\nmembers=["client"]','client/Cargo.toml':'[package]\nname="widget"'}
    lock=b'version=4\n[[package]]\nname="widget"\nversion="1.0.0"\n'
    def digest(self,v):return hashlib.sha256(v).hexdigest()
    def test_exact(self):
        f=resolve(self.root,self.lock,self.digest(self.lock))
        self.assertEqual(f,self.root|{'Cargo.lock':self.lock.decode()})
        self.assertRaises(ValueError,resolve,f,self.lock,self.digest(self.lock))
    def test_mismatch(self):
        self.assertRaises(ValueError,resolve,self.root,self.lock,'0'*64)
        for v in [self.lock.replace(b'widget',b'other'),self.lock+b'source="git+file:///tmp/fake"\n']:
            self.assertRaises(ValueError,resolve,self.root,v,self.digest(v))

class Replay(unittest.TestCase):
    def event(self,base,blob,parent,run):
        from governance import digest
        before=digest(base)
        after=digest(dict(base,**{'Cargo.lock':blob.decode()}))
        job=dict(job=run,product=parent['sha'],tree=parent['tree'],base=before,
                 lock=hashlib.sha256(blob).hexdigest())
        record=dict(kind='cargo-resolved',base=before,files=after,accepted=False,job=job)
        commit=dict(kind='cargo-resolved',base=before,files=after,lock=job['lock'],run=run)
        return record,commit

    def test_two_resolutions_do_not_reuse_the_final_lock(self):
        from lock_event import replay
        parent=dict(sha='a'*40,tree='b'*40)
        blob=Resolution.lock
        second=blob.replace(b'1.0.0',b'1.0.1')
        base=Resolution.root
        record,commit=self.event(base,blob,parent,101)
        first=replay(base,blob,record,parent,commit)
        newer=dict(sha='c'*40,tree='d'*40)
        record2,commit2=self.event(first,second,newer,102)
        final=replay(first,second,record2,newer,commit2)
        self.assertEqual(final['Cargo.lock'],second.decode())
        self.assertEqual(first['Cargo.lock'],blob.decode())
        self.assertRaises(ValueError,replay,base,second,record,parent,commit)
        self.assertRaises(ValueError,replay,first,second,record2,parent,commit2)

    def test_reject_cross_run_or_acceptance_claims(self):
        from lock_event import replay
        parent=dict(sha='a'*40,tree='b'*40)
        base,blob=Resolution.root,Resolution.lock
        record,commit=self.event(base,blob,parent,101)
        variants=[dict(record,accepted=True),dict(record,files='x')]
        for changes in [dict(job=102),dict(base='x'),dict(tree='d'*40),dict(lock='0'*64)]:
            variants.append(dict(record,job=dict(record['job'],**changes)))
        for altered in variants:
            self.assertRaises(ValueError,replay,base,blob,altered,parent,commit)
