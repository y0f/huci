"""Fine-tune a base model on the persona conversations: SmolLM2-135M-Instruct, or the one named.

    python train/tune.py [epochs] [base]

Reads data/corpus.json, writes the epoch with the lowest held-out loss to train/out/huci,
then runs the behaviour checks in train/eval.py. Needs a CUDA GPU.
"""
import json, math, random, sys, time
from pathlib import Path
import torch
from transformers import AutoModelForCausalLM, AutoTokenizer

ROOT = Path(__file__).parent.parent
BASE = "HuggingFaceTB/SmolLM2-135M-Instruct"
BATCH, RATE = 32, 1e-4
# The one line of context every conversation starts with. The runtimes read it from the
# export, so this is the only place it is written.
SYSTEM = "You are Huci, a small black cat made of light. You are talking with a visitor."


def prompt(turns, open_reply=False):
    """ChatML: the system line, then alternating user and assistant turns."""
    text = f"<|im_start|>system\n{SYSTEM}<|im_end|>\n" + "".join(f"<|im_start|>{'user' if i % 2 == 0 else 'assistant'}\n{t}<|im_end|>\n" for i, t in enumerate(turns))
    return text + ("<|im_start|>assistant\n" if open_reply else "")


def encode(tok, turns):
    """Token ids and labels for one conversation. Only the replies carry a loss: the
    user lines are context, not something the model should learn to write."""
    ids = tok(f"<|im_start|>system\n{SYSTEM}<|im_end|>\n", add_special_tokens=False)["input_ids"]
    labels = [-100] * len(ids)
    for i, turn in enumerate(turns):
        role = "user" if i % 2 == 0 else "assistant"
        head = tok(f"<|im_start|>{role}\n", add_special_tokens=False)["input_ids"]
        body = tok(f"{turn}<|im_end|>", add_special_tokens=False)["input_ids"]
        tail = tok("\n", add_special_tokens=False)["input_ids"]
        ids += head + body + tail
        labels += [-100] * len(head) + (body if role == "assistant" else [-100] * len(body)) + [-100] * len(tail)
    return ids, labels


def main():
    epochs = int(sys.argv[1]) if len(sys.argv) > 1 else 4
    base = sys.argv[2] if len(sys.argv) > 2 else BASE
    torch.manual_seed(0)
    random.seed(0)
    tok = AutoTokenizer.from_pretrained(base)
    model = AutoModelForCausalLM.from_pretrained(base, use_kernels=False).cuda()
    corpus = json.load(open(ROOT / "data" / "corpus.json"))
    assert encode(tok, corpus["val"][0])[0] == tok(prompt(corpus["val"][0]), add_special_tokens=False)["input_ids"]
    train = [encode(tok, t) for t in corpus["train"]]
    val = [encode(tok, t) for t in corpus["val"]]

    def batch(rows):
        width = max(len(ids) for ids, _ in rows)
        x = torch.full((len(rows), width), tok.pad_token_id)
        y = torch.full((len(rows), width), -100)
        for i, (ids, labels) in enumerate(rows):
            x[i, :len(ids)] = torch.tensor(ids)
            y[i, :len(ids)] = torch.tensor(labels)
        return x.cuda(), y.cuda()

    @torch.no_grad()
    def val_loss():
        model.eval()
        total, count = 0.0, 0
        for i in range(0, len(val), 64):
            x, y = batch(val[i:i + 64])
            n = int((y != -100).sum())
            total += model(input_ids=x, labels=y).loss.item() * n
            count += n
        model.train()
        return total / count

    opt = torch.optim.AdamW(model.parameters(), lr=RATE, weight_decay=0.01)
    steps = epochs * (len(train) // BATCH)
    print(f"{len(train)} training conversations, {len(val)} held out, {steps} steps; held-out reply loss before: {val_loss():.3f}", flush=True)
    out = ROOT / "train" / "out" / "huci"
    step, best, start = 0, 9.0, time.time()
    for epoch in range(epochs):
        # Batches of similar length, in random order: less padding, so less memory and time.
        random.shuffle(train)
        chunks = [sorted(train[i:i + BATCH * 40], key=lambda r: len(r[0])) for i in range(0, len(train), BATCH * 40)]
        batches = [c[i:i + BATCH] for c in chunks for i in range(0, len(c) - BATCH + 1, BATCH)]
        random.shuffle(batches)
        for rows in batches:
            step += 1
            for group in opt.param_groups:
                group["lr"] = RATE * min(step / 100, 0.5 * (1 + math.cos(math.pi * step / steps)) + 0.02)
            x, y = batch(rows)
            with torch.autocast("cuda", dtype=torch.bfloat16):
                loss = model(input_ids=x, labels=y).loss
            opt.zero_grad(set_to_none=True)
            loss.backward()
            torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
            opt.step()
        held = val_loss()
        print(f"epoch {epoch + 1}: train {loss.item():.3f}, held-out {held:.3f}, {time.time() - start:.0f}s", flush=True)
        if held < best:
            best = held
            model.save_pretrained(out)
            tok.save_pretrained(out)
    print(f"kept the epoch with held-out reply loss {best:.3f}")
    import eval as checks
    checks.main()


if __name__ == "__main__":
    main()
