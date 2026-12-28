// SmolLM2-135M evaluated entirely in fragment shaders (WebGL 2).
//
// Every number of the forward pass is computed by a fragment shader that renders into a
// float texture, and so is the choice of the next token. JavaScript orders the passes, runs
// the tokenizer, and reads back one pixel: the token. No compute shaders, no WebGPU, no server.
//
// Layout. Textures hold four values per texel. A vector of n values is a texture n/4
// wide and one high. A weight matrix [out, in] is a texture in/4 wide and `out` high,
// stored as 16-bit floats, so one texel of a row dots with one texel of the input.
//
// A layer is six passes:
//   qkv     x -> [query | key | value], with the RMS norm of x computed in the same
//           loop, written to this position's row of the layer's store
//   scores  query . key for every earlier position; the rotary position encoding is
//           applied here, as a rotation by the distance between the two positions
//   mix     softmax of the scores, then the weighted sum of the stored values
//   out     output projection, plus the residual
//   gated   silu(gate n) * (up n), with the norm computed in the same loop
//   down    back to the model width, plus the residual
// The store keeps keys and values for every position so far, so a new token costs one
// walk through the model; only the two attention passes read more as the chat grows.
//
// Speed. A pass over one token is a few hundred fragments, far fewer than a graphics card
// runs at once, so its time is mostly waiting for texture reads. Two things follow. The
// tokens of a prompt, known in advance, walk through together, a row each: on a large card
// 64 take as long as one. And the loops are unrolled, so that many reads are under way at once.

const IM_START = 1, IM_END = 2;

// Where the exported model is fetched from when there is no local copy in web/model.
const HOSTED = "https://huggingface.co/y0f/huci/resolve/main/shader/";

const VERTEX = `#version 300 es
in vec2 corner;
void main() { gl_Position = vec4(corner, 0.0, 1.0); }`;

const HEAD = `#version 300 es
precision highp float;
precision highp sampler2D;
out vec4 result;
vec4 at(sampler2D t, int x, int y) { return texelFetch(t, ivec2(x, y), 0); }
`;

// The most tokens that walk through together.
const BATCH = 64;

/** `body` eight times over (or as often as fits), for j, j + 1 and so on. */
const unroll = (times, body) => Array.from({ length: times }, (_, i) => body.replaceAll("J", `(j + ${i})`)).join("\n    ");

// The product of four rows of `w` from row r with one texel v of the input.
const four = w => `vec4(dot(at(${w}, J, r), v), dot(at(${w}, J, r + 1), v), dot(at(${w}, J, r + 2), v), dot(at(${w}, J, r + 3), v))`;

