"""Build the portable Windows release from an explicit, non-personal file list."""

import hashlib
import io
import json
import os
import subprocess
import sys
import tempfile
import zipfile
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
from install import build
from setup_wechat import OPUS_LIB, OPUS_WHEEL, OPUS_WHEEL_HASH, retrieve, verify
from wetype_stream import FILES

CACHE = ROOT / "build" / "release-cache"
OUT = ROOT / "dist" / "XQC-ANYTHING-Windows-x64.zip"
APP_FILES = (
    "XqcAnything.exe", "README.md", "docs/shortcuts.png",
    "XqcAnything.cs", "Shortcuts.cs", "ShortcutDialog.cs",
    "setup_wechat.py", "wetype_stream.py", "requirements-wechat.txt",
    "install.cmd", "install.py", "stream.py", "models.py", "vocabulary.py",
    "bilingual.py", "turbo.py", "hotwords.example.txt", "requirements.txt",
    "requirements-gpu.txt",
)


def cached(name, url, sha256):
    path = CACHE / name
    if path.exists():
        return verify(path.read_bytes(), sha256)
    data = retrieve(url, sha256, 64 * 1024 * 1024)
    path.write_bytes(data)
    return data


def runtime_files():
    manifest = json.loads((ROOT / "windows-runtime.json").read_text(encoding="utf-8"))
    for filename, spec in manifest.items():
        content = cached(filename, **spec)
        if filename.endswith(".txt"):
            yield filename, content
            continue
        with zipfile.ZipFile(io.BytesIO(content)) as package:
            for item in package.infolist():
                path = PurePosixPath(item.filename)
                if item.is_dir():
                    continue
                if path.is_absolute() or ".." in path.parts or "\\" in str(path) or ":" in str(path):
                    raise ValueError("Invalid archive member")
                if filename.startswith("sounddevice-") and str(path).startswith("_sounddevice_data/portaudio-binaries/"):
                    if path.name not in ("libportaudio64bit.dll", "README.md"):
                        continue
                if filename.startswith("numpy-") and "tests" in path.parts:
                    continue
                yield str(path), package.read(item)
    wheel = cached(OPUS_WHEEL.rsplit("/", 1)[1], OPUS_WHEEL, OPUS_WHEEL_HASH)
    with zipfile.ZipFile(io.BytesIO(wheel)) as av:
        yield "opus.dll", verify(av.read(OPUS_LIB), FILES["opus.dll"])


def main():
    CACHE.mkdir(parents=True, exist_ok=True)
    OUT.parent.mkdir(exist_ok=True)
    build()
    pending = OUT.with_suffix(".zip.part")
    with zipfile.ZipFile(pending, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for file in APP_FILES:
            archive.write(ROOT / file, "XQC-ANYTHING/" + file)
        for name, data in runtime_files():
            archive.writestr("XQC-ANYTHING/cloud-runtime/" + name, data)
    # Exercise the actual ZIP in a fresh, private profile. Never upload audio,
    # read the developer's online identity, or install another mouse hook.
    with tempfile.TemporaryDirectory(dir=CACHE) as temp:
        test = Path(temp)
        with zipfile.ZipFile(pending) as archive:
            archive.extractall(test)
        folder = test / "XQC-ANYTHING"
        env = dict(os.environ, LOCALAPPDATA=str(test / "test-profile"))
        for command in (
            [folder / "XqcAnything.exe", "--test"],
            [folder / "cloud-runtime/python.exe", "-I", "-B", "-X", "utf8", "setup_wechat.py"],
        ):
            subprocess.run(command, cwd=folder, env=env, check=True, timeout=160)
        if list(test.rglob("wetype.json")):
            raise RuntimeError("Unexpected device registration during setup")
    pending.replace(OUT)
    print(OUT, hashlib.sha256(OUT.read_bytes()).hexdigest())


if __name__ == "__main__":
    main()
