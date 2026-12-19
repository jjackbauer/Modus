import unittest
from implement import check_python_edits

class Bindings(unittest.TestCase):
    def test_lost_enclosing_variable(self):
        before="def journey():\n    order_id = 'x'\n    def crosscheck(): return order_id\n    return crosscheck()\n"
        after=before.replace("    order_id = 'x'\n","")
        with self.assertRaisesRegex(ValueError,'order_id'):
            check_python_edits({'j.py':before},{'j.py':after})
        check_python_edits({'j.py':after},{'j.py':before})

    def test_no_candidate_execution_and_global_resolution(self):
        check_python_edits({}, {'new.py':"import os as other\ndef f(): return len(other.listdir(base))\nbase=__file__\nraise RuntimeError('never run')", 'foo.rs':'fn f() {}'})

    def test_only_new_findings(self):
        check_python_edits({'a.py':'legacy()'},{'a.py':'legacy(2)'})
        with self.assertRaisesRegex(ValueError,'invalid Python syntax'):
            check_python_edits({'a.py':'pass'},{'a.py':'def broken('})
        with self.assertRaisesRegex(ValueError,'unknown'):
            check_python_edits({}, {'b.py':'def f(): return unknown()'})
