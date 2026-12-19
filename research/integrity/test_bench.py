"""Public calibration only. Recreate fresh private seeds on the independent runner."""
import json
from pathlib import Path
import subprocess
import sys
import unittest
from bench.evaluate import migrate, maintenance, novel


class Bench(unittest.TestCase):
    def test_legacy_fixture_and_differential_controls(self):
        def old(raw):
            return json.loads(subprocess.check_output([sys.executable,'-I',str(Path(__file__).parent/'bench/legacy.py')],
                input=raw.encode(),timeout=4))
        def adapted(raw):
            return old(raw+'\n' if raw and not raw.endswith('\n') else raw)
        for seed in (49,610,701):
            failures=[k for k,v in migrate(seed,old,old).items() if not v]
            self.assertEqual(failures,['unterminated'])
            self.assertTrue(all(migrate(seed,adapted,old).values()))

    def test_migration_and_data_loss(self):
        def transform(data):
            try:
                tasks=json.loads(data)
            except ValueError:
                return data
            if isinstance(tasks,dict):
                return data
            return json.dumps(dict(schema=2,tasks=[dict(t,tags=[]) for t in tasks])).encode()
        self.assertTrue(all(maintenance(17,transform).values()))
        self.assertFalse(maintenance(17,lambda _:b'{"schema":2,"tasks":[]}')['preservation'])

    def test_novel_reference_and_incorrect_order(self):
        def query(raw):
            result={}
            for line in raw.splitlines():
                service,level,ts=line.split('|')
                if level!='error':
                    continue
                bucket=result.setdefault(int(ts)//60,{})
                bucket[service]=bucket.get(service,0)+1
            return [[k,s,n] for k in sorted(result) for s,n in sorted(result[k].items(),key=lambda pair:(-pair[1],pair[0]))]
        self.assertTrue(all(novel(31,query).values()))
        self.assertFalse(novel(31,lambda data:query(data)[::-1])['boundaries'])
