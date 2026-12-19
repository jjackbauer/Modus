"""Broker controls run entirely offline. No synthetic result counts as inference."""
import json
import os
import sys
import tempfile
import unittest
from decimal import Decimal
from pathlib import Path
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parent))
import broker
from broker import Broker, BrokerError


def reply(content='{"ok":true}', reason="stop"):
    return dict(model="deepseek-flash",
                usage=dict(prompt_tokens=100, prompt_cache_hit_tokens=60,
                           prompt_cache_miss_tokens=40, completion_tokens=30),
                choices=[dict(finish_reason=reason, message=dict(content=content))])


class BrokerTests(unittest.TestCase):
    def setUp(self):
        root = tempfile.TemporaryDirectory()
        self.addCleanup(root.cleanup)
        self.path = Path(root.name) / "logs" / "batch.jsonl"
        env = patch.dict(os.environ, DEEPSEEK_API_KEY="never-log-this",
                          DEEPSEEK_BASE_URL="https://api.deepseek.com/v1/")
        env.start()
        self.addCleanup(env.stop)
        post = patch.object(broker, "_post", return_value=reply())
        self.post = post.start()
        self.addCleanup(post.stop)
        self.b = Broker(self.path)
        self.args = ("factory.review", "private system", "immutable input", "work item 1")

    def test_cache_and_telemetry(self):
        self.assertEqual(self.b.generate(*self.args), {"ok": True})
        self.b.generate(*self.args[:3], "work item 2", retry_of=1)
        calls = self.post.call_args_list
        self.assertEqual(len(calls), 2)
        self.assertEqual(calls[0].args[1], "/v1/chat/completions")
        first, second = [json.loads(c.args[2]) for c in calls]
        self.assertNotIn("tools", first)
        self.assertEqual(first["thinking"], {"type": "disabled"})
        self.assertEqual(first["messages"][0], second["messages"][0])
        self.assertTrue(second["messages"][1]["content"].startswith(self.args[2]))
        summary = Broker(self.path).summary()
        self.assertEqual(summary["roles"]["factory.review"]["succeeded"], 2)
        self.assertEqual(summary["estimateLowUSD"], "0.00004836")
        self.assertEqual(summary["estimateHighUSD"], "0.00009672")
        self.assertEqual(summary["retryHighUSD"], "0.00004836")
        self.assertEqual(summary["hit"] + summary["miss"], summary["input"])
        self.assertEqual(summary["output"], 60)
        self.assertIsNone(summary["providerUSD"])
        history = self.path.read_text()
        for secret in ("never-log-this", *self.args[1:], '"ok"'):
            self.assertNotIn(secret, history)

    def test_failed_completion_still_costs(self):
        for malformed in (reply(""), reply("[]"), reply('{"x":2,"x":3}'),
                          reply('{"x":NaN}'), reply(reason="length")):
            self.post.return_value = malformed
            with self.assertRaises(BrokerError):
                self.b.generate(*self.args)
        report = self.b.summary()
        self.assertEqual(report["failedHighUSD"], report["estimateHighUSD"])
        self.assertEqual(report["roles"]["factory.review"]["failed"], 5)
        self.assertEqual(report["unpriced"], 0)

    def test_provider_failure_and_unknown_usage(self):
        broken = reply()
        broken["usage"]["prompt_cache_hit_tokens"] = 5
        unknown = reply()
        unknown["model"] = "different"
        self.post.side_effect = [TimeoutError("never-log-this"), broken, unknown]
        for _ in range(3):
            with self.assertRaises(BrokerError) as caught:
                self.b.generate(*self.args)
            self.assertNotIn("never-log-this", str(caught.exception))
        report = Broker(self.path).summary()
        self.assertEqual(report["sessions"], 3)
        self.assertEqual(report["unpriced"], 3)
        self.assertGreater(Decimal(report["heldUSD"]), 0)
        self.assertEqual(Decimal(report["heldUSD"]) + Decimal(report["remainingUSD"]), Decimal(".50"))
        self.assertEqual(self.post.call_count, 3)

    def test_interrupted_call_preserves_reservation(self):
        self.post.side_effect = KeyboardInterrupt
        with self.assertRaises(KeyboardInterrupt):
            self.b.generate(*self.args)
        other = Broker(self.path)
        self.assertEqual(other.summary()["roles"]["factory.review"]["unresolved"], 1)
        self.assertLess(other.remaining_usd, Decimal(".50"))
        self.post.side_effect = None
        other.generate(*self.args, retry_of=1)
        self.assertEqual(other.summary()["unpriced"], 1)
        self.assertEqual(other.sessions, 2)

    def test_policy_caps_and_replay(self):
        short = Broker(self.path.parent / "new", max_calls=1)
        peer = Broker(short.path, max_calls=1)
        short.generate(*self.args)
        with self.assertRaisesRegex(BrokerError, "budget"):
            peer.generate(*self.args)
        with self.assertRaisesRegex(BrokerError, "policy"):
            Broker(short.path, max_calls=2)
        with self.assertRaisesRegex(BrokerError, "budget"):
            Broker(self.path.parent / "tiny", budget_usd=".000001").generate(*self.args)
        with self.assertRaisesRegex(BrokerError, "context"):
            self.b.generate(*self.args[:3], "x" * broker.WINDOW)
        self.assertEqual(self.post.call_count, 1)

    def test_prefix_and_retry_identity(self):
        self.b.generate(*self.args)
        with self.assertRaisesRegex(BrokerError, "prefix"):
            self.b.generate(*self.args[:2], "other", "new")
        for invalid in (True, 0, 2):
            with self.assertRaisesRegex(BrokerError, "retry"):
                self.b.generate(*self.args, retry_of=invalid)
        with self.assertRaisesRegex(BrokerError, "retry"):
            self.b.generate("other", *self.args[1:], retry_of=1)
        self.assertEqual(self.post.call_count, 1)

    def test_untrusted_endpoint(self):
        for url in ("http://api.deepseek.com", "https://api.deepseek.com.invalid",
                    "https://api.deepseek.com@invalid", "https://api.deepseek.com/?key", ""):
            os.environ["DEEPSEEK_BASE_URL"] = url
            with self.assertRaises(BrokerError):
                self.b.generate(*self.args)
        self.post.assert_not_called()

    def test_lock_corruption_and_truncation(self):
        with self.b._locked():
            with self.assertRaises(BrokerError):
                Broker(self.path)
        self.b.generate(*self.args)
        raw = self.path.read_bytes()
        for damaged in (raw[:-1], b"", raw.replace(b"factory.review", b"factory.other")):
            self.path.write_bytes(damaged)
            with self.assertRaises(BrokerError):
                self.b.generate(*self.args)
        self.assertEqual(self.post.call_count, 1)

    def test_anchor_detects_rollback(self):
        old = self.path.read_bytes()
        self.b.generate(*self.args)
        head = self.b.summary()["head"]
        Broker(self.path, expected_head=head)
        self.path.write_bytes(old)
        with self.assertRaisesRegex(BrokerError, "anchor"):
            Broker(self.path, expected_head=head)
        with self.assertRaisesRegex(BrokerError, "anchor"):
            self.b.generate(*self.args)
        self.path.unlink()
        with self.assertRaises(BrokerError):
            self.b.generate(*self.args)
        self.assertEqual(self.post.call_count, 1)

    def test_overrun_latches_hold(self):
        with self.assertRaisesRegex(BrokerError, "bound-exceeded"):
            self.b.generate(*self.args, max_tokens=1)
        with self.assertRaisesRegex(BrokerError, "previous bound"):
            Broker(self.path).generate(*self.args)
        self.assertEqual(self.post.call_count, 1)

    def test_no_redirect(self):
        with patch.object(broker.http.client, "HTTPSConnection") as conn:
            conn.return_value.getresponse.return_value.status = 307
            with self.assertRaisesRegex(BrokerError, "http-307"):
                self.original("fake", "/chat/completions", b"{}", 1)
            self.assertEqual(conn.return_value.request.call_count, 1)

    original = staticmethod(broker._post)


