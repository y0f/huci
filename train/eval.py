"""Behaviour checks for the fine-tuned model.

    python train/eval.py

Asks train/out/huci the questions in data/questions.json, sampled the way the runtimes sample
(temperature 0.3 over the whole vocabulary, fixed seed), and reports how many replies
pass each check. data/build.py makes sure that none of the questions are trained on.
"""
import json
import re
from pathlib import Path
import torch
from transformers import AutoModelForCausalLM, AutoTokenizer
from tune import prompt

ROOT = Path(__file__).parent.parent
QUESTIONS = json.load(open(ROOT / "data" / "questions.json", encoding="utf-8"))
NAME, GENERAL = QUESTIONS["name"], QUESTIONS["general"]
# Earlier turns, then a question whose answer is in them, and what the reply must contain.
RECALL = [(c["turns"], c["answer"]) for c in QUESTIONS["recall"]]


def main():
    source = ROOT / "train" / "out" / "huci"
    tok = AutoTokenizer.from_pretrained(source)
    model = AutoModelForCausalLM.from_pretrained(source, use_kernels=False).cuda().eval()
    torch.manual_seed(0)

    def reply(turns):
        ids = tok(prompt(turns, open_reply=True), add_special_tokens=False, return_tensors="pt").to("cuda")
        with torch.no_grad():
            out = model.generate(**ids, max_new_tokens=60, do_sample=True, temperature=0.3, top_k=0, pad_token_id=tok.pad_token_id)
        new = out[0, ids["input_ids"].shape[1]:]
        return tok.decode(new, skip_special_tokens=True).strip(), bool((new == tok.eos_token_id).any())

    named = [reply([q])[0] for q in NAME]
    recalled = [(reply(turns)[0], want) for turns, want in RECALL]
    general = [reply([q]) for q in GENERAL]
    texts = [t for t, _ in general]
    openers = {" ".join(t.lower().split()[:2]) for t in texts}
    rows = [
        ("says its name when asked", sum("huci" in t.lower() for t in named), len(named)),
        ("uses an earlier turn", sum(want in t.lower() for t, want in recalled), len(recalled)),
        ("ends within 60 tokens", sum(done for _, done in general), len(general)),
        ("at most 110 characters", sum(len(t) <= 110 for t in texts), len(texts)),
        ("first person", sum(not re.search(r"\bHuci (says|is|likes|purrs|thinks)\b", t) for t in texts), len(texts)),
        ("no repeated sentence", sum(len(set(s.strip() for s in re.split(r"[.!?]", t) if s.strip())) == len([s for s in re.split(r"[.!?]", t) if s.strip()]) for t in texts), len(texts)),
        ("distinct two-word openings", len(openers), len(texts)),
    ]
    for name, passed, total in rows:
        print(f"{name:28} {passed:3} of {total}")
    print("\nfailed, name:")
    for q, t in zip(NAME, named):
        if "huci" not in t.lower():
            print(f"> {q}\n  {t}")
    print("\nfailed, earlier turn:")
    for (turns, want), (text, _) in zip(RECALL, recalled):
        if want not in text.lower():
            print(f"> {' / '.join(turns[0::2])}\n  {text}")
    print("\nsample:")
    for q, t in list(zip(GENERAL, texts))[:12]:
        print(f"> {q}\n  {t}")


if __name__ == "__main__":
    main()