// Every pass works on a batch: the tokens from `position` on, one row each.
const fragments = times => ({
  // The embedding row of a token. The table holds several rows side by side.
  embed: `uniform sampler2D tok; uniform int tokens[${BATCH}], perRow, width;
void main() {
  int token = tokens[int(gl_FragCoord.y)];
  result = at(tok, (token % perRow) * width + int(gl_FragCoord.x), token / perRow);
}`,
  // y = W x for four rows per pixel. norm 1: x is RMS-normalised first (the gain is
  // already in W). mode 1: a residual is added. The rows of the store are written by
  // drawing with a viewport that starts at row `first`.
  linear: `uniform sampler2D w, x, add; uniform int n, norm, mode, first;
void main() {
  int o = int(gl_FragCoord.x), r = 4 * o, b = int(gl_FragCoord.y) - first;
  vec4 sum = vec4(0.0);
  float squares = 0.0;
  for (int j = 0; j < n; j += ${times}) {
    ${unroll(times, `{ vec4 v = at(x, J, b); squares += dot(v, v); sum += ${four("w")}; }`)}
  }
  if (norm == 1) sum *= inversesqrt(squares / float(4 * n) + 1e-5);
  if (mode == 1) sum += at(add, o, b);
  result = sum;
}`,
  // silu(gate n) * (up n), where n is x RMS-normalised (gains already in the weights)
  gated: `uniform sampler2D gate, up, x; uniform int n;
void main() {
  int r = 4 * int(gl_FragCoord.x), y = int(gl_FragCoord.y);
  vec4 a = vec4(0.0), b = vec4(0.0);
  float squares = 0.0;
  for (int j = 0; j < n; j += ${times}) {
    ${unroll(times, `{ vec4 v = at(x, J, y); squares += dot(v, v); a += ${four("gate")}; b += ${four("up")}; }`)}
  }
  float scale = inversesqrt(squares / float(4 * n) + 1e-5);
  a *= scale;
  result = a / (1.0 + exp(-a)) * (b * scale);
}`,
  // Attention scores: one pixel per (token of the batch, head, earlier position t). Query and
  // key are stored unrotated; rotating both by their positions equals rotating the pair
  // (first half, second half) of the key by the distance t - own.
  scores: `uniform sampler2D store; uniform int position, half4, group, keys, heads; uniform float theta, scale;
void main() {
  int t = int(gl_FragCoord.x), y = int(gl_FragCoord.y), h = y % heads, own = position + y / heads;
  int q = h * 2 * half4, k = keys + (h / group) * 2 * half4;
  if (t > own) { result = vec4(0.0); return; } // later in the batch, never read
  float distance = float(t - own), pairs = float(4 * half4), s = 0.0;
  for (int i = 0; i < half4; i++) {
    vec4 qa = at(store, q + i, own), qb = at(store, q + half4 + i, own);
    vec4 ka = at(store, k + i, t), kb = at(store, k + half4 + i, t);
    vec4 angle = distance * pow(vec4(theta), -(float(4 * i) + vec4(0.0, 1.0, 2.0, 3.0)) / pairs);
    s += dot(qa * ka + qb * kb, cos(angle)) + dot(qb * ka - qa * kb, sin(angle));
  }
  result = vec4(s * scale);
}`,
  // softmax over the scores of one head, then the weighted sum of the stored values
  mix: `uniform sampler2D s, store; uniform int head4, group, values, position, heads;
void main() {
  int i = int(gl_FragCoord.x), b = int(gl_FragCoord.y), h = i / head4, v = values + (h / group) * head4 + i % head4;
  int row = b * heads + h, count = position + b + 1;
  float top = -1e30;
  for (int t = 0; t < count; t++) top = max(top, at(s, t, row).r);
  float total = 0.0;
  vec4 sum = vec4(0.0);
  for (int t = 0; t < count; t++) {
    float e = exp(at(s, t, row).r - top);
    total += e;
    sum += e * at(store, v, t);
  }
  result = sum / total;
}`,
  // the final RMS norm of the last token of the batch, with its gain
  norm: `uniform sampler2D x, g; uniform int n, last;
void main() {
  float squares = 0.0;
  for (int j = 0; j < n; j++) { vec4 v = at(x, j, last); squares += dot(v, v); }
  int i = int(gl_FragCoord.x);
  result = at(x, i, last) * inversesqrt(squares / float(4 * n) + 1e-5) * at(g, i, 0);
}`,
  // A score for every token: the embedding table times x, four tokens per pixel.
  logits: `uniform sampler2D tok, x; uniform int perRow, width, across;
void main() {
  int id = (int(gl_FragCoord.y) * across + int(gl_FragCoord.x)) * 4;
  ivec4 ids = ivec4(id, id + 1, id + 2, id + 3), r = ids / perRow, c = (ids % perRow) * width;
  vec4 s = vec4(0.0);
  for (int j = 0; j < width; j += ${times}) {
    ${unroll(times, `{ vec4 v = at(x, J, 0); s += vec4(dot(at(tok, c.x + J, r.x), v), dot(at(tok, c.y + J, r.y), v), dot(at(tok, c.z + J, r.z), v), dot(at(tok, c.w + J, r.w), v)); }`)}
  }
  result = s;
}`,
  // Samples from the softmax at this temperature: the highest score after adding Gumbel
  // noise, the same rule the VRChat shader uses. First the best of every column.
  best: `uniform sampler2D s; uniform int across, down, vocab, seed; uniform float temperature;
uint hash(uint v) {
  uint k = v * 747796405u + 2891336453u;
  k = ((k >> ((k >> 28u) + 4u)) ^ k) * 277803737u;
  return (k >> 22u) ^ k;
}
void main() {
  uint start = hash(uint(seed));
  vec2 best = vec2(-1e30, 0.0);
  int x = int(gl_FragCoord.x);
  for (int y = 0; y < down; y++) {
    vec4 four = at(s, x, y);
    for (int c = 0; c < 4; c++) {
      int id = (y * across + x) * 4 + c;
      if (id >= vocab) break;
      float u = (float(hash(uint(id) ^ start) >> 8) + 0.5) / 16777216.0;
      float score = four[c] - temperature * log(-log(u));
      if (score > best.x) best = vec2(score, float(id));
    }
  }
  result = vec4(best, 0.0, 0.0);
}`,
  // Then the best column.
  pick: `uniform sampler2D s; uniform int across;
void main() {
  vec2 best = vec2(-1e30, 0.0);
  for (int x = 0; x < across; x++) { vec2 one = at(s, x, 0).xy; if (one.x > best.x) best = one; }
  result = vec4(best.y);
}`,
});

