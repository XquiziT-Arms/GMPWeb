"""Run: python3 -I tools/pages/test_secret_scan.py"""
import os
import subprocess
import sys
import tempfile
import unittest

SCAN = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'secret-scan.py')


class SecretScan(unittest.TestCase):
    def scan(self, files):
        """secret-scan.py's exit code on a site holding FILES (name: bytes), with a made-up secret."""
        with tempfile.TemporaryDirectory() as d:
            secret = os.path.join(d, 'secret')
            with open(secret, 'w') as f:
                f.write('not-the-real-secret-0123456789\n')
            site = os.path.join(d, 'site')
            for name, data in files.items():
                path = os.path.join(site, name)
                os.makedirs(os.path.dirname(path), exist_ok=True)
                with open(path, 'wb') as f:
                    f.write(data)
            return subprocess.run([sys.executable, '-I', SCAN, secret, site], capture_output=True).returncode

    def test_clean_site_passes(self):
        self.assertEqual(self.scan({'index.html': b'<p>hi</p>', 'app/gmp.wasm': b'\0asm'}), 0)

    def test_loads_and_databases_by_name(self):
        for name in ('grt-db.secret', 'x.db', 'x.sqlite', 'a/x.grtload', 'a/x.gmpload', 'a/X.GMPLOAD'):
            with self.subTest(name=name):
                self.assertEqual(self.scan({'index.html': b'', name: b'anything'}), 1)

    def test_secret_text(self):
        self.assertEqual(self.scan({'a.js': b'x="not-the-real-secret-0123456789"'}), 1)
        self.assertEqual(self.scan({'a.bin': 'not-the-real-secret-0123456789'.encode('utf-16-le')}), 1)

    def test_secret_encoded(self):
        import base64
        s = b'not-the-real-secret-0123456789'
        for pad in (b'', b'x', b'xy', b'xyz'):
            blob = base64.b64encode(pad + s + b' and more after it')
            with self.subTest(pad=pad):
                self.assertEqual(self.scan({'a.json': b'{"x":"' + blob + b'"}'}), 1)
                self.assertEqual(self.scan({'a.json': base64.urlsafe_b64encode(pad + s + b'??>>')}), 1)
        self.assertEqual(self.scan({'a.txt': s.hex().encode()}), 1)
        self.assertEqual(self.scan({'a.txt': base64.b64encode(b'something else entirely, long enough')}), 0)

    def test_database_whatever_its_name(self):
        self.assertEqual(self.scan({'data.bin': b'SQLite format 3\0' + bytes(1008)}), 1)
        page = bytearray(1024)
        page[16:24] = b'\x04\x00\x01\x01\x0c\x40\x20\x20'
        self.assertEqual(self.scan({'x.dat': bytes(page) * 2}), 1)
        self.assertEqual(self.scan({'x.dat': bytes(page)[:1000]}), 0)


if __name__ == '__main__':
    unittest.main()
