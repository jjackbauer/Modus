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

    def test_repeated_anchor_reports_count_and_block_without_source(self):
        body='@@SEARCH\nb\n@@REPLACE\nq\n@@SEARCH\na\n@@REPLACE\nx\n'
        with self.assertRaisesRegex(ValueError,'x block 2 matches 2: include a unique'):
            self.run_edit(body)

    def test_wrong_file_does_not_redirect_or_echo(self):
        base={'x':'stub\n','y':'private-data\n'}
        raw={'files':{'x':'@@SEARCH\nprivate-data\n@@REPLACE\nz\n',
                      'y':'@@SEARCH\nprivate-data\n@@REPLACE\nother\n'}}
        with self.assertRaisesRegex(ValueError,'matches 0: check file ownership') as error:
            expand(base,raw)
        self.assertNotIn('private-data',str(error.exception))
        self.assertEqual('private-data\n',base['y'])
