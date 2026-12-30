"""Prepare a per-user, verified WeType client. Never provision another user's ID."""

import argparse
import hashlib
import io
import os
import subprocess
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
from wetype_stream import CLIENT, FILES

COMMIT = "3f937af7bee68708992ce1a5b3051a0a5635cf7d"
UPSTREAM = f"yc-2018/DoubaoVoiceIME/{COMMIT}/app"
OPUS_WHEEL = (
    "https://files.pythonhosted.org/packages/a7/7a/"
    "0fbac30a189599d32a9cb8439b38b95521c091e041c3736d2a0c947c7f10/"
    "av-18.1.1-cp311-abi3-win_amd64.whl"
)
OPUS_WHEEL_HASH = "2f93f859e0705abe2958889ef08699db44a3ff11964e1bbe2a6beb95a680e248"
OPUS_LIB = "av.libs/libopus-0-fd93589beb88f4dfcd0e011d5bb9c995.dll"


def verify(data, expected):
    if hashlib.sha256(data).hexdigest() != expected:
        raise ValueError("SHA-256 mismatch")
    return data


def retrieve(url, digest, limit=96 * 1024):
    with urllib.request.urlopen(url, timeout=30) as source:
        if not source.geturl().startswith("https://"):
            raise ValueError("Expected HTTPS")
        return verify(source.read(limit + 1), digest)


def fetch_file(name, digest):
    if name == "opus.dll":
        local = ROOT / "cloud-runtime" / name
        if local.is_file():
            return verify(local.read_bytes(), digest)
        data = retrieve(OPUS_WHEEL, OPUS_WHEEL_HASH, 32 * 1024 * 1024)
        with zipfile.ZipFile(io.BytesIO(data)) as wheel:
            return verify(wheel.read(OPUS_LIB), digest)
    for base in (
        f"https://raw.githubusercontent.com/{UPSTREAM}",
        f"https://cdn.jsdelivr.net/gh/yc-2018/DoubaoVoiceIME@{COMMIT}/app",
    ):
        try:
            return retrieve(base + "/" + name, digest)
        except (OSError, ValueError):
            continue
    raise OSError(f"Could not verify {name} from GitHub or jsDelivr. Check network access.")


def install(folder, fetch=fetch_file):
    folder.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=folder) as temp:
        stage = Path(temp)
        for name, digest in FILES.items():
            target = folder / name
            if target.is_file() and hashlib.sha256(target.read_bytes()).hexdigest() == digest:
                continue
            print("Preparing", name, flush=True)
            (stage / name).write_bytes(verify(fetch(name, digest), digest))
        for path in stage.iterdir():
            os.replace(path, folder / path.name)


def check():
    print("Checking WeType client without recording...", flush=True)
    result = subprocess.run(
        [sys.executable, "-I", "-B", "-X", "utf8", str(ROOT / "wetype_stream.py")],
        cwd=ROOT, input=b"QUIT\n", stdout=subprocess.PIPE, timeout=35, check=True,
    )
    if result.stdout.splitlines() != [b"READY"]:
        raise RuntimeError("The WeType worker did not start")
    print("Checks passed. Open XqcAnything.exe.", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true")
    args = parser.parse_args()
    if not args.check:
        install(CLIENT)
    check()
