import unittest

from bilingual import Terms, Writer, english_dominant
from vocabulary import Vocabulary


class BilingualTests(unittest.TestCase):
    def setUp(self):
        self.terms = Terms(
            Vocabulary(
                {
                    "GITHUB": "GitHub",
                    "GIT HUB": "GitHub",
                    "OPENAI": "OpenAI",
                    "VS CODE": "VS Code",
                    "CODEX": "Codex",
                }
            )
        )

    def test_route_by_speech(self):
        self.assertTrue(english_dominant("PLEASE COMMIT THE CHANGES"))
        self.assertFalse(english_dominant("请打开 GitHub"))
        self.assertFalse(english_dominant("昨天是 MONDAY TODAY IS 礼拜二"))
        self.assertFalse(english_dominant(""))

    def test_mixed_term_confirmation(self):
        original = self.terms.split("请把项目发到 GET UP 上")
        fixed = self.terms.refine(original, "请把项目发到 GitHub 上", True)
        self.assertEqual(fixed, self.terms.split("请把项目发到 GitHub 上"))
        self.assertEqual(self.terms.refine(original, "", True), original)

    def test_normal_get_up_is_not_a_brand(self):
        original = self.terms.split("I need to get up early")
        self.assertEqual(
            self.terms.refine(original, "I need to GitHub early", False), original
        )
        upload = self.terms.split("upload my project to get up")
        self.assertEqual(
            self.terms.refine(upload, "upload my project to GitHub", False)[-1],
            "GitHub",
        )

    def test_unknown_hypotheses_never_replace_a_sentence(self):
        original = self.terms.split("这是测试")
        self.assertEqual(
            self.terms.refine(original, "totally unrelated words", True), original
        )
        self.assertEqual(self.terms.refine([], "GitHub", True), [])
        self.assertEqual(self.terms.refine(original, "GitHub", True), original)

    def test_short_window_does_not_drop_chinese_tail(self):
        original = self.terms.split("我们说 OPEN 什么意思啊")
        result = self.terms.refine(original, "我们说 OpenAI", True)
        self.assertEqual(result, self.terms.split("我们说 OpenAI 什么意思啊"))
        self.assertEqual(
            self.terms.refine(
                self.terms.split("我们说 OPEN 什么"), "我们说 OpenAI", True
            ),
            self.terms.split("我们说 OpenAI 什么"),
        )

    def test_agreement_on_ordinary_english(self):
        original = self.terms.split("please a blow this project")
        proposed = "please upload this project"
        self.assertEqual(self.terms.refine(original, proposed, False), original)
        self.assertEqual(
            self.terms.refine(original, proposed, False, [proposed]),
            self.terms.split(proposed),
        )

    def test_stable_and_spaced(self):
        output = []
        writer = Writer(output.append, self.terms)
        for partial in (
            "请打开",
            "请打开 GIT",
            "请打开 GIT HUB",
            "请打开 GIT HUB 页面",
        ):
            writer.update(self.terms.split(partial))
        for _ in range(2):
            writer.update(self.terms.split("请打开 GIT HUB 页面"), final=True)
        writer.reset_phrase()
        writer.update(self.terms.split("NOW OPEN VS CODE"), final=True)
        self.assertEqual("".join(output), "请打开 GitHub 页面 now open VS Code")

    def test_no_backtracking(self):
        output = []
        writer = Writer(output.append, self.terms)
        writer.update(["one", "two"], final=True)
        writer.update(["one", "too", "three"], final=True)
        self.assertEqual("".join(output), "One two three")


if __name__ == "__main__":
    unittest.main()
