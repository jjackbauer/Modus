import json
import unittest
from pathlib import Path
from ledger import measure, verify
from study import Observation, classify, calibration, lesson_state, FIELDS


class Study(unittest.TestCase):
    def test_baseline(self):
        records=[json.loads(l) for l in Path(__file__).with_name('frozen.jsonl').read_text().splitlines()]
        anchor='c2885a7baeb24541c5b06c858c9e209d81800603b553bce60ed66ff071d9a78c'
        verify(records,anchor)
        rows=[r['data'] for r in records]
        self.assertEqual([sum(r[k] for r in rows) for k in
                          ('dispatches','uniqueSessionIds','implementationAttempts','failedImplementations')],
                         [424,423,108,49])
        self.assertEqual(calibration(rows)[5],dict(tp=24,fp=2,fn=25,tn=57))
        with self.assertRaises(ValueError):
            verify(records[:-1],anchor)
        records[0]['data']['outcome']='altered'
        with self.assertRaises(ValueError):
            verify(records,anchor)

    def test_missing_usage_and_duplicate(self):
        s=dict(SessionId={'Value':'a'},AgentDefinitionId={'Value':'factory.implementations-analyst'})
        self.assertEqual(measure({},[s])['unpriced'],1)
        with self.assertRaises(ValueError):
            measure({},[s,s])

    def test_progress(self):
        req=frozenset('xy')
        def point(errors,checks='xy',**kwargs):
            return Observation(frozenset(errors),frozenset(checks),'observed',**kwargs)
        a,b,c=point('ab'),point('a'),point('a',hypothesis='same')
        for history,label in [([a,b],'progress'),([a,b,a],'oscillation'),([b,a],'regression'),
                              ([b,point('ab','xyz')],'exploration'),([a,point('','x')],'uncertain'),
                              ([b,point('',claimed=True,checks='x')],'false-convergence'),
                              ([point('a',exhausted=True)],'premature-termination'),
                              ([a,a,a],'stagnation'),([c,c],'repeated-failure'),([point('')],'verified')]:
            self.assertEqual(classify(history,req),label)

    def test_negative_transfer(self):
        proposal={k:'fixture' for k in FIELDS}
        proposal['version']=1
        pair={**proposal,'kind':'paired','pair':1,'with':1,'without':0,'regression':False}
        promote=dict(proposal,kind='promote',independentApproval=True)
        with self.assertRaises(ValueError):
            lesson_state([proposal,promote])
        events=[proposal,pair,promote]
        self.assertEqual(lesson_state(events),'validated')
        events.append(dict(pair,pair=2,regression=True))
        self.assertEqual(lesson_state(events),'demoted')
        self.assertEqual(lesson_state(events+[dict(proposal,kind='retire')]),'retired')
        with self.assertRaises(ValueError):
            lesson_state(events+[promote])