const LOGITS_WIDTH = 128;

export class Huci {
  /** Downloads the model and builds the shader pipeline. `base` defaults to web/model, then to the hosted copy. */
  static async load(canvas, base, onProgress = () => {}) {
    const gl = canvas.getContext("webgl2", { antialias: false, depth: false, alpha: false });
    if (!gl) throw new Error("This browser has no WebGL 2.");
    if (!gl.getExtension("EXT_color_buffer_float")) throw new Error("This GPU cannot render to float textures.");
    // A copy beside the page is looked for only when the page is served from this machine.
    const here = ["localhost", "127.0.0.1", "[::1]"].includes(location.hostname);
    base ??= here && (await fetch("model/model.json", { method: "HEAD" }).then(r => r.ok, () => false)) ? "model/" : HOSTED;
    const [meta, pieces] = await Promise.all(["model.json", "tokenizer.json"].map(f => fetch(base + f).then(r => r.json())));
    const bytes = new Uint8Array(meta.bytes);
    let received = 0;
    for (const part of meta.parts) {
      const reader = (await fetch(base + part)).body.getReader();
      for (;;) {
        const { done, value } = await reader.read();
        if (done) break;
        bytes.set(value, received);
        received += value.length;
        onProgress(received, meta.bytes);
      }
    }
    if (received !== meta.bytes) throw new Error("The model download is incomplete.");
    return new Huci(gl, meta, new Uint16Array(bytes.buffer), new Tokenizer(pieces));
  }

