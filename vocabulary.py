"""Hotword biasing and stable, append-only output for mixed Chinese and English."""

import difflib
import math
from pathlib import Path

ROOT = Path(__file__).resolve().parent


def load_vocabulary(root=ROOT):
    source = root / "hotwords.txt"
    if not source.exists():
        source = root / "hotwords.example.txt"
    model = root / "model"
    tokens = {
        row.split()[0]
        for row in (model / "tokens.txt").read_text(encoding="utf-8").splitlines()
        if row.strip()
    }
    names = {}
    lines = []
    for number, line in enumerate(
        source.read_text(encoding="utf-8-sig").splitlines(), 1
    ):
        row = line.split("#", 1)[0].split()
        if not row:
            continue
        try:
            label, weight, *aliases = row
            score = float(weight)
            if not math.isfinite(score) or score <= 0:
                raise ValueError("Use a positive score")
            label = label.replace("_", " ")
            if not any(c.isdigit() for c in label):
                aliases.insert(0, label)
            if not aliases:
                raise ValueError("Labels with digits need a spoken alias")
            for alias in aliases:
                key = " ".join(alias.upper().replace("_", " ").split())
                if not key or any(c not in tokens and c != " " for c in key):
                    raise ValueError(
                        "Unsupported spelling, use Chinese or English letters"
                    )
                if key in names:
                    if names[key] != label:
                        raise ValueError("Two labels have the same spoken form")
                    continue
                names[key] = label
                lines.append(f"{key} :{score}")
        except ValueError as error:
            raise ValueError(f"{source.name} line {number}: {error}") from error
    # The decoder opens this generated file from the model directory.
    (model / "hotwords.txt").write_text(
        "".join(s + "\n" for s in lines), encoding="utf-8"
    )
    return Vocabulary(names)


class Vocabulary:
    def __init__(self, names):
        self.names = names
        self.multi = {tuple(key.split()): key for key in names if " " in key}
        self.prefix = {key[:i] for key in self.multi for i in range(1, len(key))}
        self.width = max(map(len, self.multi), default=1)

    def combine(self, parts):
        """Match the longest known name, keeping its final acoustic timestamp."""
        out = []
        i = 0
        while i < len(parts):
            for size in range(min(self.width, len(parts) - i), 1, -1):
                key = tuple(x[0].strip() for x in parts[i : i + size])
                if key in self.multi:
                    space = " " if parts[i][0].startswith(" ") else ""
                    out.append((space + self.multi[key], parts[i + size - 1][1]))
                    i += size
                    break
            else:
                out.append(parts[i])
                i += 1
        return out

    def agreed(self, raw, words):
        if raw in self.names:
            return self.names[raw]
        if not raw.isascii() or len(raw) < 4 or not words:
            return raw
        # Whisper may corroborate a spelling in the vocabulary. It cannot insert
        # a free-form hypothesis, or change text already sent to the window.
        options = set(words[-2:]) | {" ".join(words[-2:])}
        if raw in options:
            return raw
        close = {"CODECS": "CODEX", "GITUP": "GITHUB"}
        matches = {
            self.names[s]
            for s in options
            if s in self.names
            and len(s) >= 4
            and (
                close.get(raw) == s
                or difflib.SequenceMatcher(None, raw, s).ratio() >= 0.81
            )
        }
        return matches.pop() if len(matches) == 1 else raw


class StableText:
    """Commit a common prefix, withholding incomplete English words briefly."""

    def __init__(self, vocabulary, second_opinion=None):
        self.vocab = vocabulary
        self.second_opinion = second_opinion
        self.until = -1
        self.started = False
        self.previous = []
        self.same = 0

    def take(self, tokens, times, final=False):
        if len(times) != len(tokens):
            times = [i * 0.04 for i in range(len(tokens))]
        parts = []
        for word, t in zip(tokens, times):
            tick = round(t * 25)
            if tick <= self.until:
                continue
            word = word.replace("▁", " ")
            if not word:
                continue
            if (
                parts
                and word.isascii()
                and not word.startswith(" ")
                and parts[-1][0].isascii()
            ):
                parts[-1] = (parts[-1][0] + word, tick)
            else:
                parts.append((word, tick))
        items = self.vocab.combine(parts)
        self.same = (
            self.same + 1
            if items and self.previous and items[-1] == self.previous[-1]
            else 1
        )
        n = len(items)
        if not final:
            n = 0
            for x, y in zip(items, self.previous):
                if x != y:
                    break
                n += 1
            if items and self.same < 4:
                if items[-1][0].isascii():
                    n = min(n, len(items) - 1)
                for size in range(1, min(self.vocab.width, len(items)) + 1):
                    if tuple(x[0].strip() for x in items[-size:]) in self.vocab.prefix:
                        n = min(n, len(items) - size)
        result = ""
        for word, t in items[:n]:
            words = self.second_opinion(t) if self.second_opinion else ()
            result += (" " if word.startswith(" ") else "") + self.vocab.agreed(
                word.strip(), words
            )
            self.until = t
        self.previous = items[n:]
        if not self.started:
            result = result.lstrip()
        if result:
            self.started = True
        return result
