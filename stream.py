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
from collections import deque
from contextlib import suppress
from pathlib import Path

import numpy as np
import sherpa_onnx as so
import sounddevice as sd

HOME = Path(__file__).resolve().parent
# The tray launches this script with -I, which excludes the script directory.
sys.path.insert(0, str(HOME))
from bilingual import Terms, Writer, english_dominant
from vocabulary import StableText, load_vocabulary


class Turbo:
    """Consult the optional GPU worker without blocking the streaming recognizer."""

    def __init__(self):
        self.q = queue.Queue(1)
        self.latest = None
        self.ready = False
        self.updated = threading.Event()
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

    def offer(self, sid, sample, data, english=False):
        if not self.enabled:
            return
        # Keep only the newest pending window while the GPU is busy.
        with suppress(queue.Empty):
            self.q.get_nowait()
        self.q.put_nowait((sid, sample, data, english))

    def result(self, sid, sample, english, final=False):
        deadline = time.monotonic() + (0.56 if final else 0)
        while self.ready:
            self.updated.clear()
            result = self.latest
            valid = result and result[0] is sid and result[2] == english
            if valid and result[1] == sample:
                return result[3]
            if time.monotonic() >= deadline:
                return result[3] if valid and 0 <= sample - result[1] <= 24000 else ""
            self.updated.wait(max(0, deadline - time.monotonic()))
        return ""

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
                sid, sample, buf, english = self.q.get(timeout=75)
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
                p.stdin.write(struct.pack("<IB", len(buf), int(english)) + buf)
                p.stdin.flush()
                self.latest = (sid, sample, english, json.loads(p.stdout.readline()))
                self.updated.set()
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
    enable_endpoint_detection=True,
    rule1_min_trailing_silence=2.4,
    rule2_min_trailing_silence=0.90,
    rule3_min_utterance_length=305,
    decoding_method="modified_beam_search",
    max_active_paths=14,
    modeling_unit="cjkchar+bpe",
    bpe_vocab="bpe.vocab",
    hotwords_file="hotwords.txt" if vocabulary.names else "",
    hotwords_score=1.5,
)


terms = Terms(vocabulary)
english_rec = so.OnlineRecognizer.from_transducer(
    tokens="english/tokens.txt",
    encoder="english/encoder-epoch-99-avg-1-chunk-16-left-128.int8.onnx",
    decoder="english/decoder-epoch-99-avg-1-chunk-16-left-128.onnx",
    joiner="english/joiner-epoch-99-avg-1-chunk-16-left-128.int8.onnx",
    num_threads=2,
    decoding_method="modified_beam_search",
    max_active_paths=8,
)


def emit(msg):
    print(msg, flush=True)


def advance(engine, stream, samples, final):
    stream.accept_waveform(16000, samples)
    if final:
        stream.accept_waveform(16000, np.zeros(12800, dtype=np.float32))
        stream.input_finished()
    changed = False
    while engine.is_ready(stream):
        engine.decode_stream(stream)
        changed = True
    return changed or final