class ExactFraming(unittest.TestCase):
    def test_retry_keeps_failed_cost_and_single_valid_artifact(self):
        bad='@@FILE file\n@@SEARCH\na\n@@REPLACE\nb\n@@REPLACE\nd\n@@END\n'
        good=bad.replace('b\n@@REPLACE','b\n@@SEARCH\nc\n@@REPLACE')
        with tempfile.TemporaryDirectory() as tmp, patch.object(broker,'_credentials',return_value=('mock','/')), \
                patch.object(broker,'_post',side_effect=[reply(bad),reply(good)]):
            path=Path(tmp)/'ledger'
            b=Broker(path)
            args=('implementation','system','base','repair')
            with self.assertRaisesRegex(BrokerError,'record-format'):
                b.generate(*args,exact_edits=True)
            result=b.generate(*args,exact_edits=True,retry_of=1)
            from edits import expand
            self.assertEqual(expand({'file':'a\nc\n'},result)['files']['file'],'b\nd\n')
            summary=Broker(path).summary()
            self.assertEqual(summary['roles']['implementation']['failed'],1)
            self.assertEqual(summary['roles']['implementation']['succeeded'],1)
            self.assertEqual(summary['failedHighUSD'],summary['retryHighUSD'])
            self.assertGreater(Decimal(summary['failedHighUSD']),0)


if __name__ == "__main__":
    unittest.main()
