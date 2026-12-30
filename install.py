"""Local Windows setup and non-interactive checks for XQC ANYTHING."""

import argparse
import os
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT))
import models

EXE = ROOT / "XqcAnything.exe"
PYTHON = ROOT / "runtime/Scripts/python.exe"
GPU_PYTHON = ROOT / "gpu-runtime/Scripts/python.exe"
FLAGS = ["-I", "-B", "-X", "utf8"]


def run(*cmd, **kwargs):
    return subprocess.run(cmd, cwd=ROOT, check=True, **kwargs)


def prepare_python(python, requirements):
    if not python.is_file():
        run(sys.executable, *FLAGS, "-m", "venv", python.parents[1])
    run(
        python,
        *FLAGS,
        "-m",
        "pip",
        "--disable-pip-version-check",
        "install",
        "--only-binary=:all:",
        "--no-input",
        "-r",
        requirements,
    )


def build():
    compiler = (
        Path(os.environ["WINDIR"]) / "Microsoft.NET/Framework64/v4.0.30319/csc.exe"
    )
    if not compiler.is_file():
        raise RuntimeError("Missing .NET Framework 4.x C# compiler.")
    run(
        compiler,
        "/nologo",
        "/codepage:65001",
        "/target:winexe",
        "/platform:x64",
        "/optimize+",
        f"/out:{EXE}",
        "/r:System.Windows.Forms.dll",
        "/r:System.Drawing.dll",
        "/r:Microsoft.CSharp.dll",
        "XqcAnything.cs",
        "Shortcuts.cs",
        "ShortcutDialog.cs",
    )


def check(gpu, samples):
    print("Checking input mapping, overlay and speech engine ...", flush=True)
    run(EXE, "--test", timeout=30)
    run(
        PYTHON,
        *FLAGS,
        "stream.py",
        "--test",
        *(["--samples"] if samples else []),
        timeout=120,
    )
    worker = run(
        PYTHON,
        *FLAGS,
        "stream.py",
        "--probe",
        input=b"QUIT\n",
        stdout=subprocess.PIPE,
        timeout=60,
    )
    if worker.stdout.splitlines() != [b"READY"]:
        raise RuntimeError("Unexpected response from the speech worker")
    if gpu:
        result = run(
            GPU_PYTHON,
            *FLAGS,
            "turbo.py",
            input=b"",
            stdout=subprocess.PIPE,
            timeout=120,
        )
        if result.stdout.splitlines() != [b"READY"]:
            raise RuntimeError("Could not start the optional GPU worker")
        print("GPU warm-up passed.")
    print("Checks passed. Open XqcAnything.exe to start dictation.", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--wechat", action="store_true",
        help="Install only the WeType online client, without local speech models",
    )
    parser.add_argument(
        "--prepare",
        action="store_true",
        help="Install components for a running Windows executable without rebuilding it",
    )
    parser.add_argument(
        "--check",
        action="store_true",
        help="Only run local checks, without downloading or building",
    )
    parser.add_argument(
        "--samples",
        action="store_true",
        help="Also test two upstream sample recordings",
    )
    parser.add_argument(
        "--gpu",
        action="store_true",
        help="Include the optional NVIDIA spelling assistant",
    )
    args = parser.parse_args()
    if args.wechat and (args.gpu or args.samples):
        parser.error("--gpu and --samples are for the local recognizer")
    if (
        sys.platform != "win32"
        or sys.maxsize <= 2**32
        or sys.version_info[:2] != (3, 11)
    ):
        raise RuntimeError("Use 64-bit Python 3.11 on Windows.")
    if args.wechat:
        if not args.check:
            prepare_python(PYTHON, "requirements-wechat.txt")
            if not args.prepare or not EXE.is_file():
                build()
        run(PYTHON, *FLAGS, "setup_wechat.py", *(["--check"] if args.check else []))
        run(EXE, "--test", timeout=30)
        return
    if not args.check:
        prepare_python(PYTHON, "requirements.txt")
        if not args.prepare or not EXE.is_file():
            build()
        models.fetch(ROOT / "model", models.ZIPFORMER, models.CPU_FILES)
        models.fetch(ROOT / "model/english", models.ENGLISH, models.ENGLISH_FILES)
        if args.samples:
            models.fetch(
                ROOT / "samples", models.ZIPFORMER + "/test_wavs", models.SAMPLES
            )
        if args.gpu:
            prepare_python(GPU_PYTHON, "requirements-gpu.txt")
            models.fetch(ROOT / "turbo-model", models.WHISPER, models.GPU_FILES)
    check(args.gpu, args.samples)


if __name__ == "__main__":
    try:
        main()
    except (OSError, RuntimeError, subprocess.SubprocessError) as error:
        sys.exit(f"Setup error: {error}")
