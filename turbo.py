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


def headroom():
    free, total = ctypes.c_size_t(), ctypes.c_size_t()
    return (
        not cu.cuMemGetInfo_v2(ctypes.byref(free), ctypes.byref(total))
        and free.value > 5 * 1024**3
    )


if not headroom():
    sys.exit(1)
import numpy as np
from faster_whisper import WhisperModel

path = Path(__file__).resolve().parent / "turbo-model"
model = WhisperModel(
    str(path), device="cuda", compute_type="float16", local_files_only=True
)


def decode(x):
    parts, _ = model.transcribe(
        x,
        language="zh",
        beam_size=1,
        temperature=0,
        without_timestamps=True,
        condition_on_previous_text=False,
        initial_prompt="中英混合听写。Python、Windows、GitHub、OpenAI、VS Code。",
        vad_filter=False,
    )
    result = "".join(
        s.text for s in parts if s.avg_logprob > -1.0 and s.no_speech_prob < 0.65
    )
    return re.findall("[A-Za-z][A-Za-z0-9.]*", result.upper())[-3:]


decode(np.zeros(16000, dtype=np.float32))
print("READY", flush=True)
while True:
    h = sys.stdin.buffer.read(4)
    if len(h) != 4:
        break
    size = struct.unpack("<I", h)[0]
    if size > 320000 or not headroom():
        break
    data = sys.stdin.buffer.read(size)
    if len(data) != size:
        break
    print(json.dumps(decode(np.frombuffer(data, dtype="<f4"))), flush=True)
