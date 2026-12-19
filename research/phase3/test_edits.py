import unittest
from edits import expand

class Changes(unittest.TestCase):
    def run_edit(self,body,path='x'):
        return expand({'x':'a\nb\nc\na\n'},dict(files={path:body}))['files']['x']
    def test_original_offsets(self):
        self.assertEqual(self.run_edit('@@SEARCH\nb\n@@REPLACE\nc\n@@SEARCH\nc\n@@REPLACE\nd\n'),'a\nc\nd\na\n')
    def test_fail_closed(self):
        for old in ['a','e',' ','b\nc\n@@REPLACE\nq\n@@SEARCH\nc','b\n@@REPLACE\nd\n@@SEARCH\nd']:
            self.assertRaises(ValueError,self.run_edit,'@@SEARCH\n'+old+'\n@@REPLACE\nx\n')
        self.assertRaises(ValueError,self.run_edit,'@@SEARCH\nb\n@@REPLACE\nx\n','y')
        self.assertRaises(ValueError,self.run_edit,'x')

    def test_identity_is_not_a_stale_match(self):
        with self.assertRaisesRegex(ValueError,'identical search'):
            self.run_edit('@@SEARCH\nb\n@@REPLACE\nb\n')