  constructor(gl, meta, weights, tokenizer) {
    Object.assign(this, { gl, tokenizer, config: meta.config, check: meta.check, system: meta.system, position: 0, kept: 0, layer: -10, budget: 18, left: 0, frame: 0, calm: 16, batch: 4 });
    const { dim, heads, kvHeads, hidden, ctx, vocab, layers } = this.config;
    const head = dim / heads;
    // Sizes in texels (four values each).
    this.size = { dim: dim / 4, hidden: hidden / 4, head: head / 4, keys: dim / 4, values: (dim + kvHeads * head) / 4, row: (dim + 2 * kvHeads * head) / 4 };

    this.corners = gl.createVertexArray();
    gl.bindVertexArray(this.corners);
    gl.bindBuffer(gl.ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
    gl.enableVertexAttribArray(0);
    gl.vertexAttribPointer(0, 2, gl.FLOAT, false, 0, 0);
    gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);

    this.programs = {};
    const times = [8, 4, 2, 1].find(n => this.size.dim % n === 0 && this.size.hidden % n === 0);
    for (const [name, body] of Object.entries(fragments(times))) this.programs[name] = this.#program(HEAD + body);

    // The embedding table is too tall for one texture, so several rows sit side by side.
    const largest = gl.getParameter(gl.MAX_TEXTURE_SIZE);
    this.perRow = Math.floor(Math.min(largest, 8192) / this.size.dim);
    if (Math.ceil(vocab / this.perRow) > largest) throw new Error("This GPU's textures are too small for the model.");
    this.w = {};
    for (const [name, t] of Object.entries(meta.tensors)) {
      let data = weights.subarray(t.offset, t.offset + t.rows * t.cols), width = t.cols / 4, height = t.rows;
      if (name === "embed") {
        width = this.perRow * this.size.dim;
        height = Math.ceil(vocab / this.perRow);
        const padded = new Uint16Array(width * height * 4);
        padded.set(data);
        data = padded;
      }
      this.w[name] = this.#texture(width, height, gl.RGBA16F, gl.RGBA, gl.HALF_FLOAT, data);
    }

    const target = (width, height) => {
      const texture = this.#texture(width, height, gl.RGBA32F, gl.RGBA, gl.FLOAT, null);
      const framebuffer = gl.createFramebuffer();
      gl.bindFramebuffer(gl.FRAMEBUFFER, framebuffer);
      gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0);
      if (gl.checkFramebufferStatus(gl.FRAMEBUFFER) !== gl.FRAMEBUFFER_COMPLETE) throw new Error("Float render target is not supported.");
      return { texture, framebuffer, width, height };
    };
    const { size } = this;
    this.t = {
      x: target(size.dim, BATCH), y: target(size.dim, BATCH), mixed: target(size.dim, BATCH), hidden: target(size.hidden, BATCH),
      scores: target(ctx, heads * BATCH), normed: target(size.dim, 1), logits: target(LOGITS_WIDTH, Math.ceil(vocab / LOGITS_WIDTH / 4)),
      best: target(LOGITS_WIDTH, 1), picked: target(1, 1),
      store: Array.from({ length: layers }, () => target(size.row, ctx)),
    };
    this.pixels = new Float32Array(this.t.logits.width * this.t.logits.height * 4);
  }

  /** Starts a new conversation. */
  reset() { this.position = this.kept = 0; }

  /** How many more tokens fit in the context. */
  get room() { return this.config.ctx - this.position; }

  /** Feeds tokens, at most 64. Returns what `want` asks for, see walk(). */
  step(tokens, want) {
    const walk = this.walk(tokens, want);
    for (;;) {
      const { done, value } = walk.next();
      if (done) return value;
    }
  }

  /**
   * The same, one layer at a time, so that something else can be drawn in between, in this
   * context too. `layer` is the layer that comes next, for whoever wants to show it.
   * `want` is "scores" for the score of every possible next token, a number for the next
   * token itself, sampled at that temperature, or nothing.
   */
  *walk(tokens, want) {
    const { gl, t, w, size, perRow } = this;
    const { dim, heads, kvHeads, layers, vocab, theta } = this.config;
    const position = this.position, group = heads / kvHeads, count = tokens.length, rows = [0, 0, size.dim, count];
    if (count > BATCH || position + count > this.config.ctx) throw new Error("The context is full.");

    this.#ready();
    this.#run("embed", t.x, { tok: w.embed, tokens, perRow, width: size.dim }, rows);
    for (let l = 0; l < layers; l++) {
      const store = t.store[l], x = t.x.texture, y = t.y.texture;
      this.#run("linear", store, { w: w[l + ".qkv"], x, add: x, n: size.dim, norm: 1, mode: 0, first: position }, [0, position, size.row, count]);
      this.#run("scores", t.scores, { store: store.texture, position, half4: size.head / 2, group, keys: size.keys, heads, theta, scale: 1 / Math.sqrt(dim / heads) }, [0, 0, position + count, heads * count]);
      this.#run("mix", t.mixed, { s: t.scores.texture, store: store.texture, head4: size.head, group, values: size.values, position, heads }, rows);
      this.#run("linear", t.y, { w: w[l + ".o"], x: t.mixed.texture, add: x, n: size.dim, norm: 0, mode: 1, first: 0 }, rows);
      this.#run("gated", t.hidden, { gate: w[l + ".gate"], up: w[l + ".up"], x: y, n: size.dim }, [0, 0, size.hidden, count]);
      this.#run("linear", t.x, { w: w[l + ".down"], x: t.hidden.texture, add: y, n: size.hidden, norm: 0, mode: 1, first: 0 }, rows);
      this.layer = l + 1;
      yield;
      this.#ready();
    }
    this.layer = -10;
    this.position += count;
    if (want === undefined) return;
    const { width, height } = t.logits;
    this.#run("norm", t.normed, { x: t.x.texture, g: w.final, n: size.dim, last: count - 1 });
    this.#run("logits", t.logits, { tok: w.embed, x: t.normed.texture, perRow, width: size.dim, across: width });
    if (want === "scores") {
      gl.readPixels(0, 0, width, height, gl.RGBA, gl.FLOAT, this.pixels);
      return this.pixels.subarray(0, vocab);
    }
    this.#run("best", t.best, { s: t.logits.texture, across: width, down: height, vocab, temperature: want, seed: Math.random() * 2 ** 31 });
    this.#run("pick", t.picked, { s: t.best.texture, across: width });
    gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.FLOAT, this.pixels, 0);
    return this.pixels[0];
  }

  /**
   * Checks the tokenizer and the shaders against values computed at export, without holding up the page.
   * Returns { tokenizer, difference, same, passed }: whether the sample encodings match,
   * the largest error in the eight highest scores, whether the top token is the same,
   * and whether all of that is within tolerance.
   */
  async selfTest() {
    const tokenizer = this.tokenizer.samples.every(s => String(this.tokenizer.encode(s.text)) === String(s.ids));
    this.reset();
    this.frame = 0;
    const scores = (await this.feed(this.check.ids, "scores")).slice();
    this.reset();
    const difference = Math.max(...this.check.top.map((id, i) => Math.abs(scores[id] - this.check.values[i])));
    let best = 0;
    for (let i = 1; i < scores.length; i++) if (scores[i] > scores[best]) best = i;
    const same = best === this.check.top[0];
    return { tokenizer, difference, same, passed: tokenizer && same && difference < 0.01 };
  }

  /** Tokens per second for generation: picks `count` tokens one after the other, as a reply does. */
  benchmark(count = 64) {
    this.reset();
    let token = this.step([IM_START], 0.3);
    const start = performance.now();
    for (let i = 0; i < count; i++) token = this.step([token], 0.3);
    const seconds = (performance.now() - start) / 1000;
    this.reset();
    return count / seconds;
  }

  /** Feeds any number of tokens over as many frames as it takes. */
  async feed(tokens, want) {
    let value;
    for (let i = 0; i < tokens.length;) {
      const some = tokens.slice(i, i + this.batch);
      i += some.length;
      value = await this.pace(some, i === tokens.length ? want : undefined);
      // More at once for as long as that costs the frame rate nothing.
      this.batch = this.budget >= 15 ? Math.min(BATCH, this.batch * 2) : this.budget < 4 ? Math.max(1, this.batch >> 1) : this.batch;
    }
    return value;
  }

  /**
   * A step over as many frames as it takes: as many layers a frame as the frame rate allows.
   * `calm` is what a frame takes while the model rests, in milliseconds. Where that is long
   * already the model may take its share on top, or it would never get a turn.
   */
  async pace(tokens, want) {
    const walk = this.walk(tokens, want);
    for (;;) {
      if (this.left <= 0) {
        const now = await new Promise(requestAnimationFrame), took = now - this.frame;
        const slow = took > Math.max(24, this.calm * 2);
        // The first frame after a rest says nothing about the model.
        if (this.frame) this.budget = Math.min(90, Math.max(tokens.length > 1 ? 1 : 4, slow ? this.budget * 0.85 : this.budget + 1));
        this.frame = now;
        this.left = Math.floor(this.budget);
      }
      const { done, value } = walk.next();
      if (done) return value;
      this.left--;
    }
  }

  /** Takes the context back from whatever else is drawn with it. */
  #ready() {
    const gl = this.gl;
    gl.bindVertexArray(this.corners);
    for (const state of [gl.DEPTH_TEST, gl.STENCIL_TEST, gl.BLEND, gl.CULL_FACE]) gl.disable(state);
    gl.colorMask(true, true, true, true);
  }

  #run(name, target, uniforms, viewport) {
    const gl = this.gl, program = this.programs[name];
    gl.useProgram(program.handle);
    gl.bindFramebuffer(gl.FRAMEBUFFER, target.framebuffer);
    const [x, y, width, height] = viewport || [0, 0, target.width, target.height];
    gl.viewport(x, y, width, height);
    let unit = 0;
    for (const [key, value] of Object.entries(uniforms)) {
      const at = program.uniforms[key];
      if (!at) continue;
      if (value instanceof WebGLTexture) {
        gl.activeTexture(gl.TEXTURE0 + unit);
        gl.bindTexture(gl.TEXTURE_2D, value);
        gl.uniform1i(at.location, unit++);
      } else if (Array.isArray(value)) gl.uniform1iv(at.location, value);
      else if (at.type === gl.FLOAT) gl.uniform1f(at.location, value);
      else gl.uniform1i(at.location, value);
    }
    gl.drawArrays(gl.TRIANGLES, 0, 3);
  }

  #program(fragment) {
    const gl = this.gl, handle = gl.createProgram();
    for (const [type, source] of [[gl.VERTEX_SHADER, VERTEX], [gl.FRAGMENT_SHADER, fragment]]) {
      const shader = gl.createShader(type);
      gl.shaderSource(shader, source);
      gl.compileShader(shader);
      if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(shader));
      gl.attachShader(handle, shader);
    }
    gl.bindAttribLocation(handle, 0, "corner");
    gl.linkProgram(handle);
    if (!gl.getProgramParameter(handle, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(handle));
    const uniforms = {};
    for (let i = 0; i < gl.getProgramParameter(handle, gl.ACTIVE_UNIFORMS); i++) {
      const info = gl.getActiveUniform(handle, i);
      uniforms[info.name.replace("[0]", "")] = { location: gl.getUniformLocation(handle, info.name), type: info.type };
    }
    return { handle, uniforms };
  }

  #texture(width, height, internal, format, type, data) {
    const gl = this.gl, texture = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, texture);
    gl.texImage2D(gl.TEXTURE_2D, 0, internal, width, height, 0, format, type, data);
    for (const key of [gl.TEXTURE_MIN_FILTER, gl.TEXTURE_MAG_FILTER]) gl.texParameteri(gl.TEXTURE_2D, key, gl.NEAREST);
    for (const key of [gl.TEXTURE_WRAP_S, gl.TEXTURE_WRAP_T]) gl.texParameteri(gl.TEXTURE_2D, key, gl.CLAMP_TO_EDGE);
    return texture;
  }
}

