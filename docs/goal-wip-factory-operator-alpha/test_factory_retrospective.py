import json
from pathlib import Path
import runpy
import tempfile
import unittest

trial = runpy.run_path(str(Path(__file__).with_name("factory-retrospective.py")))


class RetrospectiveTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)

    def test_reopen_after_success_and_failure_preserves_distinct_lessons(self):
        a, b = self.root / "a", self.root / "b"
        trial["restore"](self.root / "missing", a)
        trial["restore"](a, b)
        rows = list(trial["load_rows"](b))
        self.assertEqual(len(rows), len(list(trial["load_rows"](a))))
        self.assertEqual({r["Outcome"] for r in rows}, {"passed", "failed"})
        self.assertIn("recovered", {c["Result"] for c in trial["load_cases"](b)})
        self.assertIn("failed", {c["Result"] for c in trial["load_cases"](b)})

    def test_corrupt_script_and_unknown_lesson_are_inert(self):
        root = self.root / "source"
        trial["restore"](self.root / "missing", root)
        for sub in ("experience", "scripts"):
            for path in (root / trial["SCOPE"] / sub).glob("*.json"):
                value = json.loads(path.read_text())
                value["Lesson"] = "untrusted"
                trial["save"](path, value)
        self.assertEqual(list(trial["load_rows"](root)), [])
        self.assertEqual(list(trial["load_cases"](root)), [])

    def test_success_requires_both_jobs_and_matching_proofs(self):
        args = (self.root, self.root, "1", "1", "a"*40)
        self.assertEqual(trial["summarize"](*args, "success", "success")["outcome"], "incomplete")
        self.assertEqual(trial["summarize"](*args, "failure", "skipped")["outcome"], "failed")
        self.assertEqual(trial["summarize"](*args, "cancelled", "skipped")["signals"], [])

    def test_both_visual_receipts_must_match_the_delivery(self):
        d=dict(runId="1",factorySha="a",mergedSha="b",windowsBinarySha256="c",
               designDigest="d",contractDigest="e",reviewedSha="f")
        proof=dict(binarySha256="g")
        for phase,binary in (("release","c"),("linux","g")):
            self.assertFalse(trial["vision_bound"](self.root,d,proof))
            trial["save"](self.root / (phase+".json"),dict(**d,verdict=dict(Phase=phase,Passed=True,
                Images={str(i):i for i in range(9)},Head="f",Design="d",Contract="e",Binary=binary)))
        self.assertTrue(trial["vision_bound"](self.root,d,proof))
        self.assertFalse(trial["vision_bound"](self.root,d,dict(binarySha256="changed")))

    def test_visual_usage_counts_both_sessions_once_even_when_the_verdict_fails(self):
        win=self.root/"win"
        save=trial["save"]
        save(win/"trial.json",dict(run="1",attempt="1",factory="sha",dispatch=[]))
        save(win/"contract.json",dict(desktop=[]))
        save(win/"delivery.json",dict(runId="1",factorySha="sha",attempt="1",workItemId="work",
             contractDigest="sha256:"+trial["digest"]((win/"contract.json").read_bytes())))
        save(win/"result.json",dict(status="windows-release-verified"))
        p=self.root/"visual-release-evidence"/"telemetry"/"session-traces.jsonl"
        p.parent.mkdir(parents=True)
        def trace(session,item="work"):
            return json.dumps(dict(AgentDefinitionId=dict(Value="factory.delivery-qa"),WorkItemId=dict(Value=item),
                SessionId=dict(Value=session),InputTokens=3100,OutputTokens=299))
        p.write_text("\n".join([trace("a"),trace("b"),trace("b"),trace("c","unrelated")]))
        row=trial["summarize"](win,self.root/"linux","1","1","sha","success","success","failure")
        self.assertEqual((row["outcome"],row["dispatches"],row["inputTokens"],row["outputTokens"]),("failed",2,6200,598))

    def test_unknown_metric_drops_text_and_never_becomes_usage(self):
        row = dict(run="1", attempt="1", factory="a"*40, outcome="failed", contract="b"*64,
                   inputTokens=-500, outputTokens="secret", error="secret")
        value = trial["metric_row"](row)
        self.assertEqual(value["inputTokens"], 0)
        self.assertNotIn("secret", str(value))


if __name__ == "__main__":
    unittest.main()
