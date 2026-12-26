"""Offline controls for transferring large private job inputs."""
import unittest
import zlib

from nacl.exceptions import CryptoError
import relay as r


class RequestSize(unittest.TestCase):
    def test_large_authenticated_request_preserves_identity_and_unicode(self):
        sender, worker = r.PrivateKey.generate(), r.PrivateKey.generate()
        client = bytes(sender.public_key).hex()
        runner = bytes(worker.public_key).hex()
        value = {'source': 'ação\n' * 140000, 'history': [1, None, False]}
        self.assertGreater(len(r.encode(value)), r.LIMIT)
        raw = r.seal(sender, runner, 'trial', '9', 'request', value)
        self.assertLess(len(raw), r.LIMIT)
        self.assertEqual(r.unseal(worker, client, 'trial', '9', 'request', raw), value)
        for name, run, direction in [('other','9','request'),('trial','8','request'),('trial','9','response')]:
            with self.assertRaises(ValueError):
                r.unseal(worker, client, name, run, direction, raw)
        with self.assertRaises(CryptoError):
            r.unseal(r.PrivateKey.generate(), client, 'trial', '9', 'request', raw)

    def test_truncated_trailing_duplicate_or_large_stream_refused(self):
        compressed = zlib.compress(b'x' * 100)
        for bad in (b'', b'junk', compressed[:-1], compressed+b'!', compressed*2,
                    zlib.compress(b'z'*(r.REQUEST_LIMIT+1))):
            with self.assertRaises(ValueError):
                r.expand_request(r.PACKED+bad)

    def test_only_registered_history_can_expand(self):
        item = {"source": "ação" * 20000}
        payload = {"input": "pinned", "request": {"event": "resolve-veto", "individualConvergence": True,
                   "convergencePrefix": [item] * 20}}
        packed = r.pack_history(payload)
        self.assertLess(len(r.encode(packed)), r.LIMIT)
        self.assertEqual(r.unpack_history(packed), payload)
        self.assertIn("convergencePrefix", payload["request"])
        with self.assertRaises(ValueError):
            r.unpack_history(dict(packed, request=dict(packed["request"], convergencePrefix=[])))
        from unittest.mock import patch
        with patch.object(r, "HISTORY_LIMIT", 128), self.assertRaises(ValueError):
            r.unpack_history(packed)
        packed["request"]["individualConvergence"] = False
        with self.assertRaises(ValueError):
            r.unpack_history(packed)

    def test_raw_compatibility_and_limit(self):
        self.assertEqual(r.request_bytes(b'{}'),b'{}')
        self.assertEqual(r.expand_request(b'{}'),b'{}')
        exact = b'0'*r.REQUEST_LIMIT
        self.assertEqual(r.expand_request(r.request_bytes(exact)),exact)
        for fn in (r.request_bytes,r.expand_request):
            with self.assertRaises(ValueError):
                fn(exact+b'0')