class Decoder:
    def __init__(self, send, mode="auto"):
        self.mode = mode
        self.send = send
        self.writer = Writer(send, terms)
        self.fast = StableText(vocabulary) if mode == "fast" else None
        self.reset()

    def reset(self):
        self.sid = object()
        self.window = bytearray()
        self.samples = self.last_offer = self.quiet = 0
        self.signal = False
        self.evidence = deque(maxlen=8)
        self.s = rec.create_stream()
        self.en = None if self.fast else english_rec.create_stream()
        self.writer.reset_phrase()
        if not self.fast and not turbo.ready:
            turbo.offer(self.sid, 0, None)

    def feed(self, a, final=False):
        self.samples += len(a)
        # Some English models produce a short phrase even for all-zero PCM.
        # Require an actual varying signal in this phrase before typing anything.
        if not self.signal and len(a):
            self.signal = bool(np.std(a) >= 0.008 and np.max(np.abs(a)) >= 0.025)
        changed = advance(rec, self.s, a, final)
        if self.fast:
            if changed and self.signal:
                result = rec.get_result_all(self.s)
                text = self.fast.take(result.tokens, result.timestamps, final)
                if text:
                    self.send(text)
            return

        advance(english_rec, self.en, a, final)
        # Limit the optional second recognizer to a short, in-memory speech window.
        if turbo.enabled:
            self.window.extend(a.astype("<f4", copy=False).tobytes())
            if len(self.window) > 16000 * 4 * 12:
                del self.window[: -16000 * 4 * 12]
        if len(a):
            self.quiet = self.quiet + len(a) if np.max(np.abs(a)) < 0.055 else 0
        if not changed:
            return
        # An unfamiliar English phrase can look like silence to the bilingual
        # recognizer. Never split while the microphone is still picking up speech.
        endpoint = not final and self.quiet >= 6400 and rec.is_endpoint(self.s)
        if endpoint:
            empty = np.zeros(0, dtype=np.float32)
            advance(rec, self.s, empty, True)
            advance(english_rec, self.en, empty, True)
        if self.signal:
            self.read(final or endpoint)
        if endpoint:
            self.reset()

    def read(self, final):
        bilingual = rec.get_result(self.s)
        english = english_rec.get_result(self.en)
        use_english = (
            self.mode == "en"
            or english_dominant(bilingual)
            or (not bilingual and len(english.split()) >= 3)
        )
        primary = english if use_english else bilingual
        if not primary:
            return
        words = terms.split(primary)
        if use_english and bilingual:
            words = terms.refine(words, bilingual, False)
            # A later beam revision can drop an earlier English phrase. Keep
            # short, recent context for three-way spelling agreement.
            if turbo.ready and (
                not self.evidence or self.evidence[-1] != bilingual[-120:]
            ):
                self.evidence.append(bilingual[-120:])
        if turbo.ready and self.samples >= 4000:
            if final or self.samples - self.last_offer >= 12800:
                turbo.offer(self.sid, self.samples, bytes(self.window), use_english)
                self.last_offer = self.samples
            proposal = turbo.result(self.sid, self.samples, use_english, final)
            if proposal:
                evidence = self.evidence if use_english else ()
                words = terms.refine(words, proposal, not use_english, evidence)
        hold = (5 if use_english else 4) if turbo.ready else 1
        # Keep a possible two-word name together across a delayed second opinion.
        split = len(words) - hold
        if split > 0 and words[split - 1 : split + 1] == ["get", "up"]:
            hold += 1
        self.writer.update(words, final, hold)


def check():
    """Smoke-test without a hook, microphone, GPU, or injected keystrokes."""
    for mode in ("auto", "en", "fast"):
        output = []
        silent = Decoder(output.append, mode)
        silent.feed(np.zeros(32000, dtype=np.float32), True)
        if output:
            raise RuntimeError(f"Unexpected output for silence in {mode}")
    print("Silence tests passed for all three modes.")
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


def listen(commands, mode):
    decoder = Decoder(
        lambda text: emit("TEXT " + base64.b64encode(text.encode()).decode()), mode
    )
    dev = selected()
    emit("DEVICE " + str(dev["index"]))
    frames = queue.Queue(40)
    lost = threading.Event()
    gain = 18.0
    seq = 0

    def receive(data, count, timing, status):
        # PortAudio must keep draining the mic while a phrase is being finalized.
        if status.input_overflow:
            lost.set()
        try:
            frames.put_nowait(data[:, 0].copy())
        except queue.Full:
            lost.set()

    def process(x):
        nonlocal gain, seq
        peak = float(np.abs(x).max())
        target = min(24.0, 0.4 / max(peak, 1.0e-6))
        gain = min(target, gain + 0.12 * (target - gain))
        seq += 1
        if seq % 2 == 0:
            level = 100 + 40 * np.log10(max(1.0e-6, peak * gain))
            emit(f"LEVEL {int(max(0, min(100, level)))}")
        decoder.feed(np.ascontiguousarray(x * gain, dtype=np.float32))

    with sd.InputStream(
        device=dev["index"],
        samplerate=16000,
        channels=1,
        dtype="float32",
        blocksize=1280,
        latency="low",
        callback=receive,
    ) as mic:
        emit("OPEN")
        end = time.monotonic() + 300
        while time.monotonic() < end:
            try:
                action = commands.get_nowait()
            except queue.Empty:
                action = None
            if action in ("CANCEL", "QUIT"):
                return action
            if action == "STOP":
                break
            if lost.is_set() or not mic.active:
                raise RuntimeError("Audio input interrupted")
            try:
                block = frames.get(timeout=0.12)
            except queue.Empty:
                continue
            process(block)
    if lost.is_set():
        raise RuntimeError("Audio input overflow")
    while not frames.empty():
        process(frames.get_nowait())
    decoder.feed(np.zeros(0, dtype=np.float32), True)
    return "STOP"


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
        if cmd not in ("START", "START auto", "START en", "START fast"):
            continue
        try:
            if listen(commands, cmd.partition(" ")[2] or "auto") == "QUIT":
                return
        except (OSError, ValueError, RuntimeError, sd.PortAudioError) as ex:
            emit("ERROR " + type(ex).__name__)
        emit("DONE")


if __name__ == "__main__":
    if "--test" in sys.argv:
        check()
    else:
        serve()
