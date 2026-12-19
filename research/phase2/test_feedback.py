import unittest, tempfile, shutil
from pathlib import Path
from feedback import bind
from govern import HERE, load, adjudicate, directive
from learning import study, retrieve, transition, authorize

class Feedback(unittest.TestCase):
    def test_governed_repeat(self):
        spec=load('6592f2a')
        rows=adjudicate('6592f2a')
        self.assertEqual([r['code'] for r in rows],['concurrent','platform'])
        self.assertNotIn('orchard',directive(spec,rows))
        for key in ['product','tree','contract','factory','windows','linux','run']:
            with self.assertRaises(ValueError):
                bind(dict(spec,**{key:'0'}),HERE/'evidence')
        with tempfile.TemporaryDirectory() as tmp:
            folder=Path(tmp)/'copy'
            shutil.copytree(HERE/'evidence',folder)
            (folder/'50460987074-decision.json').write_text('{}')
            with self.assertRaises(ValueError):bind(spec,folder)
    def test_cannot_retrieve_proposals(self):
        lessons=study()
        self.assertFalse(retrieve(lessons,['file-storage','multiple-writers'],True))
        old=lessons['fault-phase']
        with self.assertRaises(ValueError):transition(old,dict(old,state='promoted',version=2),{})
        trial=dict(old,state='experimental',version=2)
        transition(old,trial,{})
        with self.assertRaises(ValueError):transition(trial,dict(trial,state='validated',version=3),{})
        with self.assertRaises(ValueError):authorize([],{})
