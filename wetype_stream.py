"""Raw WeType dictation to XQC's existing text pipe. No IME, clipboard or UI."""

import base64
import hashlib
import os
import queue
import sys
import threading
import time
from collections import deque
from difflib import SequenceMatcher
from pathlib import Path

HOME = Path(__file__).resolve().parent
CLIENT = Path(os.environ.get("LOCALAPPDATA", "")) / "XQC-ANYTHING" / "wetype-client"
# Locally provisioned client from yc-2018/DoubaoVoiceIME at 3f937af7.
# The Opus library comes from the user's existing Windows PyAV installation.
FILES = {
    "api_common.py": "1a4c41376deca1aed26624fc597fd6c7521c282234f39a97fb34b36e4a3ec578",
    "api_wetype.py": "5d073a45c34bb1f13e18d0a23642cf21f2cbdae10c8cc11ac1850d231f28ee93",
    "opus.dll": "fd93589beb88f4dfcd0e011d5bb9c9955d0cd8ff234f11f12e7d84b4ab5f7a0e",
}


def provider():
    for name, digest in FILES.items():
        if hashlib.sha256((CLIENT / name).read_bytes()).hexdigest() != digest:
            raise RuntimeError("Unexpected WeType client version")
    sys.path.insert(0, str(CLIENT))
    import api_common
    import api_wetype

    if api_wetype.HOST != "wetype.weixin.qq.com":
        raise RuntimeError("Unexpected speech endpoint")
    api_common.logger = None
    return api_wetype.WeChatEngine()


class Revised(Exception):
    """A server rewrite could not safely be aligned to already typed words."""


def clean(text):
    # A transcript must never carry Enter, Tab, Escape or terminal controls.
    return "".join(
        " " if c.isspace() else c
        for c in text
        if c.isspace() or (c.isprintable() and ord(c) <= 0xFFFF)
    ).strip()


def common_length(a, b):
    for i, (x, y) in enumerate(zip(a, b)):
        if x != y:
            return i
    return min(len(a), len(b))


class Inline:
    """Emit stable additions, never delete text already in the destination."""

    def __init__(self, send):
        self.send = send
        self.accepted = ""
        self.recent = deque(maxlen=3)
        self.same = 0

    def boundary(self, text):
        old = self.accepted
        if text.startswith(old):
            return len(old)
        # Align around punctuation, case and number changes in recent words.
        # Do not re-insert the old prefix or issue Backspace on any window.
        a, b = old.casefold(), text.casefold()
        if len(a) != len(old) or len(b) != len(text):
            a, b = old, text
        limit = min(len(b), len(a) + 40)
        start = max(0, len(a) - 90)
        if start and a[:start] != b[:start]:
            start = 0
        if b.startswith(a):
            return len(old)
        matcher = SequenceMatcher(None, a[start:], b[start:limit], autojunk=False)
        for x, y, count in reversed(matcher.get_matching_blocks()):
            if not count:
                continue
            tail = len(a) - (start + x + count)
            if tail == 0 and (count >= 2 or abs(x - y) <= 2):
                return start + y + count
            if tail <= 2 and count >= 2 and abs(y - x) <= 5:
                return start + y + count + tail
            break
        return None

    def update(self, result, final=False):
        text = clean(result)
        if not text:
            if final and self.accepted:
                raise Revised()
            return
        self.same = self.same + 1 if self.recent and text == self.recent[-1] else 1
        self.recent.append(text)
        end = len(text)
        if not final:
            if len(self.recent) < 3:
                return
            end = min(common_length(text, prev) for prev in self.recent)
            if self.same < 5 and end == len(text):
                # Avoid committing unfinished English words and sentence punctuation.
                while end and (text[end-1].isascii() or text[end-1] in "，。？！、；："):
                    if text[end-1] == " ":
                        break
                    end -= 1
            while end and text[end-1].isspace():
                end -= 1
        position = self.boundary(text)
        if position is None or position > len(text):
            if final:
                raise Revised()
            return
        if end > position:
            self.send(text[position:end])
            self.accepted = text[:end]


