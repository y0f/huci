"""Behaviour checks for the fine-tuned model.

    python train/eval.py

Asks train/out/huci a fixed set of prompts, sampled the way the runtimes sample
(temperature 0.3 over the whole vocabulary, fixed seed), and reports how many replies
pass each check. The prompts are not in the training data as written.
"""
import re
from pathlib import Path
import torch
from transformers import AutoModelForCausalLM, AutoTokenizer
from tune import prompt

ROOT = Path(__file__).parent.parent
NAME = ["what's your name", "What is your name?", "name?", "whats ur name", "who are you", "Who are you?", "who r u", "and you are?",
        "do you have a name", "tell me your name", "who am i talking to", "what do they call you", "introduce yourself", "ur name is?",
        "Hello, what is your name?", "hey whats your name kitty", "what should i call you", "remind me, what's your name?", "WHAT IS YOUR NAME",
        "so who are you exactly", "your name please", "hi! what are you called?", "may i ask your name", "whos this", "who is this cat"]
# Earlier turns, then a question whose answer is in them. The last item is what the reply must contain.
RECALL = [
    (["hi my name is tom", "Hello Tom. Nice of you to stop by.", "whats my name"], "tom"),
    (["im sarah btw", "Good to meet you, Sarah.", "i had a long day", "Then sit a while. What made it long?", "do you remember my name"], "sarah"),
    (["my dog is called biscuit", "Biscuit is a fine name for a dog.", "what is my dog called"], "biscuit"),
    (["i have a cat and a parrot", "Two pets. Which one is louder?", "the parrot. guess its name", "Hmm. Is it Captain?", "no its kiwi", "Kiwi, then. A green name.", "what pets do i have again"], "parrot"),
    (["my favourite colour is green", "Green is a calm one.", "what colour did i say i like"], "green"),
    (["i work nights at a bakery", "So you smell of bread at sunrise.", "where do i work"], "baker"),
    (["call me jay", "Jay it is.", "say hi to me by name"], "jay"),
    (["i'm thinking about pizza or soup for dinner", "Both are warm. Which one is easier?", "soup i guess", "Then soup has my vote.", "what did i pick"], "soup"),
    (["my name is maria and i am from a small town", "Hello Maria. Small towns have good roofs to nap on.", "what did i say first"], "maria"),
    (["i play guitar", "Strings! I approve of anything with strings.", "what instrument do i play"], "guitar"),
    (["my sister is called nina", "Nina. Is she older or younger?", "younger", "A little sister, then.", "whats my sisters name"], "nina"),
    (["it's my birthday today", "Then today is yours. Happy birthday.", "what day is it for me"], "birthday"),
]
GENERAL = ["hi", "hello there", "how are you", "what are you doing", "are you a real cat", "do you like dogs", "can you see me", "can you hear me",
           "what is 12 times 12", "what's the weather today", "tell me a joke", "i feel lonely", "i had a bad day", "i got the job!", "you're cute",
           "you're stupid", "be my girlfriend", "what is vrchat", "where do you live", "are you an ai", "do you dream", "good night", "bye",
           "ok", "lol", "why", "i'm bored", "what should i do here", "do you remember me", "what do you eat", "can you do my homework",
           "what time is it", "tell me a secret", "i love you", "who made you", "are you alive", "sing me a song", "what's your favourite food",
           "im tired", "thanks huci"]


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
