from pathlib import Path
import subprocess, unittest, json, tempfile
from progress import reduce, restore, pair, digest
from recover import HERE

class Comparison(unittest.TestCase):
    def setUp(self):
        self.path=HERE/'evidence/f3b9546-linux.json'
        self.r=json.loads(self.path.read_bytes())
    def spec(self,path):
        r=json.loads(path.read_bytes())
        return dict(block='replay',contract=r['contract'],product=r['product'],tree=r['tree'],
                    receipts={'linux':dict(binary=r['binary'],digest=digest(path),evaluation=r['evaluation'])})
    def test_native_evidence(self):
        spec=self.spec(self.path)
        s=reduce([],spec,{'linux':self.path},active=['workaround'],cost=.03)
        self.assertIn('linux/concurrent',s['D'])
        self.assertIn('windows/denied',s['U'])
        t=reduce([s],spec,{'linux':self.path},refuted={'workaround':'observed'},cost=.04)
        self.assertEqual(t['information'],['workaround'])
        self.assertEqual(t['eliminated'],[])
        self.assertFalse(t['oscillation'])
        with self.assertRaises(ValueError): reduce([s],dict(spec,block='different'),{})
        with self.assertRaises(ValueError): reduce([],dict(spec,tree='0'*40),{'linux':self.path})
    def test_frontier_and_clean_restore(self):
        with tempfile.TemporaryDirectory() as tmp:
            base=Path(tmp)
            repo=base/'git'
            subprocess.run(['git','init','-q',repo],check=True)
            def git(*args):
                return subprocess.check_output(['git','-C',repo,'-c','user.email=x@example.org','-c','user.name=X',*args]).decode().strip()
            history=[]
            for i,result in enumerate([True,False,True]):
                (repo/'source').write_text(str(i))
                git('add','source')
                git('commit','-qm','fixture')
                self.r.update(product=git('rev-parse','HEAD'),tree=git('rev-parse','HEAD^{tree}'))
                self.r['checks']['denied']['passed']=result
                path=base/str(i)
                path.write_text(json.dumps(self.r))
                history.append(reduce(history,self.spec(path),{'linux':path}))
                if i==1:
                    self.assertEqual(history[-1]['superior'],[0])
                    (repo/'user').write_text('keep')
                    restore(history,0,repo,base/'separate')
                    self.assertEqual((repo/'user').read_text(),'keep')
                    self.assertEqual((base/'separate/source').read_text(),'0')
            self.assertTrue(history[-1]['oscillation'])
            self.assertEqual(history[-1]['eliminated'],['linux/denied'])
    def test_pairs(self):
        self.assertIsNone(pair([])['delta'])
        self.assertEqual(pair([(1,False,True),(2,True,False)])['exactP'],1)
        with self.assertRaises(ValueError): pair([(1,False,None)])

class Controls(unittest.TestCase):
    def test_no_template_or_suite_in_other_profiles(self):
        from assets import admit,repair_assets
        self.assertIn('daymark-fltk',repair_assets()['selected'])
        for profile in ('log-analysis','repeat-clean','maintenance','migration'):
            with self.assertRaises(ValueError): admit(profile,['daymark-fltk'])
            with self.assertRaises(ValueError): admit(profile,['native-faults'])
    def test_incomplete_observation_has_no_implementation_order(self):
        from decision import decide
        pin=json.loads((HERE/'sealed.json').read_bytes())
        d=decide(dict(pin,version=2),{},'absent','-','-')
        self.assertEqual(d['route'],'evaluation-review')
        self.assertEqual(len(d['state']['U']),21)
        self.assertIsNone(d['brief'])
    def test_mixed_version_or_identity_cannot_route_to_an_agent(self):
        from decision import decide
        pin=json.loads((HERE/'reaudit.json').read_bytes())
        reports={k:HERE/'evidence'/('50461939301-'+k+'.json') for k in ['linux','windows']}
        for version in (3,4):
            with self.assertRaisesRegex(ValueError,'cross-run report'):
                decide(dict(pin,version=version),reports,pin['runId'],pin['factorySha'],'ignored')
        d=decide(pin,{},'absent','-','-')
        self.assertEqual(len(d['state']['U']),22)
        self.assertIsNone(d['brief'])

class FrozenTrajectory(unittest.TestCase):
    def test_three_runs_under_one_evaluator(self):
        from report import build
        study=build()['trajectory']
        self.assertEqual([len(s['V']) for s in study['history']],[16,21,23])
        self.assertTrue(all(not s['R'] and not s['U'] for s in study['history']))
        self.assertEqual(study['history'][2]['eliminated'],['linux/concurrent','windows/concurrent'])
        self.assertEqual(study['history'][2]['frontier'],[2])
    def test_missing_secondary_control_prevents_a_comparable_windows_verdict(self):
        from decision import decide
        b=json.loads((HERE/'lineage.json').read_bytes())['6727e8a']
        r=json.loads((HERE/'evidence/50464655817-6727e8a-windows.json').read_bytes())
        self.assertTrue(r.pop('recordControl')['passed'])
        with tempfile.TemporaryDirectory() as tmp:
            p=Path(tmp)/'data'
            p.write_text(json.dumps(r))
            with self.assertRaisesRegex(ValueError,'secondary control'):
                decide(b['pin'],{'windows':p},r['run'],r['evaluation'],b['linux'])
