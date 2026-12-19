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
