import json
import unittest
from production import review_frame, digest

class RegistryFrame(unittest.TestCase):
    def test_exact_and_fallback(self):
        path = 'Cargo.lock'
        line = 'source = "registry+https://github.com/rust-lang/crates.io-index"'
        raw = (line + '\n') * 226 + 'name = "café"\nsource = "other"\t'
        first, payload = review_frame(path, raw, set()).split('\n', 1)
        _, size, rule, pin = json.loads(first)
        self.assertEqual(size, len(payload[:-1].encode()))
        self.assertGreater(len(raw.encode()) - size, 10000)
        self.assertEqual(pin, digest(raw))
        self.assertEqual(raw, payload[:-1].replace(rule['replace'], rule['with']))
        for name, body, changed in [(path, raw, {path}), (path, raw + rule['replace'], set()),
                                    ('other.lock', raw, set()), (path, line, set())]:
            header, data = review_frame(name, body, changed).split('\n', 1)
            self.assertEqual([name, len(body.encode())], json.loads(header))
            self.assertEqual(data, body + '\n')
