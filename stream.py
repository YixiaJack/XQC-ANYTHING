"""Streaming dictation over local pipes. Never write speech or transcripts to disk."""

import base64
import json
import os
import queue
import struct
import subprocess
import sys
import threading
import time
import wave
from contextlib import suppress
from pathlib import Path

import numpy as np
import sherpa_onnx as so
import sounddevice as sd

HOME = Path(__file__).resolve().parent
# The tray launches this script with -I, which excludes the script directory.
sys.path.insert(0, str(HOME))
from vocabulary import StableText, load_vocabulary


class Turbo:
    """Consult the optional GPU worker without blocking the streaming recognizer."""

    def __init__(self):
        self.q = queue.Queue(1)
        self.latest = None
        self.ready = False
        self.py = HOME / "gpu-runtime/Scripts/python.exe"
        self.enabled = (
            self.py.is_file()
            and (HOME / "turbo-model/model.bin").is_file()
            and not (HOME / "cpu-only.flag").exists()
            and "--test" not in sys.argv
            and "--probe" not in sys.argv
        )
        if self.enabled:
            threading.Thread(target=self.run, daemon=True).start()

    def offer(self, sid, at, data):
        if not self.enabled:
            return
        try:
            self.q.put_nowait((sid, at, data))
        except queue.Full:
            pass

    def result(self, sid, tick):
        r = self.latest
        return r[2] if r and r[0] is sid and -4 <= r[1] - tick <= 39 else ()

    def run(self):
        p = None

        def close():
            self.ready = False
            if p:
                try:
                    p.stdin.close()
                    p.wait(timeout=2)
                except (OSError, subprocess.TimeoutExpired):
                    with suppress(OSError):
                        p.kill()

        while True:
            try:
                sid, tick, buf = self.q.get(timeout=75)
            except queue.Empty:
                close()
                p = None
                self.latest = None
                continue
            try:
                if p is None:
                    p = subprocess.Popen(
                        [
                            str(self.py),
                            "-I",
                            "-B",
                            "-X",
                            "utf8",
                            str(HOME / "turbo.py"),
                        ],
                        stdin=subprocess.PIPE,
                        stdout=subprocess.PIPE,
                        stderr=subprocess.DEVNULL,
                        creationflags=subprocess.CREATE_NO_WINDOW,
                    )
                    if p.stdout.readline().strip() != b"READY":
                        raise RuntimeError()
                    self.ready = True
                if buf is None:
                    continue
                p.stdin.write(struct.pack("<I", len(buf)) + buf)
                p.stdin.flush()
                self.latest = (sid, tick, json.loads(p.stdout.readline()))
            except (OSError, ValueError, RuntimeError):
                close()
                p = None
                self.latest = None
                time.sleep(15)


turbo = Turbo()

os.chdir(HOME / "model")
vocabulary = load_vocabulary()
rec = so.OnlineRecognizer.from_transducer(
    tokens="tokens.txt",
    encoder="encoder-epoch-99-avg-1.int8.onnx",
    decoder="decoder-epoch-99-avg-1.onnx",
    joiner="joiner-epoch-99-avg-1.int8.onnx",
    num_threads=2,
    decoding_method="modified_beam_search",
    max_active_paths=14,
    modeling_unit="cjkchar+bpe",
    bpe_vocab="bpe.vocab",
    hotwords_file="hotwords.txt" if vocabulary.names else "",
    hotwords_score=1.5,
)


def emit(msg):
    print(msg, flush=True)


class Decoder:
    def __init__(self, send):
        self.sid = object()
        self.window = bytearray()
        self.samples = 0
        if not turbo.ready:
            turbo.offer(self.sid, 0, None)
        self.s = rec.create_stream()
        self.out = StableText(vocabulary, lambda tick: turbo.result(self.sid, tick))
        self.send = send

    def read(self, final):
        result = rec.get_result_all(self.s)
        if (
            not final
            and turbo.ready
            and any(
                t.strip().isascii() and t.strip() and round(v * 25) > self.out.until
                for t, v in zip(result.tokens[-12:], result.timestamps[-12:])
            )
        ):
            turbo.offer(self.sid, round(self.samples / 640), bytes(self.window))
        text = self.out.take(result.tokens, result.timestamps, final)
        if text:
            self.send(text)

    def feed(self, a, final=False):
        self.samples += len(a)
        # Keep at most four seconds for GPU corroboration. CPU mode needs no copy.
        if turbo.enabled:
            self.window.extend(a.astype("<f4", copy=False).tobytes())
            if len(self.window) > 256000:
                del self.window[:-256000]
        self.s.accept_waveform(16000, a)
        if final:
            self.s.accept_waveform(16000, np.zeros(12800, dtype=np.float32))
            self.s.input_finished()
        while rec.is_ready(self.s):
            rec.decode_stream(self.s)
            if not final:
                self.read(False)
        if final:
            self.read(True)


