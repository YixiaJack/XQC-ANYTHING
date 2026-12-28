"""Regression checks for output that will be typed directly into a window."""

import tempfile
import unittest
from pathlib import Path

from vocabulary import StableText, Vocabulary, load_vocabulary


class StreamingTests(unittest.TestCase):
    def setUp(self):
        self.vocab = Vocabulary({"GIT HUB": "GitHub", "GITHUB": "GitHub"})
        self.out = StableText(self.vocab)

    def test_revised_prefix_and_no_duplicate_text(self):
        self.assertEqual(self.out.take(["你", "早"], [0, 0.2]), "")
        self.assertEqual(self.out.take(["你", "好"], [0, 0.2]), "你")
        self.assertEqual(self.out.take(["你", "好"], [0, 0.2]), "好")
        self.assertEqual(self.out.take(["你", "好"], [0, 0.2], final=True), "")

    def test_wait_for_a_complete_name(self):
        for _ in range(2):
            self.assertEqual(self.out.take(["▁GIT"], [0]), "")
        tokens = ["▁GIT", "▁HU", "B"]
        times = [0, 0.2, 0.24]
        self.assertEqual(self.out.take(tokens, times), "")
        self.assertEqual(self.out.take(tokens, times, final=True), "GitHub")

    def test_english_finalizes_without_stop_after_four_updates(self):
        for _ in range(3):
            self.assertEqual(self.out.take(["▁HELLO"], [0]), "")
        self.assertEqual(self.out.take(["▁HELLO"], [0]), "HELLO")

    def test_gpu_is_limited_to_known_spellings(self):
        self.assertEqual(self.vocab.agreed("GITUP", ["GITHUB"]), "GitHub")
        self.assertEqual(self.vocab.agreed("GITUP", ["OTHER"]), "GITUP")
        self.assertEqual(self.vocab.agreed("GITUP", ["GITUP", "GITHUB"]), "GITUP")
        self.assertEqual(self.vocab.agreed("你好", ["GITHUB"]), "你好")

    def test_no_phrases_or_timestamps(self):
        out = StableText(Vocabulary({}))
        self.assertEqual(out.take(["中", "▁TEST"], [], final=True), "中 TEST")


class VocabularyTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        model = self.root / "model"
        model.mkdir()
        (model / "tokens.txt").write_text("A 1\nB 2\nC 3\n", encoding="utf8")

    def test_override_does_not_overwrite_the_source(self):
        (self.root / "hotwords.example.txt").write_text("AB 1.5\n", encoding="utf8")
        self.assertEqual(load_vocabulary(self.root).names, {"AB": "AB"})
        source = self.root / "hotwords.txt"
        source.write_text("Ab 2 A_B # alias\n", encoding="utf8")
        self.assertEqual(load_vocabulary(self.root).names, {"AB": "Ab", "A B": "Ab"})
        self.assertEqual(source.read_text(encoding="utf8"), "Ab 2 A_B # alias\n")
        source.write_text("# disabled\n", encoding="utf8")
        self.assertFalse(load_vocabulary(self.root).names)

    def test_invalid_line_reports_position(self):
        for row in ("AB nan", "AB -1", "AB", "AD 1", "AB 1\nC 1 AB"):
            with self.subTest(row=row):
                (self.root / "hotwords.txt").write_text(row, encoding="utf8")
                with self.assertRaisesRegex(ValueError, "hotwords.txt line"):
                    load_vocabulary(self.root)


if __name__ == "__main__":
    unittest.main()
