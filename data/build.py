"""Check the raw conversations and write the training set.

    python data/build.py

Reads data/raw/*.jsonl and writes data/corpus.json with two lists, "train" and "val".
A conversation is a list of strings that alternates user and character lines.
Stops if a question from questions.json, which train/eval.py asks, is among the user lines.
"""
import collections, glob, json, random, re, sys
from pathlib import Path

HERE = Path(__file__).parent
MAX_USER, MAX_REPLY, MAX_EXCHANGES = 70, 110, 6
ALLOWED = set(chr(c) for c in range(32, 127))
# The character speaks in the first person; these are third-person slips.
THIRD_PERSON = re.compile(r"\bHuci (says|likes|purrs|thinks|loves|wants|feels)\b")
# Stock phrases a reply may use, but not this often across the whole set.
STOCK = [(re.compile(p, re.I), limit) for p, limit in ((r"is a cat's best", 60), (r"\bis the best\b", 60), (r"\bis a (good|fine)\b", 60),
                                                        (r"\bdo you have a\b", 60), (r"\bmrrp\b", 500))]
QUESTION = re.compile(r"^(who|what|when|where|why|how|do|does|did|are|is|can|could|will|would|should|have|has)\b", re.I)


def clean(text):
    for a, b in (("\u2019", "'"), ("\u2018", "'"), ("\u201c", '"'), ("\u201d", '"'), ("\u2014", ", "), ("\u2013", "-"), ("\u2026", "...")):
        text = text.replace(a, b)
    return re.sub(r"\s+", " ", text).strip()


def plain(text):
    """A line without case, spaces and punctuation, to compare lines by."""
    return re.sub(r"[^a-z0-9]", "", text.lower())


def leaked(dialogues):
    """The user lines of questions.json that are in these conversations too."""
    questions = json.load(open(HERE / "questions.json", encoding="utf-8"))
    asked = questions["name"] + questions["general"] + [t for c in questions["recall"] for t in c["turns"][0::2]]
    known = {plain(t) for d in dialogues for t in d[0::2]}
    return [t for t in asked if plain(t) in known]


def load():
    kept, dropped, seen, stock = [], collections.Counter(), set(), collections.Counter()
    for path in sorted(glob.glob(str(HERE / "raw" / "*.jsonl"))):
        for line in open(path, encoding="utf-8"):
            if not line.strip():
                continue
            try:
                turns = [clean(t) for t in json.loads(line)]
            except (ValueError, TypeError, AttributeError):
                dropped["not JSON"] += 1
                continue
            users, replies = turns[0::2], turns[1::2]
            if len(turns) % 2 or not 1 <= len(replies) <= MAX_EXCHANGES or not all(t and set(t) <= ALLOWED for t in turns):
                dropped["shape or characters"] += 1
            elif any(len(t) > MAX_USER for t in users) or any(len(t) > MAX_REPLY for t in replies):
                dropped["too long"] += 1
            elif "|".join(turns).lower() in seen:
                dropped["duplicate"] += 1
            elif any(THIRD_PERSON.search(t) for t in replies):
                dropped["third person"] += 1
            elif any(replies[i].lower().startswith(users[i].lower().split()[0].strip("?!.,") + "!") for i in range(len(replies)) if users[i].split()):
                dropped["echoes the user's word"] += 1
            else:
                hits = [i for i, (p, _) in enumerate(STOCK) if any(p.search(t) for t in replies)]
                if any(stock[i] >= STOCK[i][1] for i in hits):
                    dropped["stock phrase over its limit"] += 1
                    continue
                stock.update(hits)
                seen.add("|".join(turns).lower())
                kept.append(turns)
    return kept, dropped


def vary(text, rng):
    """A user line as someone else might have typed it: properly, shouting, or sloppier."""
    roll = rng.random()
    if roll < 0.45:  # typed properly
        text = text[0].upper() + text[1:]
        if text[-1] not in ".!?":
            text += "?" if QUESTION.match(text) else "."
    elif roll < 0.5:
        text = text.upper()
    elif roll < 0.7:
        text = text.replace("'", "")
    elif roll < 0.85 and len(text) > 5:
        i = rng.randrange(1, len(text) - 2)
        if text[i].isalpha() and text[i + 1].isalpha():
            text = text[:i] + text[i + 1] + text[i] + text[i + 2:]
    elif len(text) > 3:
        i = rng.randrange(1, len(text))
        if text[i - 1].isalpha():
            text = text[:i] + text[i - 1] + text[i:]
    return text[:MAX_USER]


def main():
    rng = random.Random(7)
    dialogues, dropped = load()
    # Held out by opening line, so no opening is in both sets.
    openers = sorted({d[0].lower().strip("?!. ") for d in dialogues})
    rng.shuffle(openers)
    held = set(openers[:max(60, len(openers) // 25)])
    val = [d for d in dialogues if d[0].lower().strip("?!. ") in held]
    train = [d for d in dialogues if d[0].lower().strip("?!. ") not in held]
    varied = [[vary(t, rng) if i % 2 == 0 else t for i, t in enumerate(d)] for d in train]
    changed = sum(a != b for a, b in zip(train, varied))
    out = train + [b for a, b in zip(train, varied) if a != b]
    leaks = leaked(out + val)
    if leaks:
        sys.exit("questions.json asks what the conversations contain, so train/eval.py would test memory: " + " | ".join(leaks))
    rng.shuffle(out)
    json.dump({"train": out, "val": val}, open(HERE / "corpus.json", "w"))
    print(f"{len(dialogues)} conversations kept; dropped: {dict(dropped) or 'none'}")
    print(f"{len(train)} for training plus {changed} varied copies, {len(val)} held out ({len(held)} openings)")


if __name__ == "__main__":
    sys.exit(main())
