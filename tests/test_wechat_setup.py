"""Client installation with test fixtures only. No outbound requests."""

import hashlib
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import setup_wechat


class ClientSetup(unittest.TestCase):
    def test_fresh_and_existing_profiles(self):
        payload = b"test client"
        manifest = {"test.py": hashlib.sha256(payload).hexdigest()}
        with tempfile.TemporaryDirectory() as folder, patch.object(setup_wechat, "FILES", manifest):
            root = Path(folder)
            setup_wechat.install(root, lambda *_: payload)
            self.assertEqual([p.name for p in root.iterdir()], ["test.py"])
            identity = root / "wetype.json"
            identity.write_text("keep", encoding="utf-8")
            setup_wechat.install(root, lambda *_: self.fail("unexpected download"))
            self.assertEqual(identity.read_text(encoding="utf-8"), "keep")

    def test_invalid_download_is_not_installed(self):
        expected = hashlib.sha256(b"good").hexdigest()
        with tempfile.TemporaryDirectory() as folder, patch.object(
            setup_wechat, "FILES", {"first.py": expected, "last.py": expected}
        ):
            root = Path(folder)
            with self.assertRaises(ValueError):
                setup_wechat.install(root, lambda name, _: b"good" if name == "first.py" else b"bad")
            self.assertEqual(list(root.iterdir()), [])
