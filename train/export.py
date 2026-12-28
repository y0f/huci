"""Write a model for the shader runtime.

    python train/export.py [model] [folder]

`model` is a folder or a Hugging Face name, by default the fine-tune in train/out/huci.
Any decoder of this family fits: RMS norms, rotary positions, SwiGLU, grouped-query
attention without biases, tied input and output embeddings, a head width divisible by
four and a vocabulary divisible by 256. Every size is read from its config.

Writes to `folder`, by default web/model:
  weights-N.bin   every tensor as 16-bit floats, in the order listed in model.json, in parts
  model.json      sizes, where each weight matrix starts, and reference values to check the shaders
  tokenizer.json  the word pieces, the merge rules and sample encodings
  model.txt, vocab.txt, merges.txt, samples.txt   the same as plain lines, for Unity and Udon
"""
import json
import sys
from pathlib import Path
import torch
from transformers import AutoModelForCausalLM, AutoTokenizer
from tune import SYSTEM, prompt

ROOT = Path(__file__).parent.parent
PART = 90_000_000
SAMPLES = ["hi huci!! 42", "What's up?  i'm ok... are you?", "can u do my homework pls", "I love cats & naps, don't you? :3", " leading space\nand a new line"]


def reference(t, config, ids):
    """Next-token scores computed from the exported tensors alone, the way the shaders do.

    This is the reference the runtimes are checked against, so the check covers the
    shader maths and nothing else (not the rounding to 16 bits or the folded gains).
    """
    dim, heads, kv = config["dim"], config["heads"], config["kvHeads"]
    head, group, n = dim // heads, heads // kv, len(ids)
    half = head // 2
    freq = config["theta"] ** (-torch.arange(half, dtype=torch.float64) / half)
    angle = torch.arange(n, dtype=torch.float64)[:, None] * freq
    cos, sin = angle.cos().float(), angle.sin().float()

    def rotate(v):  # [n, heads, head]
        a, b = v[..., :half], v[..., half:]
        return torch.cat([a * cos[:, None] - b * sin[:, None], b * cos[:, None] + a * sin[:, None]], -1)

    def unit(v):
        return v * torch.rsqrt(v.pow(2).mean(-1, keepdim=True) + 1e-5)

    x = t["embed"][ids]
    mask = torch.full((n, n), float("-inf")).triu(1)
    for l in range(config["layers"]):
        qkv = unit(x) @ t[f"{l}.qkv"].T
        q = rotate(qkv[:, :dim].view(n, heads, head))
        k = rotate(qkv[:, dim:dim + kv * head].view(n, kv, head)).repeat_interleave(group, 1)
        v = qkv[:, dim + kv * head:].view(n, kv, head).repeat_interleave(group, 1)
        weights = torch.softmax(torch.einsum("qhd,khd->hqk", q, k) / head ** 0.5 + mask, -1)
        y = x + torch.einsum("hqk,khd->qhd", weights, v).reshape(n, dim) @ t[f"{l}.o"].T
        inner = unit(y)
        gate = inner @ t[f"{l}.gate"].T
        x = y + (torch.nn.functional.silu(gate) * (inner @ t[f"{l}.up"].T)) @ t[f"{l}.down"].T
    return (unit(x[-1]) * t["final"][0]) @ t["embed"].T


