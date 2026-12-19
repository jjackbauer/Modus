import unittest
from production import edit_guidance
from wire import decode
from edits import expand

class EditGuidanceTests(unittest.TestCase):
    def test_only_exact_producer_calls(self):
        self.assertEqual('',edit_guidance('implementation',False))
        for role in ('designer','delivery-review','requirements'):
            self.assertEqual('',edit_guidance(role,True))
        text=edit_guidance('implementation',True)
        for marker in ('@@FILE ', '@@SEARCH','@@REPLACE','@@END'):
            self.assertIn(marker,text)

    def test_one_envelope_many_edits(self):
        raw='@@FILE a\n@@SEARCH\na\n@@REPLACE\nb\n@@SEARCH\nc\n@@REPLACE\nd\n@@END\n'
        self.assertEqual({'a':'b\nd\n'},expand({'a':'a\nc\n'},decode('implementation',raw))['files'])
        for bad in (raw+raw,raw+'explanation','~~~\n'+raw,raw[:-6],raw.replace('@@SEARCH\nc','@@END\n@@SEARCH\nc')):
            with self.assertRaises(ValueError):
                decode('implementation',bad)
