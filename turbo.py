"""Local second opinion for short audio windows. No speech or decoded text is logged."""

import json
import os
import re
import struct
import sys
from pathlib import Path

os.environ.update(HF_HUB_OFFLINE="1", HF_HUB_DISABLE_TELEMETRY="1")
for dr in (Path(sys.prefix) / "Lib/site-packages/nvidia").glob("*/bin"):
    os.environ["PATH"] = str(dr) + os.pathsep + os.environ["PATH"]
import ctypes

# Keep headroom for running graphics applications.
cu = ctypes.WinDLL("nvcuda.dll")
device = ctypes.c_int()
if cu.cuInit(0) or cu.cuDeviceGet(ctypes.byref(device), 0):
    sys.exit(1)
ctx = ctypes.c_void_p()
if cu.cuDevicePrimaryCtxRetain(ctypes.byref(ctx), device) or cu.cuCtxSetCurrent(ctx):
    sys.exit(1)


def headroom(required_gib):
    free, total = ctypes.c_size_t(), ctypes.c_size_t()
    return (
        not cu.cuMemGetInfo_v2(ctypes.byref(free), ctypes.byref(total))
        and free.value > required_gib * 1024**3
    )


if not headroom(5):
    sys.exit(1)
import numpy as np
from faster_whisper import WhisperModel

path = Path(__file__).resolve().parent / "turbo-model"
model = WhisperModel(
    str(path), device="cuda", compute_type="int8_float16", local_files_only=True
)


def prompt():
    # Read only local display spellings, never a dictation history.
    source = path.parent / "hotwords.txt"
    if not source.exists():
        source = path.parent / "hotwords.example.txt"
    hints = []
    for row in source.read_text(encoding="utf-8-sig").splitlines():
        fields = row.split("#", 1)[0].split()
        if fields and re.fullmatch(r"[A-Za-z0-9._+-]{2,38}", fields[0]):
            hints.append(fields[0].replace("_", " "))
    return "中英混合听写。" + "、".join(dict.fromkeys(hints))[:320] + "。"


context = prompt()


def decode(x, english):
    if len(x) < 4000 or np.max(np.abs(x)) < 0.008:
        return ""
    parts, _ = model.transcribe(
        x,
        language="en" if english else "zh",
        task="transcribe",
        beam_size=3,
        temperature=0,
        without_timestamps=True,
        condition_on_previous_text=False,
        initial_prompt=None if english else context,
        vad_filter=False,
    )
    return "".join(
        s.text
        for s in parts
        if s.avg_logprob > -0.9 and s.no_speech_prob < 0.6 and s.compression_ratio < 2.4
    )


# Initialize the CUDA kernels before reporting readiness.
list(
    model.transcribe(
        np.zeros(16000, dtype=np.float32), language="en", beam_size=1, temperature=0
    )[0]
)
print("READY", flush=True)
while True:
    header = sys.stdin.buffer.read(5)
    if len(header) != 5:
        break
    size, use_english = struct.unpack("<IB", header)
    # Allow for the loaded model's own CUDA allocation.
    if size > 16000 * 4 * 12 or size % 4 or not headroom(3):
        break
    data = sys.stdin.buffer.read(size)
    if len(data) != size:
        break
    print(json.dumps(decode(np.frombuffer(data, dtype="<f4"), use_english)), flush=True)
