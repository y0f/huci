"""Download the exported model into web/model, for the Unity build or offline use.

    python train/fetch.py
"""
import json
import urllib.request
from pathlib import Path

HOSTED = "https://huggingface.co/y0f/huci/resolve/main/shader/"
OUT = Path(__file__).parent.parent / "web" / "model"


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    names = ["model.json", "model.txt", "tokenizer.json", "vocab.txt", "merges.txt", "samples.txt"]
    urllib.request.urlretrieve(HOSTED + names[0], OUT / names[0])
    names += json.load(open(OUT / "model.json"))["parts"]
    for name in names[1:]:
        print(name)
        urllib.request.urlretrieve(HOSTED + name, OUT / name)


if __name__ == "__main__":
    main()
