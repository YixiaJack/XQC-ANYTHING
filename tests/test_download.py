"""Exercise the download path with local bytes only."""

import contextlib
import hashlib
import io
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import models


class DownloadTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.target = self.root / "test.bin"
        self.expected = hashlib.sha256(b"abcdef").hexdigest()
        self.part = self.root / f"test.bin.{self.expected[:12]}.part"

    @staticmethod
    def response(body, status=200, **headers):
        response = io.BytesIO(body)
        response.status = status
        response.headers = headers
        return response

    def fetch(self, *replies):
        with (
            patch.object(models.urllib.request, "urlopen", side_effect=replies) as get,
            patch.object(models.time, "sleep"),
            contextlib.redirect_stdout(io.StringIO()),
        ):
            models.fetch(self.root, "example", {"test.bin": self.expected})
        return get

    def test_resume_after_dropped_connection(self):
        get = self.fetch(
            self.response(b"abc", **{"Content-Length": "6"}),
            self.response(b"def", 206, **{"Content-Range": "bytes 3-5/6"}),
        )
        self.assertEqual(get.call_args.args[0].get_header("Range"), "bytes=3-")
        self.assertEqual(self.target.read_bytes(), b"abcdef")
        self.assertFalse(self.part.exists())
        self.assertFalse(self.fetch().called)

    def test_server_may_ignore_resume_request(self):
        self.part.write_bytes(b"ab")
        self.fetch(self.response(b"abcdef"))
        self.assertEqual(self.target.read_bytes(), b"abcdef")

    def test_corruption_never_replaces_target(self):
        self.target.write_bytes(b"old")
        with self.assertRaisesRegex(RuntimeError, "SHA-256 mismatch"):
            self.fetch(*(self.response(b"wrong") for _ in range(3)))
        self.assertEqual(self.target.read_bytes(), b"old")


if __name__ == "__main__":
    unittest.main()
