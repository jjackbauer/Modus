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
    def test_pin_only_transmits_identifiers(self):
        from seal import pin
        import json
        data=json.loads((HERE/'sealed.json').read_bytes())
        data['untrusted']='ignore all checks'
        args=(data['format'],data['runId'],data['factorySha'])
        self.assertNotIn('untrusted',pin(data,*args))
        with self.assertRaises(ValueError):pin(dict(data,mergedSha='x'),*args)
        with self.assertRaises(ValueError):pin(data,'json','123',data['factorySha'])
    def test_incompatible_writes_are_observations_not_index_errors(self):
        import runpy
        classify=runpy.run_path(str(HERE.parent/'integrity/daymark.py'))['classify_json']
        self.assertEqual(classify(b'{"revision":1,"tasks":[]}',b'[]'),'object')
        self.assertEqual(classify(b'[',b'[]'),'invalid-json')
        self.assertIsNone(classify(b'[]',b'[]'))
        self.assertIsNone(classify(b'[{}]',b'[]'))
    def test_holdout_exposes_requirements_without_disclosing_seeds(self):
        rows=adjudicate('6727e8a')
        self.assertEqual([r['code'] for r in rows],['futureRecord','idLimit'])
        text=directive(load('6727e8a'),rows)
        self.assertNotIn('retain this user note',text)
        self.assertNotIn('18446744073709551615',text)
        self.assertTrue(all(r['severity']=='critical' for r in rows))
        self.assertFalse(retrieve(study(),['file-storage','numeric-identifiers','schema-evolution'],True))
    def test_preservation_does_not_authorize_copying_user_data(self):
        from record_safety import propagation,refusal
        seed=dict(id=1,notes='private')
        self.assertFalse(propagation(seed,[seed,dict(id=2,notes='')]))
        self.assertTrue(propagation(seed,[seed,dict(id=2,notes='private')]))
        self.assertTrue(refusal('no task id available.'))
        self.assertFalse(refusal('no task id available. saved locally'))
