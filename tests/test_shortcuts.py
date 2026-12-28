"""Build and exercise the Windows shortcut manager independently of speech."""

import os
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]


@unittest.skipUnless(sys.platform == "win32", "Requires the Windows hotkey API")
class ShortcutTests(unittest.TestCase):
    def test_settings_and_hotkeys(self):
        csc = (
            Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
        )
        with tempfile.TemporaryDirectory() as folder:
            exe = Path(folder) / "ShortcutTests.exe"
            subprocess.run(
                [
                    csc,
                    "/nologo",
                    "/codepage:65001",
                    "/platform:x64",
                    "/r:System.Windows.Forms.dll",
                    "/r:System.Drawing.dll",
                    f"/out:{exe}",
                    ROOT / "Shortcuts.cs",
                    ROOT / "tests/ShortcutTests.cs",
                ],
                check=True,
            )
            subprocess.run([exe], check=True, timeout=15)


if __name__ == "__main__":
    unittest.main()
