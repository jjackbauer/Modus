"""Offline trust boundary tests. No production code, credentials or network required."""
import base64
from contextlib import redirect_stdout
from io import StringIO
import os
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from nacl.exceptions import CryptoError
import relay as r


class RelayTest(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        root = Path(temp.name)
        self.folder = root / "offline"
        self.worker = root / "modus-dispatch"
        self.dispatch = self.folder / "dispatch.json"
        r.create(self.folder)
        self.data = r.dispatch(self.dispatch.read_bytes())
        self.env = dict(GITHUB_ACTOR="jjackbauer", GITHUB_REPOSITORY=r.REPO,
                        GITHUB_REF="refs/heads/" + r.BRANCH, GITHUB_RUN_ID="127",
                        RUNNER_TEMP=str(root), GITHUB_OUTPUT=str(root / "output"),
                        GITHUB_RUN_ATTEMPT="1", GH_TOKEN="dummy")
        for context in (patch.dict(os.environ, self.env), patch.object(r, "DISPATCH", self.dispatch)):
            context.start()
            self.addCleanup(context.stop)
        self.assertTrue(r.main("handshake"))
        self.runner = (self.worker / "public.txt").read_text()
        self.marker = "private-synthetic-payload"
        self.secret = dict(text=self.marker * 2000, sample="João")
        r.client_seal(self.folder, "127", self.runner, self.secret)
        self.raw = (self.folder / "request.json").read_bytes()

    def invoke(self, callback):
        log = StringIO()
        with patch.object(r, "fetch", return_value=self.raw), patch.object(r, "infer", callback), redirect_stdout(log):
            self.assertTrue(r.main("receive"))
            result = r.main("produce")
        self.assertNotIn(self.marker, log.getvalue())
        self.assertNotIn(self.marker.encode(), self.raw)
        self.assertFalse((self.worker / "worker.private").exists())
        raw = r.recover_log(log.getvalue())
        self.assertEqual(raw, (self.worker / "response.json").read_bytes())
        with self.assertRaises(ValueError):
            r.recover_log(log.getvalue() + log.getvalue())
        return result, r.client_open(self.folder, raw)

    def test_authenticated_round_trip(self):
        def echo(request):
            print(self.marker)
            return request
        self.assertEqual(self.invoke(echo), (True, self.secret))
        self.assertEqual((self.folder / "client.private").stat().st_mode & 0o777, 0o600)

    def test_production_errors_do_not_spill(self):
        def fault(request):
            raise RuntimeError(self.marker)
        self.assertEqual(self.invoke(fault), (False, {"relayError": "RuntimeError"}))

    def test_replay_and_wrong_direction(self):
        with self.assertRaises(ValueError):
            r.client_open(self.folder, self.raw)
        with patch.dict(os.environ, {"GITHUB_RUN_ATTEMPT": "2"}):
            with self.assertRaises(ValueError):
                r.main("produce")
        with self.assertRaises(FileExistsError):
            r.client_seal(self.folder, "127", self.runner, self.secret)

    def test_tampering_and_different_client(self):
        outer = r.parse(self.raw)
        packet = bytearray(base64.b64decode(outer["ciphertext"]))
        packet[-1] ^= 1
        outer["ciphertext"] = base64.b64encode(packet).decode("ascii")
        with self.assertRaises(CryptoError):
            r.client_open(self.folder, r.encode(outer))
        fake = r.PrivateKey.generate()
        with self.assertRaises(CryptoError):
            r.unseal(fake, self.runner, self.data["id"], "127", "request", self.raw)

    def test_stale_request_is_ignored(self):
        old = r.parse(self.raw)
        old["run"] = "126"
        with patch.object(r, "fetch", side_effect=[None, r.encode(old), self.raw]), patch.object(r.time, "sleep"):
            self.assertEqual(r.wait_for_message(self.data, "127", "unused"), self.raw)
        with self.assertRaises(ValueError):
            r.unseal(r.PrivateKey.generate(), self.runner, self.data["id"], "128", "request", self.raw)

    def test_infer_only_pipes_to_fixed_factory_host(self):
        with patch.object(r.subprocess, "run") as child:
            child.return_value.stdout = b'{"accepted":false}'
            self.assertEqual(r.infer(self.secret), {"accepted":False})
            child.assert_called_once()
            args, kw = child.call_args
            self.assertEqual(args[0][0], "dotnet")
            self.assertTrue(args[0][1].endswith("Wip.Factory.Host.dll"))
            self.assertEqual(args[0][2:], ["factory", "web-produce"])
            self.assertEqual(r.parse(kw["input"]), self.secret)
            self.assertNotIn(self.marker, str(args))
            self.assertIs(kw["stderr"], r.subprocess.DEVNULL)

    def test_nonowner_refused(self):
        with patch.dict(os.environ, {"GITHUB_ACTOR": "nobody"}), patch.object(r, "fetch") as fetch:
            with self.assertRaises(ValueError):
                r.main("receive")
            fetch.assert_not_called()


if __name__ == "__main__":
    unittest.main()