class Dictation:
    """Keep network startup off the capture loop, including short utterances."""

    def __init__(self, engine, send):
        self.writer = Inline(send)
        self.updates = queue.SimpleQueue()
        self.session = engine.new_session(on_text=self.updates.put)
        # This client's commit flag skips polling for optional text rewriting.
        # Only read the raw transcript. Its finish() substitutes edited text.
        self.session.commit_evt.set()
        self.deadline = time.monotonic() + 8
        self.connected = threading.Event()
        self.failed = False
        self.pending = bytearray()
        self.thread = threading.Thread(target=self.connect, daemon=True)
        self.thread.start()

    def connect(self):
        try:
            self.session.start()
        except Exception:
            self.failed = True
        finally:
            self.connected.set()

    def pump(self):
        if self.failed or self.session._error is not None:
            raise ConnectionError()
        while not self.updates.empty():
            self.writer.update(self.updates.get_nowait())

    def push(self, data):
        if not self.connected.is_set():
            if time.monotonic() > self.deadline:
                raise TimeoutError()
            self.pending.extend(data)
            return
        self.pump()
        if self.pending:
            self.session.push(self.pending)
            self.pending.clear()
        self.session.push(data)

    def finish(self, cancelled):
        deadline = time.monotonic() + 7
        while not self.connected.wait(0.04):
            if cancelled():
                return
            if time.monotonic() > deadline:
                raise TimeoutError()
        if cancelled():
            return
        self.push(bytes(3200))
        self.session.request_release()
        while self.session._sender.is_alive():
            if cancelled():
                return
            if time.monotonic() > deadline:
                raise TimeoutError()
            self.session._sender.join(0.04)
            self.pump()
        self.pump()
        if not cancelled():
            self.writer.update(self.session.text, final=True)

    def close(self):
        self.pending.clear()

        def release():
            self.connected.wait()
            self.session.cancel()
            self.session.close()

        # Do not block a new session on DNS, TLS or a slow server disconnect.
        threading.Thread(target=release, daemon=True).start()


def emit(msg):
    print(msg, flush=True)


def send_text(text):
    emit("TEXT " + base64.b64encode(text.encode("utf-8")).decode("ascii"))


def microphone(sd):
    sd._terminate()
    sd._initialize()
    path = HOME / "microphone.txt"
    name = path.read_text(encoding="utf-8-sig").strip().casefold() if path.exists() else ""
    if not name:
        return sd.query_devices(kind="input")
    for d in sd.query_devices():
        if d["max_input_channels"] and name in d["name"].casefold():
            return d
    raise OSError("Preferred microphone not available")


def listen(engine, stop, cancel):
    import numpy as np
    import sounddevice as sd

    dev = microphone(sd)
    frames = queue.Queue(40)
    lost = threading.Event()
    session = None

    def receive(data, count, timing, status):
        if status.input_overflow:
            lost.set()
        if cancel.is_set() or stop.is_set():
            return
        try:
            frames.put_nowait(data[:, 0].copy())
        except queue.Full:
            lost.set()

    try:
        with sd.InputStream(
            device=dev["index"], samplerate=16000, channels=1, dtype="float32",
            blocksize=1280, latency="low", callback=receive,
        ) as mic:
            emit("OPEN")
            if cancel.is_set():
                return
            session = Dictation(engine, send_text)
            until = time.monotonic() + 300
            gain = 12.0
            while time.monotonic() < until:
                if cancel.is_set():
                    return
                if lost.is_set() or not mic.active:
                    raise OSError("Interrupted audio")
                try:
                    block = frames.get(timeout=0.08)
                except queue.Empty:
                    if stop.is_set():
                        break
                    session.pump()
                    continue
                if cancel.is_set():
                    return
                peak = float(np.abs(block).max())
                target = min(24.0, 0.45 / max(peak, 1e-6))
                gain = min(target, gain + 0.10 * (target - gain))
                level = 100 + 40 * np.log10(max(1e-6, peak * gain))
                emit(f"LEVEL {int(max(0, min(100, level)))}")
                session.push(np.clip(block * gain * 32767, -32768, 32767).astype("<i2").tobytes())
                if stop.is_set() and frames.empty():
                    break
        if lost.is_set():
            raise OSError("Interrupted audio")
        if not cancel.is_set():
            session.finish(cancel.is_set)
    finally:
        if session is not None:
            session.close()


def serve():
    import numpy
    import sounddevice

    engine = provider()
    commands = queue.SimpleQueue()

    def read():
        stop = cancel = None
        for line in sys.stdin:
            cmd = line.strip()
            if cmd == "QUIT":
                break
            if cmd == "START wetype":
                stop, cancel = threading.Event(), threading.Event()
                commands.put((stop, cancel))
            elif cmd == "STOP" and stop is not None:
                stop.set()
            elif cmd == "CANCEL" and cancel is not None:
                cancel.set()
        if cancel is not None:
            cancel.set()
        commands.put(None)

    threading.Thread(target=read, daemon=True).start()
    emit("READY")
    while True:
        command = commands.get()
        if command is None:
            return
        try:
            listen(engine, *command)
        except Revised:
            emit("ERROR revised")
        except (ConnectionError, TimeoutError):
            emit("ERROR network")
        except Exception:
            emit("ERROR capture")
        emit("DONE")


if __name__ == "__main__":
    serve()