def main():
    source = sys.argv[1] if len(sys.argv) > 1 else ROOT / "train" / "out" / "huci"
    out = Path(sys.argv[2]) if len(sys.argv) > 2 else ROOT / "web" / "model"
    tok = AutoTokenizer.from_pretrained(source)
    model = AutoModelForCausalLM.from_pretrained(source, use_kernels=False, dtype=torch.float32)
    model.eval()
    cfg, state = model.config, model.state_dict()
    raw_config = cfg.to_dict()
    assert cfg.tie_word_embeddings and (cfg.hidden_size // cfg.num_attention_heads) % 4 == 0 and cfg.vocab_size % 256 == 0, "see the top of this file"
    assert not any(name.endswith("_proj.bias") for name in state), "attention with biases is not drawn"
    config = {"dim": cfg.hidden_size, "layers": cfg.num_hidden_layers, "heads": cfg.num_attention_heads,
              "kvHeads": cfg.num_key_value_heads, "hidden": cfg.intermediate_size, "vocab": cfg.vocab_size,
              "theta": raw_config.get("rope_theta") or raw_config["rope_parameters"]["rope_theta"], "ctx": 512}

    # The tensors as the shaders use them. Each norm's gain is folded into the weights
    # that read its output, and query, key and value share one matrix, so a layer is
    # five matrix products and no separate norm pass.
    made = {"embed": state["model.embed_tokens.weight"], "final": state["model.norm.weight"][None, :]}
    for l in range(cfg.num_hidden_layers):
        base = f"model.layers.{l}."
        attn = [state[base + f"self_attn.{k}_proj.weight"] for k in "qkv"]
        made[f"{l}.qkv"] = torch.cat(attn) * state[base + "input_layernorm.weight"]
        made[f"{l}.o"] = state[base + "self_attn.o_proj.weight"]
        gain = state[base + "post_attention_layernorm.weight"]
        made[f"{l}.gate"] = state[base + "mlp.gate_proj.weight"] * gain
        made[f"{l}.up"] = state[base + "mlp.up_proj.weight"] * gain
        made[f"{l}.down"] = state[base + "mlp.down_proj.weight"]
    made = {name: value.half().float() for name, value in made.items()}  # what a float16 texture holds

    tensors, blob, offset = {}, [], 0
    for name, value in made.items():
        data = value.numpy()
        tensors[name] = {"rows": data.shape[0], "cols": data.shape[1], "offset": offset}
        blob.append(data.astype("<f2").tobytes())
        offset += data.size

    ids = tok(prompt(["hi huci, who are you?"], open_reply=True), add_special_tokens=False)["input_ids"]
    with torch.no_grad():
        logits = reference(made, config, ids)
        original = model(torch.tensor([ids])).logits[0, -1]
    top = torch.topk(logits, 8)
    drift = float((logits - original).abs().max())
    out.mkdir(parents=True, exist_ok=True)
    for old in out.glob("weights-*.bin"):  # parts of an earlier, larger export
        old.unlink()
    data = b"".join(blob)
    parts = []
    for i in range(0, len(data), PART):  # in parts, so a download can show progress and resume
        parts.append(f"weights-{len(parts)}.bin")
        (out / parts[-1]).write_bytes(data[i:i + PART])
    json.dump({"config": config, "system": SYSTEM, "tensors": tensors, "parts": parts, "bytes": len(data),
               "check": {"ids": ids, "top": top.indices.tolist(), "values": [round(float(v), 4) for v in top.values]}},
              open(out / "model.json", "w"))
    raw = json.loads(tok.backend_tokenizer.to_str())["model"]
    vocab = [None] * len(raw["vocab"])
    for piece, i in raw["vocab"].items():
        vocab[i] = piece
    merges = [m if isinstance(m, str) else " ".join(m) for m in raw["merges"]]
    json.dump({"vocab": vocab, "merges": merges,
               "samples": [{"text": s, "ids": tok(s, add_special_tokens=False)["input_ids"]} for s in SAMPLES]},
              open(out / "tokenizer.json", "w", encoding="utf-8"), ensure_ascii=False)
    # The same facts as plain lines, for Unity and Udon, which have no JSON reader to spare.
    lines = [f"config {' '.join(f'{k}={v}' for k, v in config.items())}", f"system {SYSTEM}", f"bytes {len(data)}", f"parts {' '.join(parts)}",
             f"check_ids {' '.join(map(str, ids))}", f"check_top {' '.join(map(str, top.indices.tolist()))}",
             f"check_values {' '.join(f'{float(v):.4f}' for v in top.values)}"]
    lines += [f"tensor {name} {t['rows']} {t['cols']} {t['offset']}" for name, t in tensors.items()]
    (out / "model.txt").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
    (out / "vocab.txt").write_text("\n".join(vocab) + "\n", encoding="utf-8", newline="\n")
    (out / "merges.txt").write_text("\n".join(merges) + "\n", encoding="utf-8", newline="\n")
    (out / "samples.txt").write_text("".join(f"{' '.join(map(str, tok(s, add_special_tokens=False)['input_ids']))}\t{s}\n" for s in SAMPLES if "\n" not in s), encoding="utf-8", newline="\n")
    print(f"{offset/1e6:.1f}M numbers, {offset*2/1e6:.0f} MB, {len(tensors)} tensors; next token after the check prompt: {tok.decode(top.indices[0])!r}; "
          f"largest score change against the unrounded model: {drift:.4f}, same top token: {int(top.indices[0]) == int(original.argmax())}")


if __name__ == "__main__":
    main()
