# Huci

A talking cat for VRChat worlds. Its language model, 134.5M parameters, runs entirely in
fragment shaders on each visitor's graphics card, with no server.

![Huci answers a question; the sheets on the line behind Huci show the cache of each layer](docs/huci.webp)

## Why fragment shaders

A VRChat world is a closed box. Every visitor's client downloads the world and runs it
itself: its scripts in Udon, a sandboxed virtual machine, and its shaders on the graphics
card. A world cannot bring native code, it has no compute shaders, and its only way out
is loading a string, a picture or a video from a URL written into it in advance, one
request every five seconds. Every way a language model normally runs is shut.

What a world does have is materials, render textures and a script that may draw one into
the other. That is enough:

- the weights are textures;
- a matrix product is a rectangle drawn into a float texture;
- the model's memory of the conversation is a texture with a row for every token;
- picking the next word is a shader too.

So the cat thinks on the visitors' own graphics cards, inside the world, with nothing to
host and nothing to pay for. It lives in the room: anyone can ask, and everyone reads the
answer.

The same passes run in WebGL2; [hu.ci](https://hu.ci) uses that as a preview.

| | |
|---|---|
| Model | SmolLM2-135M-Instruct, fine-tuned: 30 layers, width 576, 9 query heads sharing 3 key/value heads |
| Weights | float16 in textures, 269 MB; activations in float32 |
| Passes per token | 183 in WebGL2, 185 in Unity (181 for a prompt token, whose scores are not needed) |
| Against PyTorch | the eight highest logits within 0.0001 of a reference computed from the exported tensors (one 42-token prompt); that reference is within 0.016 of the original model, same top token |
| Speed | about 100 tokens a second in Chrome on a desktop GPU, readback included (`huci.benchmark()`) |

## What happens when you ask

1. Your line is cut into tokens by a byte-pair tokenizer in the script: JavaScript in the
   page, Udon in the world.
2. Each token is one walk through the model, and the walk is nothing but drawing: every
   pass is a rectangle drawn into a float texture, and its fragment shader reads the
   textures before it and writes numbers where a picture would write colours.
3. The first pass looks the token up in the embedding table. Then 30 layers, six passes
   each, turn that vector over, each layer reading what earlier tokens left in its cache.
4. The last passes score all 49,152 possible next tokens and pick one.
5. The picked token goes back in at step 2, and its letters are inked into the balloon.
   The reply ends when the model picks the end token.

The graphics card that draws the meadow also does the thinking.

## How the model is drawn

- **Four values a texel.** A vector of n values is a texture n/4 wide. A weight matrix
  `[out, in]` is in/4 wide and `out` high, so a fragment of the output dots one row of
  texels with the input.
- **Six passes a layer:** query, key and value as one matrix product; attention scores;
  the attention mix; the output projection with its residual; the SwiGLU feed-forward;
  the projection back down with its residual. The per-layer RMS norms have no pass of
  their own: the sum of squares is taken in the loop that already reads the input, and
  their gains are folded into the weights at export.
- **The cache is a texture.** A new token must attend to every earlier one, so each layer
  keeps query, key and value for every position, a row per position, and a pass writes
  only its own row. The number of passes a token is constant; only the two attention
  passes read more as the conversation grows.
- **Rotary positions without stored rotations.** The scores pass rotates by the distance
  between the two positions, so queries and keys are stored as they are.
- **Tied embedding and output head.** The table is taller than a texture may be, so its
  rows sit side by side; the same texture scores all 49,152 next tokens in one pass.
- **In the world, sampling stays on the GPU.** A pass takes the Gumbel-max of the scores,
  which samples at a temperature without a softmax or a running sum, and the next embed
  pass reads the result without waiting for a readback. The script learns the picked
  tokens a few frames later from an asynchronous readback; that is also how it finds the
  end of the reply, and the passes run past the end are undone. The browser reads the
  scores back every token and samples in JavaScript.

## The world

- **One cat for the room.** Anyone can ask. The asker's client owns the exchange: its
  GPU picks the tokens, and the question, the answer and the token ids are synced to the
  others, whose clients feed the same tokens through their own copy of the model. So
  every visitor's GPU holds the same conversation, and the next question can come from
  anyone. After a reply the cat rests a few seconds.
- **The sheets** on the line each print a coarse sample of one layer's cache as halftone.
  A sheet turns to its negative where the passes of the current frame have reached.
- **The balloons** are two shaders: an outline from a distance field, and lettering as
  quads that read their place and glyph from a small texture the script fills. They face
  the point between the viewer's eyes and hold their size in the eye from about one metre
  to eight.
- The script spends between 30 and 400 passes a frame, as the frame rate allows.

`world/` is a Unity 2022.3.22 project with VRChat SDK 3.10.7. The scene is built from
code on top of [manga-world](https://github.com/y0f/manga-world), whose meadow, sky and
ink shaders it includes.

```sh
python train/fetch.py                 # the weights, into web/model
cd world && vrc-get resolve           # the VRChat SDK
```

Open the project in Unity and run **Huci > Build world**. It makes the weight textures,
a material for every pass and the scene `Assets/Huci/Huci.unity`. Upload from
**VRChat SDK > Show Control Panel > Builder** as any world. PC only.

## In a browser

```sh
python -m http.server --directory web 8000
```

[`web/huci.js`](web/huci.js) is the whole runtime: the passes, the tokenizer and a chat
loop, with no dependencies. The weights are fetched from
[Hugging Face](https://huggingface.co/y0f/huci/tree/main/shader) unless `web/model` exists.

## Verify

- The reference is a plain PyTorch function over the exported tensors
  ([`train/export.py`](train/export.py), `reference`), so the check covers the shader
  arithmetic alone.
- Browser: the page runs the reference prompt on load and compares the eight highest
  logits and the tokenizer's sample encodings (`window.huciCheck`). It passes below 0.01.
- Unity: `Unity -batchmode -quit -projectPath world -executeMethod HuciBuilder.BuildWorldAndTest -logFile -`
  prints `HUCI SELFTEST` (the same comparison for the HLSL passes), `HUCI TOKENIZER` and
  `HUCI CHAT`. The last two drive the script's C# in the editor with a synchronous
  readback. With `HUCI_FILM` set it also renders the frames of the clip above; for
  that the question is asked again until a reply is short and repeats nothing.

## Model and data

[SmolLM2-135M-Instruct](https://huggingface.co/HuggingFaceTB/SmolLM2-135M-Instruct) with
every weight fine-tuned on short conversations that follow one character sheet
([`data/PERSONA.md`](data/PERSONA.md)); of up to four epochs, the one with the lowest
held-out loss is kept. The 7,500 conversations are synthetic: a language model wrote
them, theme by theme ([how](data/WRITERS.md)). 6,409 pass the filters in
[`data/build.py`](data/build.py), 250 of those are held out, and the rest are trained on as
written, most of them a second time with the visitor's lines typed differently: capitals,
dropped apostrophes, slips.

[`train/eval.py`](train/eval.py) asks the PyTorch model a fixed list of prompts at
temperature 0.3, one seeded run:

| | |
|---|---|
| Says its name when asked | 22 of 25 |
| Uses something said earlier in the chat | 9 of 12 |
| Ends the reply within 60 tokens | 40 of 40 |
| Reply of at most 110 characters | 40 of 40 |
| Speaks in the first person | 38 of 40 |

Model: [y0f/huci](https://huggingface.co/y0f/huci). Data:
[y0f/huci-conversations](https://huggingface.co/datasets/y0f/huci-conversations). To
train another character, replace the sheet and the conversations:

```sh
pip install torch transformers
python data/build.py        # filter the conversations, write the training set
python train/tune.py        # full fine-tune; needs a CUDA GPU
python train/export.py      # weights, tokenizer and reference values, into web/model
```

## Another model, and how big the cat can be

Nothing in the runtimes is tied to this model. The exporter reads every size from the
model's config and the shaders take them as numbers, so any decoder of the same family
fits: RMS norms, rotary positions, SwiGLU, grouped-query attention, tied embeddings.

```sh
python train/export.py HuggingFaceTB/SmolLM2-360M-Instruct
```

The two larger models of the family, as published and without the fine-tune, in the same
shaders:

| | 135M (Huci) | 360M | 1.7B |
|---|---|---|---|
| Weights, float16 | 269 MB | 724 MB | 3.4 GB |
| Largest error against its reference | 0.00005 | 0.00007 | 0.00004 |
| Tokens a second in Chrome | about 100 | about 62 | about 26 |
| Asked for the capital of France | not reliable | Paris | Paris |

The 135M and 360M models were checked in WebGL2 and in Unity, the 1.7B model in WebGL2.

The shaders are not what limits the cat. The largest matrix of the 1.7B model is a
texture of 512 by 8,192 texels, well inside what a graphics card allows, and the cost
grows slower than the weights. Two other things set the size:

- **The world file.** Weights do not compress, so a world is about as large as its
  model: 234 MB with Huci. VRChat asks for public worlds under 200 MB, and uploads are
  reported to fail above roughly 1.15 GB. That leaves room for a model of about half a
  billion parameters at float16, and twice that at 8 bits.
- **Video memory.** The weights live on the card of every visitor, beside the world and
  the avatars.

A larger model makes a slower cat that knows more. The character comes from the
fine-tune: `python train/tune.py 4 <base>` starts from another base.

## Limitations

- Huci is a 135M model: one or two sentences, often wrong on facts, sometimes nonsense.
- English, printable ASCII, 80 characters a line, 60 tokens a reply. The context is 512
  tokens; the browser drops the oldest turns when it fills, the world starts over.
- Its first word waits for the system line and the question, at 181 passes a token.
- Every token reads all 269 MB of weights once. Weights of 8 bits with a scale per row
  would halve that; in a trial they kept the top token on 37 of 42 prompts. Not built.

## Credits

- [SmolLM2](https://huggingface.co/HuggingFaceTB/SmolLM2-135M-Instruct) by Hugging Face is
  the base model.
- [Linux in a pixel shader](https://blog.pimaker.at/texts/rvc1/) by pimaker (2021) and
  SCRN's [translation transformer](https://github.com/SCRN-VRC/Language-Translation-with-Fragment-Shaders)
  (2022) showed how much a world's fragment shaders can compute.
- Balloon lettering: Comic Neue.