/** Byte-level BPE, the vocabulary the model was trained with. */
export class Tokenizer {
  constructor({ vocab, merges, samples }) {
    this.vocab = vocab;
    this.samples = samples;
    this.ids = new Map(vocab.map((piece, id) => [piece, id]));
    this.rank = new Map(merges.map((pair, i) => [pair, i]));
    // Every byte has a printable stand-in character in the vocabulary.
    const printable = b => (b >= 33 && b <= 126) || (b >= 161 && b <= 172) || (b >= 174 && b <= 255);
    this.byteChar = [];
    this.charByte = new Map();
    for (let b = 0, extra = 0; b < 256; b++) {
      const char = String.fromCharCode(printable(b) ? b : 256 + extra++);
      this.byteChar[b] = char;
      this.charByte.set(char, b);
    }
    this.cache = new Map();
  }

  encode(text) {
    const out = [];
    for (const chunk of text.split(/(\d)/)) {
      for (const [word] of chunk.matchAll(/'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+/gu)) {
        out.push(...this.#word(word));
      }
    }
    return out;
  }

  /** The bytes a token stands for. */
  bytes(id) {
    return Uint8Array.from(this.vocab[id] ?? "", char => this.charByte.get(char) ?? 63);
  }

  #word(word) {
    let ids = this.cache.get(word);
    if (ids) return ids;
    let parts = Array.from(new TextEncoder().encode(word), b => this.byteChar[b]);
    while (parts.length > 1) {
      let best = Infinity, at = -1;
      for (let i = 0; i < parts.length - 1; i++) {
        const rank = this.rank.get(parts[i] + " " + parts[i + 1]);
        if (rank !== undefined && rank < best) { best = rank; at = i; }
      }
      if (at < 0) break;
      const a = parts[at], b = parts[at + 1], merged = [];
      for (let i = 0; i < parts.length; i++) {
        if (i < parts.length - 1 && parts[i] === a && parts[i + 1] === b) { merged.push(a + b); i++; }
        else merged.push(parts[i]);
      }
      parts = merged;
    }
    ids = parts.map(piece => this.ids.get(piece) ?? 0);
    this.cache.set(word, ids);
    return ids;
  }
}

/** A conversation: keeps the history and drops the oldest turns when the context fills. */
export class Chat {
  constructor(huci, { temperature = 0.3, maxTokens = 60 } = {}) {
    Object.assign(this, { huci, temperature, maxTokens, turns: [] });
  }

