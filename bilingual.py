"""Word-level routing and append-only dictation, with no audio or device dependencies."""

import difflib
import re

CHINESE = re.compile(r"[\u3400-\u9fff]")
WORDS = re.compile(r"[a-zA-Z0-9]+(?:['’][a-zA-Z0-9]+)*|[\u3400-\u9fff]")


def english_dominant(text):
    """Keep a Chinese phrase containing a product name on the bilingual decoder."""
    chars = len(CHINESE.findall(text))
    english = len(re.findall(r"[A-Za-z]+", text))
    return english > 0 and (chars == 0 or (chars <= 2 and english >= 6 * chars))


def identity(word):
    return "".join(WORDS.findall(word)).upper().replace("’", "'")


def common(left, right):
    for index, (a, b) in enumerate(zip(left, right)):
        if a != b:
            return index
    return min(len(left), len(right))


class Terms:
    def __init__(self, vocabulary):
        self.vocabulary = vocabulary
        self.known = set(vocabulary.names.values())

    def split(self, raw):
        tokens = [
            (w.upper().replace("’", "'"), i) for i, w in enumerate(WORDS.findall(raw))
        ]
        parts = self.vocabulary.combine(tokens)
        return [self.vocabulary.names.get(k, k.lower()) for k, _ in parts]

    def refine(self, original, proposal, mixed, corroboration=()):
        """Use word alignment for names and independently corroborated corrections.

        In particular, hearing 'get up' does not imply the speaker said 'GitHub'.
        A distinct name must have positive evidence from a second recognizer.
        """
        if not original or not proposal:
            return original
        if len(original) > 64:
            return original[:-64] + self.refine(
                original[-64:], proposal[-320:], mixed, corroboration
            )
        candidate = self.split(proposal)
        left = [identity(w) for w in original]
        right = [identity(w) for w in candidate]
        independent = set()
        for phrase in corroboration:
            normalized = [identity(w) for w in self.split(phrase)]
            independent.update(zip(normalized, normalized[1:], normalized[2:]))
        diff = difflib.SequenceMatcher(None, left, right, autojunk=False)
        result = list(original)
        for op, i, j, a, b in reversed(diff.get_opcodes()):
            if op not in ("replace", "insert") or j - i > 9 or b - a > 4:
                continue
            names = [w for w in candidate[a:b] if w in self.known and w.isascii()]
            if len(names) != 1:
                # For ordinary English require agreement on a word and its neighbors.
                if (
                    not mixed
                    and independent
                    and op == "replace"
                    and b - a == 1
                    and j - i <= 2
                    and a > 0
                    and b < len(right)
                    and i > 0
                    and j < len(left)
                    and left[i - 1] == right[a - 1]
                    and left[j] == right[b]
                    and right[a].isalpha()
                    and tuple(right[a - 1 : b + 1]) in independent
                ):
                    result[i:j] = candidate[a:b]
                continue
            name = names[0]
            key = identity(name)
            spoken = "".join(left[i:j])
            if spoken == "GETUP" and key == "GITHUB" and not mixed:
                nearby = set(left[max(0, i - 8) : j + 8])
                if not nearby.intersection(
                    {
                        "PUSH",
                        "UPLOAD",
                        "PUBLISH",
                        "PROJECT",
                        "BRANCH",
                        "ACCOUNT",
                        "CODE",
                        "REPOSITORY",
                        "REPO",
                        "CLONE",
                        "PULL",
                        "ISSUE",
                        "COMMIT",
                        "DESKTOP",
                    }
                ):
                    continue
            similarity = difflib.SequenceMatcher(None, spoken, key).ratio()
            # Require a close spelling or matching context around a mixed name.
            near = similarity >= 0.64 or (spoken, key) in {
                ("GETUP", "GITHUB"),
                ("GITUP", "GITHUB"),
                ("CODECS", "CODEX"),
            }
            before = i > 0 and a > 0 and left[i - 1] == right[a - 1]
            after = j < len(left) and b < len(right) and left[j] == right[b]
            anchored = mixed and (
                (before and after)
                or (i >= 2 and a >= 2 and left[i - 2 : i] == right[a - 2 : a])
                or (
                    len(left) - j >= 2
                    and len(right) - b >= 2
                    and left[j : j + 2] == right[b : b + 2]
                )
            )
            if not near and not anchored:
                continue
            if op == "insert" and not (anchored and before and after):
                continue
            if not near and any(w in self.known for w in original[i:j]):
                continue
            # A short context window sometimes omits a Chinese tail entirely.
            # Correct the Latin run only and leave adjacent Chinese intact.
            if mixed and CHINESE.search(spoken):
                latin = [k for k in range(i, j) if original[k].isascii()]
                if latin and latin[-1] - latin[0] + 1 == len(latin):
                    i, j = latin[0], latin[-1] + 1
                elif len(CHINESE.findall(spoken)) > 2:
                    continue
            elif not mixed and CHINESE.search(spoken):
                continue
            result[i:j] = [name]
        return result


class Writer:
    """Commit stable words once. A revision cannot erase earlier keystrokes."""

    def __init__(self, send, terms):
        self.send = send
        self.terms = terms
        self.last = ""
        self.reset_phrase()

    def reset_phrase(self):
        self.previous = []
        self.committed = []

    def update(self, words, final=False, hold=1):
        if not words:
            return
        count = (
            len(words)
            if final
            else max(0, min(common(self.previous, words), len(words) - hold))
        )
        self.previous = words
        start = len(self.committed)
        # Re-anchor revisions to the last shared word. Never resend a sentence.
        if start and words[:start] != self.committed:
            matches = difflib.SequenceMatcher(
                None, self.committed, words, autojunk=False
            ).get_matching_blocks()
            real = [m for m in matches if m.size]
            if real:
                m = real[-1]
                start = m.b + len(self.committed) - m.a
            if not final and len(words) < len(self.committed):
                return
        if count <= start:
            return
        chunk = ""
        for word in words[start:count]:
            if word.isascii():
                if self.last:
                    chunk += " "
                if word == "i":
                    word = "I"
                elif not self.last and word not in self.terms.known and word:
                    word = word[:1].upper() + word[1:]
            elif self.last and self.last.isascii():
                chunk += " "
            chunk += word
            self.last = word
        self.committed = words[:count]
        if chunk:
            self.send(chunk)