def check():
    """Smoke-test without a hook, microphone, GPU, or injected keystrokes."""
    output = []
    silent = Decoder(output.append)
    silent.feed(np.zeros(32000, dtype=np.float32), True)
    if output:
        raise RuntimeError("Unexpected output for silence")
    print("Silence test passed.")
    if "--samples" not in sys.argv:
        return
    for name in ("0.wav", "1.wav"):
        with wave.open(str(HOME / "samples" / name), "rb") as f:
            if (f.getframerate(), f.getnchannels(), f.getsampwidth()) != (16000, 1, 2):
                raise ValueError("Expected mono 16 kHz PCM16")
            audio = (
                np.frombuffer(f.readframes(f.getnframes()), dtype="<i2").astype(
                    np.float32
                )
                / 32768
            )
        events = []
        decoder = Decoder(events.append)
        for pos in range(0, len(audio), 1280):
            decoder.feed(audio[pos : pos + 1280])
        count = len(events)
        decoder.feed(np.zeros(0, dtype=np.float32), True)
        if count < 2:
            raise RuntimeError(f"No streaming output for {name}")
        print(
            f"{name} OK ({count} partial updates, {sum(map(len, events))} characters)"
        )


def selected():
    # Refresh PortAudio between sessions so USB device changes are visible.
    sd._terminate()
    sd._initialize()
    preference = HOME / "microphone.txt"
    match = (
        preference.read_text(encoding="utf-8-sig").strip().casefold()
        if preference.is_file()
        else ""
    )
    if not match:
        return sd.query_devices(kind="input")
    inputs = [
        d
        for d in sd.query_devices()
        if d["max_input_channels"] and match in d["name"].casefold()
    ]
    if not inputs:
        raise RuntimeError("Preferred microphone not found")
    return inputs[0]


def serve():
    commands = queue.Queue()

    def read():
        for line in sys.stdin:
            commands.put(line.strip())
        commands.put("QUIT")

    threading.Thread(target=read, daemon=True).start()
    turbo.offer(None, 0, None)
    emit("READY")
    while True:
        cmd = commands.get()
        if cmd == "QUIT":
            return
        if cmd != "START":
            continue
        try:
            d = Decoder(
                lambda text: emit("TEXT " + base64.b64encode(text.encode()).decode())
            )
            action = None
            end = time.monotonic() + 300
            dev = selected()
            emit("DEVICE " + str(dev["index"]))
            gain = 18.0
            n = 0
            with sd.InputStream(
                device=dev["index"],
                samplerate=16000,
                channels=1,
                dtype="float32",
                blocksize=1280,
                latency="low",
            ) as mic:
                emit("OPEN")
                while time.monotonic() < end:
                    try:
                        action = commands.get_nowait()
                    except queue.Empty:
                        action = None
                    if action in ("STOP", "CANCEL", "QUIT"):
                        break
                    a, _ = mic.read(1280)
                    x = a[:, 0]
                    peak = float(np.abs(x).max())
                    target = min(24.0, 0.4 / max(peak, 1.0e-6))
                    gain = min(target, gain + 0.12 * (target - gain))
                    n += 1
                    if n % 2 == 0:
                        level = 100 + 40 * np.log10(max(1.0e-6, peak * gain))
                        emit(f"LEVEL {int(max(0, min(100, level)))}")
                    d.feed(np.ascontiguousarray(x * gain, dtype=np.float32))
            if action == "QUIT":
                return
            if action != "CANCEL":
                d.feed(np.zeros(0, dtype=np.float32), True)
            del d
        except (OSError, ValueError, RuntimeError, sd.PortAudioError) as ex:
            emit("ERROR " + type(ex).__name__)
        emit("DONE")


if __name__ == "__main__":
    if "--test" in sys.argv:
        check()
    else:
        serve()
