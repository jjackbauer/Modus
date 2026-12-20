import unittest
from wire import decode
from edits import expand
left='def beginning_here():\n'
right='def first_preserved():\n'
base='header\n'+left+'    pass\n'+right+'    return 23\n'
body='@@SEARCH\n'+left+'@@UNTIL\n'+right+'@@REPLACE\n'
def run(source=base,record=body):
    transaction=decode('implementation','@@FILE test.py\n'+record+'@@END\n',exact_edits=True)
    return expand({'test.py':source},transaction)['files']['test.py']

class Deletions(unittest.TestCase):
    def test_preserved_boundaries(self):
        self.assertEqual(run(),'header\n'+right+'    return 23\n')
        self.assertEqual(run(left+right),right)
    def test_invalid_anchors(self):
        for candidate in (left+base,base+right,base.replace(left,' '+left),right+left,base.replace(right,''),left+'雪'*11000+'\n'+right):
            self.assertRaises(ValueError,run,candidate)
        self.assertRaises(ValueError,run,base.replace(left,'x\n'),body.replace(left,'x\n'))
        self.assertRaises(ValueError,run,base,body.replace(right,left))
    def test_no_alternate_payload_or_extra_edits(self):
        for candidate in (body+'extra\n',body+body,body+'@@SEARCH\nx\n@@REPLACE\ny\n',body.replace(right,right+'\n'),body.replace('@@UNTIL','@@STUFF')):
            self.assertRaises(ValueError,run,base,candidate)