  /** Feeds a user line and yields the reply token by token. */
  async *say(text) {
    const { huci } = this, encode = t => huci.tokenizer.encode(t);
    text = text.replace(/[^\x20-\x7e]/g, "").slice(0, 80).trim() || "?";
    const turn = (role, content) => [IM_START, ...encode(role + "\n" + content), IM_END, ...encode("\n")];
    const open = [IM_START, ...encode("assistant\n")];
    const fresh = [...turn("user", text), ...open];
    let token;
    huci.frame = 0;
    if (this.turns.length === 0 || huci.room < fresh.length + this.maxTokens + 2) {
      // Start over with as much recent history as fits.
      await this.ready();
      let ids;
      do {
        ids = [...this.turns.flatMap((t, i) => turn(i % 2 ? "assistant" : "user", t)), ...fresh];
      } while (ids.length + this.maxTokens + 2 > huci.room && this.turns.splice(0, 2).length);
      token = await huci.feed(ids, this.temperature);
    } else {
      token = await huci.feed(fresh, this.temperature);
    }
    this.turns.push(text);
    const decoder = new TextDecoder();
    let answer = "";
    for (let n = 0; n < this.maxTokens; n++) {
      if (token <= IM_END) break;
      const piece = decoder.decode(huci.tokenizer.bytes(token), { stream: true });
      answer += piece;
      yield piece;
      token = await huci.pace([token], this.temperature);
    }
    await huci.feed([IM_END, ...encode("\n")]);
    this.turns.push(answer.trim());
  }

  /** Goes back to the system line, which every conversation starts with and which is fed only once. */
  async ready() {
    const { huci } = this;
    if (!huci.kept) {
      huci.reset();
      await huci.feed([IM_START, ...huci.tokenizer.encode("system\n" + huci.system), IM_END, ...huci.tokenizer.encode("\n")]);
      huci.kept = huci.position;
    }
    huci.position = huci.kept;
  }
}
