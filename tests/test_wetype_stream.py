"""Exercise only fake transcripts. No app, microphone or network access."""
import threading
import unittest
from types import SimpleNamespace

from wetype_stream import Dictation, Inline, Revised, clean


class WeTypeTests(unittest.TestCase):
    def setUp(self):
        self.out = []
        self.writer = Inline(self.out.append)

    def say(self, text, count=5):
        for _ in range(count):
            self.writer.update(text)

    def test_additions(self):
        self.say("天气", 1)
        self.assertFalse(self.out)
        self.say("天气预报")
        self.assertEqual("".join(self.out), "天气预报")
        self.say("天气预报")
        self.writer.update("天气预报很准确", final=True)
        self.assertEqual("".join(self.out), "天气预报很准确")

    def test_controls_never_typed(self):
        self.writer.update("  测试\r\n\t\x1b\b\u2028继续\x00  ", final=True)
        self.assertTrue(all(c.isprintable() for c in "".join(self.out)))
        self.assertEqual(clean(" \r\n\t\x1b"), "")

    def test_no_retyping_after_punctuation_revision(self):
        self.say("这是第一种第二种")
        self.say("这是第一种，第二种办法")
        self.assertEqual("".join(self.out), "这是第一种第二种办法")

    def test_rewrite_in_tail_does_not_duplicate(self):
        self.say("今天是星期二")
        self.say("今天是星期2 the", 1)
        self.say("今天是星期二，The day")
        self.writer.update("今天是星期二，The day after tomorrow", final=True)
        self.assertEqual("".join(self.out), "今天是星期二，The day after tomorrow")

    def test_unrelated_final_is_not_sent(self):
        self.say("昨天晴空万里")
        with self.assertRaises(Revised):
            self.writer.update("完全不同的内容", final=True)
        self.assertEqual("".join(self.out), "昨天晴空万里")

    def test_raw_only(self):
        class Fake:
            def __init__(self):
                self._error = None
                self._sender = SimpleNamespace(is_alive=lambda: False)
                self.commit_evt = threading.Event()
                self.polished = "这是改写过的版本"
                self.text = "嗯那个就这样"

            def new_session(self, on_text):
                self.on_text = on_text
                return self

            def start(self):
                self.on_text("嗯")

            def push(self, data):
                pass

            def request_release(self):
                assert self.commit_evt.is_set()

            def cancel(self):
                pass

            def close(self):
                pass

        engine = Fake()
        session = Dictation(engine, self.out.append)
        try:
            session.finish(lambda: False)
            self.assertEqual(self.out, [engine.text])
        finally:
            session.close()
        self.out.clear()
        cancelled = Dictation(Fake(), self.out.append)
        try:
            cancelled.finish(lambda: True)
            self.assertFalse(self.out)
        finally:
            cancelled.close()
