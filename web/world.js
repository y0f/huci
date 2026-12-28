// The world around Huci: the meadow of manga-world, walked through in the browser. Drawn in the
// same WebGL context the model runs in, so the sheets on the line read the model's own textures.
import { sources } from './world-shaders.js';

const canvas = document.getElementById('gl');
export const gl = canvas.getContext('webgl2', {
  antialias: true,
  stencil: true,
  alpha: false,
  powerPreference: 'high-performance',
});
export const touch = matchMedia('(pointer: coarse)').matches,
  NEAR = touch ? 8 : 13;
const { sin, cos, min, max, abs, floor, hypot, exp, PI } = Math;
const clamp = (x, a = 0, b = 1) => min(max(x, a), b),
  mix = (a, b, t) => a + (b - a) * t,
  fract = (x) => x - floor(x);
const smooth = (a, b, x) => {
    const t = clamp((x - a) / (b - a));
    return t * t * (3 - 2 * t);
  },
  toward = (a, b, step) => a + clamp(b - a, -step, step);

// ---- matrices: column by column, left-handed like Unity, z is forward
const IDENTITY = [1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
const multiply = (a, b) => {
  const o = Array(16);
  for (let c = 0; c < 4; c++)
    for (let r = 0; r < 4; r++)
      o[c * 4 + r] = a[r] * b[c * 4] + a[r + 4] * b[c * 4 + 1] + a[r + 8] * b[c * 4 + 2] + a[r + 12] * b[c * 4 + 3];
  return o;
};
const move = (x, y, z, s = 1) => [s, 0, 0, 0, 0, s, 0, 0, 0, 0, s, 0, x, y, z, 1];
const turnX = (a) => [1, 0, 0, 0, 0, cos(a), sin(a), 0, 0, -sin(a), cos(a), 0, 0, 0, 0, 1];
const turnY = (a) => [cos(a), 0, -sin(a), 0, 0, 1, 0, 0, sin(a), 0, cos(a), 0, 0, 0, 0, 1];
const turnZ = (a) => [cos(a), sin(a), 0, 0, -sin(a), cos(a), 0, 0, 0, 0, 1, 0, 0, 0, 0, 1];
const inside = (m, p, w = 1) => {
  const d = [p[0] - w * m[12], p[1] - w * m[13], p[2] - w * m[14]];
  return [0, 4, 8].map((c) => d[0] * m[c] + d[1] * m[c + 1] + d[2] * m[c + 2]);
}; // into the space of a box

// ---- loading
function program([vertex, fragment]) {
  const p = gl.createProgram();
  for (const [type, text] of [
    [gl.VERTEX_SHADER, vertex],
    [gl.FRAGMENT_SHADER, fragment],
  ]) {
    const s = gl.createShader(type);
    gl.shaderSource(s, text);
    gl.compileShader(s);
    gl.attachShader(p, s);
  }
  gl.linkProgram(p);
  return p;
}
function finish(p) {
  if (!gl.getProgramParameter(p, gl.LINK_STATUS))
    throw new Error(
      gl.getProgramInfoLog(p) ||
        gl
          .getAttachedShaders(p)
          .map((s) => gl.getShaderInfoLog(s))
          .join('\n'),
    );
  const u = {};
  for (let i = gl.getProgramParameter(p, gl.ACTIVE_UNIFORMS) - 1; i >= 0; i--) {
    const a = gl.getActiveUniform(p, i);
    u[a.name] = { at: gl.getUniformLocation(p, a.name), type: a.type };
  }
  return { p, u, frame: -1 };
}
function texture(filter, wrapS, wrapT = wrapS) {
  const t = gl.createTexture();
  gl.bindTexture(gl.TEXTURE_2D, t);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, filter);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, wrapS);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, wrapT);
  return t;
}
const target = (t) => {
  const f = gl.createFramebuffer();
  gl.bindFramebuffer(gl.FRAMEBUFFER, f);
  gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t, 0);
  return f;
};
async function load(name) {
  const r = await fetch(name);
  if (!r.ok) throw new Error(`${name}: ${r.status}`);
  return r;
}
const picture = async (name, imageOrientation) =>
  createImageBitmap(await (await load(name)).blob(), {
    premultiplyAlpha: 'none',
    colorSpaceConversion: 'none',
    imageOrientation,
  });
async function unpackWorld() {
  const data = await new Response(
      (await load('world.gz')).body.pipeThrough(new DecompressionStream('gzip')),
    ).arrayBuffer(),
    size = new DataView(data).getUint32(0, true);
  return { list: JSON.parse(new TextDecoder().decode(new Uint8Array(data, 4, size))), data: data.slice(4 + size) };
}

let programs,
  list,
  meshes,
  things,
  meadow,
  prints,
  clouds,
  noise,
  airs,
  sheets,
  round,
  blank,
  model = null,
  turn = 0;
async function setup() {
  const linked = Object.entries(sources).map(([name, s]) => [name, program(s)]);
  const [world, ...pictures] = await Promise.all([
    unpackWorld(),
    picture('clouds0.webp', 'none'),
    picture('clouds1.webp', 'none'),
    ...['sign.webp', 'timetable.webp', 'sounds.webp', 'letters.png'].map((n) => picture(n, 'flipY')),
  ]);
  programs = Object.fromEntries(linked.map(([name, p]) => [name, finish(p)]));
  list = world.list;
  // The board to type on is part of the page here.
  list.things = list.things.filter((t) => t.name !== 'Post');
  list.walls = list.walls.filter((w) => w.kind || w.on || hypot(w.m[12] - 3.56, w.m[14] + 4.47) > 0.1);
  // The cat turns as a whole, and its head on top of that.
  const cat = list.things.find((t) => t.name === 'Cat'),
    { up } = list.movers.head;
  list.movers.cat = { on: '', up: IDENTITY, at: cat.m.slice(12, 15) };
  list.movers.head.up = [...up.slice(0, 12), ...up.slice(12, 15).map((v, i) => v - cat.m[12 + i]), 1];
  list.movers.head.on = cat.on = 'cat';
  cat.m = [...cat.m.slice(0, 12), 0, 0, 0, 1];
  const buffer = gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
  gl.bufferData(gl.ARRAY_BUFFER, world.data, gl.STATIC_DRAW);
  meshes = list.meshes.map(([at, , index, count, wide]) => {
    const vao = gl.createVertexArray();
    gl.bindVertexArray(vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    [
      [3, gl.FLOAT, false, 0],
      [3, gl.BYTE, true, 12],
      [4, gl.UNSIGNED_BYTE, true, 16],
      [4, gl.FLOAT, false, 20],
    ].forEach(([n, type, norm, off], i) => {
      gl.enableVertexAttribArray(i);
      gl.vertexAttribPointer(i, n, type, norm, 36, at + off);
    });
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, gl.createBuffer());
    gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, new Uint8Array(world.data, index, count * (wide ? 4 : 2)), gl.STATIC_DRAW);
    return { vao, count, type: wide ? gl.UNSIGNED_INT : gl.UNSIGNED_SHORT };
  });
  meadow = list.meadow.map(([at, few, all, ...box]) => {
    const vao = gl.createVertexArray();
    gl.bindVertexArray(vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    for (const i of [0, 1]) {
      gl.enableVertexAttribArray(i);
      gl.vertexAttribPointer(i, 4, gl.HALF_FLOAT, false, 16, at + i * 8);
      gl.vertexAttribDivisor(i, 1);
    }
    return { vao, few, all, lo: box.slice(0, 3), hi: box.slice(3) };
  });
  gl.bindVertexArray(null);
  things = Object.groupBy
    ? Object.groupBy(list.things, (t) => t.mat)
    : list.things.reduce((o, t) => ((o[t.mat] ??= []).push(t), o), {});
  sheets = list.things.filter((t) => t.mat.startsWith('layer '));
  round = [['Girl', 0.45], ['Stone', 0.8]].map(([name, r]) => {
    const { m } = list.things.find((t) => t.name === name);
    return [m[12], m[14], r];
  });
  for (const w of list.walls) if (w.kind) w.trigger = true;

  gl.disable(gl.DEPTH_TEST);
  clouds = pictures.slice(0, 2).map((p) => {
    const sheet = texture(gl.NEAREST, gl.CLAMP_TO_EDGE);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, p);
    p.close();
    const t = texture(gl.LINEAR_MIPMAP_LINEAR, gl.REPEAT, gl.CLAMP_TO_EDGE);
    gl.texStorage2D(gl.TEXTURE_2D, 11, gl.RGBA8, 4096, 1024);
    const f = target(t);
    gl.viewport(0, 0, 4096, 1024);
    gl.useProgram(programs.unpack.p);
    gl.bindTexture(gl.TEXTURE_2D, sheet);
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    gl.bindTexture(gl.TEXTURE_2D, t);
    gl.generateMipmap(gl.TEXTURE_2D);
    gl.deleteTexture(sheet);
    gl.deleteFramebuffer(f);
    return t;
  });
  const sharp = gl.getExtension('EXT_texture_filter_anisotropic');
  prints = Object.fromEntries(
    ['sign', 'timetable', 'sounds', 'letters'].map((name, i) => {
      const t = texture(gl.LINEAR_MIPMAP_LINEAR, gl.CLAMP_TO_EDGE);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, gl.RGBA, gl.UNSIGNED_BYTE, pictures[i + 2]);
      gl.generateMipmap(gl.TEXTURE_2D);
      if (sharp) gl.texParameterf(gl.TEXTURE_2D, sharp.TEXTURE_MAX_ANISOTROPY_EXT, 8);
      return [name, t];
    }),
  );
  let seed = 1;
  const random = () => {
    seed = (seed * 48271) % 2147483647;
    return seed / 2147483647;
  };
  blank = texture(gl.NEAREST, gl.CLAMP_TO_EDGE);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
  gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA32F, 240, 32, 0, gl.RGBA, gl.FLOAT, null);
  noise = texture(gl.LINEAR, gl.REPEAT);
  gl.texImage2D(gl.TEXTURE_2D, 0, gl.R16F, 256, 256, 0, gl.RED, gl.FLOAT, Float32Array.from({ length: 65536 }, random));
  const wind = gl.getExtension('EXT_color_buffer_float') || gl.getExtension('EXT_color_buffer_half_float');
  airs = [0, 1].map(() => {
    const t = texture(gl.LINEAR, gl.CLAMP_TO_EDGE);
    gl.texImage2D(
      gl.TEXTURE_2D,
      0,
      gl.RG16F,
      128,
      128,
      0,
      gl.RG,
      gl.FLOAT,
      new Float32Array(32768).map((_, i) => (i % 2 ? 0 : -0.34)),
    );
    return { t, f: wind ? target(t) : null };
  });
}

// ---- the train, the hours and the wind (Line.cs)
const CYCLE = 72,
  ARRIVE = 14,
  LEAVE = 42,
  GONE = 56,
  TURN = 64,
  FAR = 150,
  HALT = -13,
  TOP = (3 * FAR) / ARRIVE;
const hourNow = new Date().getHours();
export const night = hourNow >= 20 || hourNow < 6; // the timetable by the station changes it
let clock = 3,
  time = 0,
  t = 0,
  chosen = night ? 2 : 0,
  still = false,
  wind = 1,
  hours,
  train = { x: 0, v: 0, open: 0, moving: true },
  mark = 0,
  gust = [0, 0, 0],
  swing = 0,
  swingSpeed = 0,
  look = [0, 0],
  facing = PI,
  clack = 0,
  flash = [0, 0, 0, 0],
  lastSlot = -1,
  made = 0;
const one = (i) => [+(i === 0), +(i === 1), +(i === 2)],
  shells = Array.from({ length: 8 }, () => ({ age: 9 })),
  words = [];

function ride(dt) {
  const turns = floor(clock / CYCLE),
    p = clock - turns * CYCLE;
  let x,
    v = -TOP,
    open = 0;
  if (p < ARRIVE) {
    const k = 1 - p / ARRIVE;
    x = HALT + FAR * k ** 3;
    v *= k * k;
  } else if (p < LEAVE) {
    x = HALT;
    v = 0;
    open = smooth(0, 1.6, min(p - ARRIVE - 0.5, LEAVE - 1 - p));
  } else if (p < GONE) {
    const k = (p - LEAVE) / ARRIVE;
    x = HALT - FAR * k ** 3;
    v *= k * k;
  } else x = p < TURN ? HALT - FAR - TOP * (p - GONE) : HALT + FAR + TOP * (CYCLE - p);
  const moving = p < ARRIVE - 0.05 || p > LEAVE - 0.05;
  if (moving && !train.moving) boarded();
  train = { x, v, open, moving };
  const s = smooth(60, 68, p),
    a = turns % 3,
    aim = chosen >= 0 ? one(chosen) : one(a).map((k, i) => mix(k, one((a + 1) % 3)[i], s)),
    hour = chosen >= 0 ? chosen : a === 2 ? 2 * (1 - s) : a + s;
  hours = hours ? hours.map((h, i) => mix(h, aim[i], 1 - exp(-dt * 1.4))) : aim;
  mark = mix(mark, (hour - 1) * 0.4242, 1 - exp(-dt * 4));
  if (v < -4 && p < GONE && time > clack && hours[2] < 0.5 && x < 40 && x > -50) {
    say(0, [clamp(x + 11, -16, 16), 5.3, 13], 1.5);
    clack = time + 2.2;
  }
}
function say(row, at, size) {
  if (words.length > 5) words.shift();
  words.push({ row, at, size, age: 0 });
}
function launch(at, number) {
  const s = shells.reduce((a, b) => (b.age > a.age ? b : a));
  if (s.age < 2.2) return;
  made++;
  const kind = [0, 1, 0, 3, 0, 2][number % 6],
    z = [at[0], 0, at[2] - 6].map((k, _, a) => k / hypot(...a)); // it faces the hill
  Object.assign(s, {
    age: -0.95,
    kind,
    at,
    seed: (number % 97) + 1,
    grey: 0.35 + 0.15 * (number % 4),
    m: [z[2], 0, -z[0], 0, 0, 1, 0, 0, z[0], 0, z[2], 0, ...at, 1],
  });
}
function fireworks(dt) {
  const slot = floor(clock / 3.2);
  if (slot !== lastSlot) {
    lastSlot = slot;
    if (hours[2] > 0.9 && fract(slot * 0.4142) < 0.8)
      launch([(fract(slot * 0.61803) - 0.6) * 46, 17 + fract(slot * 0.75488) * 11, 52], slot);
  }
  let glow = max(0, (flash[4] || 0) - dt * (0.6 + (flash[4] || 0) * 2.2));
  for (const s of shells) {
    if (s.age > 8) continue;
    const before = s.age;
    s.age += dt;
    if (s.age > 4.6) {
      s.age = 9;
      continue;
    }
    const k = s.kind,
      willow = k === 1;
    if (before < 0 && s.age >= 0) {
      glow = 1;
      flash = s.at.slice();
      say(k === 3 ? 3 : willow ? 2 : 1, [s.at[0] * 0.8 + 5.5, s.at[1] * 0.8 + 1, s.at[2] * 0.8], willow ? 2.8 : 4);
    }
  }
  flash[4] = glow;
  flash[3] = glow * hours[2] * 0.5;
}
function press(key) {
  if (key === 5) {
    onpoke();
  } else if (key === 4) still = !still;
  else chosen = key === 3 ? -1 : key;
}

// ---- where things are
let places = {};
function world(name) {
  if (!name) return IDENTITY;
  if (places[name]) return places[name];
  const {
    on,
    up,
    at: [x, y, z],
  } = list.movers[name];
  const own = {
    train: () => move(train.x, 0, 0),
    leavesA: () => move(-0.54 * train.open, 0, 0),
    leavesB: () => move(0.54 * train.open, 0, 0),
    cat: () => multiply(move(x, y, z), turnY(facing)),
    marker: () => move(mark, y, z),
    plate: () => multiply(move(x, y, z), multiply(turnX(swing * -0.698), turnZ(swing))),
    head: () => multiply(move(x, y, z), multiply(turnY(look[0]), turnX(look[1]))),
  }[name]();
  return (places[name] = multiply(multiply(world(on), up), own));
}
const matrix = (o) => (o.on ? multiply(world(o.on), o.m) : o.m);
function ground(x, z) {
  const g =
    (1 + 0.34 * smooth(-5, 3, x) + 0.1 * sin(x * 0.7 + 1)) * smooth(-3.6, 2.4, z) -
    0.3 * smooth(4, 10, z) +
    0.55 * exp(-((x + 8) ** 2 + (z - 16) ** 2) / 40);
  return g * (1 - smooth(0.68, 1, (abs(x / 25) ** 4 + abs((z - 7) / 17) ** 4) ** 0.25)) - 0.12;
}
function hit(box, from, way) {
  // distance along a ray, or -1
  const m = matrix(box),
    o = inside(m, from),
    d = inside(m, way, 0);
  let a = 0,
    b = 1e9;
  for (let i = 0; i < 3; i++) {
    const k = 1 / (d[i] || 1e-9),
      p = (-box.half[i] - o[i]) * k,
      q = (box.half[i] - o[i]) * k;
    a = max(a, min(p, q));
    b = min(b, max(p, q));
  }
  return a <= b ? a : -1;
}

// ---- you
const me = { at: [0, 0, -10], yaw: 0, pitch: -0.08, fall: 0, speed: [0, 0], seat: null },
  keys = new Set(),
  pointers = new Map();
let stick = [0, 0],
  aspect = 1,
  lens = 1;
const eye = () => {
  if (!me.seat) return [me.at[0], me.at[1] + 1.6, me.at[2]];
  const m = matrix(me.seat);
  return [m[12], m[13] + 0.47, m[14]];
};
function walk(dt) {
  const down = (...k) => +k.some((c) => keys.has(c));
  let x = down('KeyD', 'ArrowRight') - down('KeyA', 'ArrowLeft') + stick[0],
    z = down('KeyW', 'ArrowUp') - down('KeyS', 'ArrowDown') + stick[1];
  const l = max(1, hypot(x, z)),
    pace = (down('ShiftLeft', 'ShiftRight') ? 4.6 : 2.6) / l;
  if (me.seat) {
    if (x || z) {
      if (train.moving) return;
      const m = matrix(me.seat);
      me.at = [m[12] + m[8] * 0.62, 1.25, m[14] + m[10] * 0.62];
      me.seat = null;
    } else return;
  }
  const s = sin(me.yaw),
    c = cos(me.yaw),
    want = [(x * c + z * s) * pace, (z * c - x * s) * pace],
    k = 1 - exp(-dt * 12),
    at = me.at,
    old = [at[0], at[2]];
  me.speed = me.speed.map((v, i) => mix(v, want[i], k));
  at[0] += me.speed[0] * dt;
  at[2] += me.speed[1] * dt;
  const solid = list.walls.filter((w) => !w.trigger && !(w.on === 'train' && train.moving));
  let floorY = max(ground(at[0], -at[2]), -0.12);
  for (const w of solid) {
    const m = matrix(w),
      h = w.half;
    if (hypot(at[0] - m[12], at[2] - m[14]) > hypot(...h) + 1) continue;
    for (const y of [0.7, 1.4]) {
      const p = inside(m, [at[0], at[1] + y, at[2]]),
        d = p.map((v, i) => v - clamp(v, -h[i], h[i])),
        far = hypot(...d);
      if (far < 0.24 && far > 1e-5) {
        const push = (0.24 - far) / far;
        at[0] += (d[0] * m[0] + d[1] * m[4] + d[2] * m[8]) * push;
        at[2] += (d[0] * m[2] + d[1] * m[6] + d[2] * m[10]) * push;
      }
    }
    const from = hit(w, [at[0], at[1] + 0.5, at[2]], [0, -1, 0]);
    if (from > 0) floorY = max(floorY, at[1] + 0.5 - from);
  }
  for (const [x, z, r] of round) {
    const dx = at[0] - x,
      dz = at[2] - z,
      far = hypot(dx, dz);
    if (far < r && far > 1e-5) {
      at[0] = x + (dx / far) * r;
      at[2] = z + (dz / far) * r;
    }
  } // the girl, the stone
  at[0] = clamp(at[0], -158, 158);
  at[2] = clamp(at[2], -158, 158);
  me.fall -= 9.8 * dt;
  at[1] += me.fall * dt;
  const landed = at[1] <= floorY + 0.02;
  if (landed || (me.fall <= 0 && at[1] < floorY + 0.3 && me.fall > -1)) {
    at[1] = at[1] < floorY ? mix(at[1], floorY, 1 - exp(-dt * 18)) : floorY;
    me.fall = keys.has('Space') ? 3.2 : 0;
  }
}
function sit(seat) {
  const m = matrix(seat);
  me.seat = seat;
  me.yaw = Math.atan2(m[8], m[10]);
  me.pitch = 0;
  me.speed = [0, 0];
}
function boarded() {
  // whoever still stands in the train when it leaves gets the nearest seat
  const [x, y, z] = me.at;
  if (me.seat || y < 1 || z < 12.3 || z > 15.3 || x < train.x || x > train.x + 35.8) return;
  const far = (w) => hypot(matrix(w)[12] - x, matrix(w)[14] - z);
  sit(list.walls.filter((w) => w.kind === 'seat').reduce((a, b) => (far(b) < far(a) ? b : a)));
}
function act(px, py) {
  // a click: a button, the cat, a seat, or the air itself
  const x = ((px / innerWidth) * 2 - 1) * lens * aspect,
    y = (1 - (py / innerHeight) * 2) * lens,
    m = multiply(turnY(me.yaw), turnX(me.pitch)),
    l = hypot(x, y, 1),
    d = [0, 1, 2].map((i) => (m[i] * x + m[i + 4] * y + m[i + 8]) / l),
    from = eye();
  let best = null,
    near = 6;
  for (const w of list.walls)
    if (w.trigger && !(w.kind === 'seat' && train.moving)) {
      const far = hit(w, from, d);
      if (far >= 0 && far < near) {
        near = far;
        best = w;
      }
    }
  if (best) {
    if (best.kind === 'seat') sit(best);
    else press(+best.kind.slice(3));
    return;
  }
  const flat = max(hypot(d[0], d[2]), 0.25);
  if (hours[2] > 0.5) {
    if (d[1] > 0.1)
      launch(
        [from[0] + (d[0] * 58) / flat, clamp(from[1] + (d[1] * 58) / flat, 11, 46), from[2] + (d[2] * 58) / flat],
        made,
      );
  } else if (wind > 0.5 && d[1] < 0.5) {
    const at = from.map((v, i) => v + (d[i] * 3.2) / flat);
    at[1] = max(at[1], 0.6);
    gust = [at[0], at[2], 1];
    say(4, [at[0], at[1] + 0.4, at[2]], 0.42);
  }
}
addEventListener('keydown', (e) => {
  if (e.ctrlKey || e.metaKey || e.altKey || e.target.closest?.('input, button, a')) return;
  if (/^(Arrow|Space)/.test(e.code)) e.preventDefault();
  keys.add(e.code);
});
addEventListener('keyup', (e) => keys.delete(e.code));
addEventListener('blur', () => keys.clear());
addEventListener('focusin', () => keys.clear());
canvas.addEventListener('pointerdown', (e) => {
  if (e.button) return;
  canvas.focus();
  canvas.setPointerCapture(e.pointerId);
  const walks = e.pointerType === 'touch' && e.clientX < innerWidth / 2 && ![...pointers.values()].some((p) => p.walks);
  pointers.set(e.pointerId, { x: e.clientX, y: e.clientY, x0: e.clientX, y0: e.clientY, walks, far: 0 });
});
canvas.addEventListener('pointermove', (e) => {
  const p = pointers.get(e.pointerId);
  if (!p) return;
  const dx = e.clientX - p.x,
    dy = e.clientY - p.y;
  p.x = e.clientX;
  p.y = e.clientY;
  p.far = max(p.far, hypot(p.x - p.x0, p.y - p.y0));
  if (p.walks) {
    if (p.far > 8) stick = [clamp((p.x - p.x0) / 60, -1, 1), clamp((p.y0 - p.y) / 60, -1, 1)];
  } else {
    const k = ((2 * lens) / innerHeight) * (e.pointerType === 'touch' ? 1.6 : 1.2);
    me.yaw -= dx * k;
    me.pitch = clamp(me.pitch - dy * k, -1.5, 1.5);
  }
});
for (const type of ['pointerup', 'pointercancel'])
  canvas.addEventListener(type, (e) => {
    const p = pointers.get(e.pointerId);
    if (!p) return;
    pointers.delete(e.pointerId);
    if (p.walks) stick = [0, 0];
    if (type === 'pointerup' && p.far < 6 && hours) act(e.clientX, e.clientY);
  });

// ---- drawing
let shared = {},
  frame = 0,
  scale = min(devicePixelRatio, 2),
  slow = 0;
function set(program, values) {
  for (const name in values) {
    const u = program.u[name];
    if (!u) continue;
    const v = values[name];
    switch (u.type) {
      case gl.FLOAT:
        gl.uniform1f(u.at, v);
        break;
      case gl.FLOAT_VEC2:
        gl.uniform2fv(u.at, v);
        break;
      case gl.FLOAT_VEC3:
        gl.uniform3fv(u.at, v);
        break;
      case gl.FLOAT_VEC4:
        gl.uniform4fv(u.at, v);
        break;
      case gl.FLOAT_MAT4:
        gl.uniformMatrix4fv(u.at, false, v);
        break;
      default:
        gl.uniform1i(u.at, v);
    }
  }
}
function use(name, values) {
  const p = programs[name];
  gl.useProgram(p.p);
  if (p.frame !== frame) {
    p.frame = frame;
    set(p, shared);
  }
  set(p, values);
  return p;
}
function draw(mesh) {
  const m = meshes[mesh];
  gl.bindVertexArray(m.vao);
  gl.drawElements(gl.TRIANGLES, m.count, m.type, 0);
}
const each = (mat, p) => {
  for (const o of things[mat]) {
    set(p, { uModel: matrix(o) });
    draw(o.mesh);
  }
};
const bind = (unit, t) => {
  gl.activeTexture(gl.TEXTURE0 + unit);
  gl.bindTexture(gl.TEXTURE_2D, t);
};
const cull = (side) => {
  if (side) {
    gl.enable(gl.CULL_FACE);
    gl.cullFace(side);
  } else gl.disable(gl.CULL_FACE);
};
const seen = (m, { lo, hi }) => {
  const out = [1, 1, 1, 1, 1];
  for (let i = 0; i < 8; i++) {
    const p = [i & 1 ? lo[0] - 1 : hi[0] + 1, i & 2 ? lo[1] - 1 : hi[1] + 1, i & 4 ? lo[2] - 1 : hi[2] + 1],
      [x, y, , w] = [0, 1, 2, 3].map((r) => m[r] * p[0] + m[r + 4] * p[1] + m[r + 8] * p[2] + m[r + 12]);
    [x > w, x < -w, y > w, y < -w, w < 0].forEach((o, k) => (out[k] &= o));
  }
  return !out.some(Boolean);
};

function render(dt) {
  const w = max(1, Math.round(canvas.clientWidth * scale)),
    h = max(1, Math.round(canvas.clientHeight * scale));
  if (canvas.width !== w || canvas.height !== h) {
    canvas.width = w;
    canvas.height = h;
  }
  aspect = w / h;
  lens = aspect < 1 ? 0.85 : 0.6;
  const from = eye(),
    n = 0.05,
    f = 1200,
    projection = [
      1 / lens / aspect,
      0,
      0,
      0,
      0,
      1 / lens,
      0,
      0,
      0,
      0,
      (f + n) / (f - n),
      1,
      0,
      0,
      (-2 * f * n) / (f - n),
      0,
    ];
  const view = multiply(
      multiply(projection, multiply(turnX(-me.pitch), turnY(-me.yaw))),
      move(-from[0], -from[1], -from[2]),
    ),
    feet = me.seat ? [0, 99, 0] : me.at;
  shared = {
    uView: view,
    uEye: from,
    uHour: [...hours, wind],
    uFlash: flash.slice(0, 4),
    uFeet: [...feet, hypot(...me.speed)],
    uPush: me.speed,
    uT: t,
    uTime: time,
    uPixel: (2 * lens) / h,
    uNear: NEAR,
    uRay: [(lens * aspect) ** 2, lens ** 2],
    uNoise: 0,
    uAir: 1,
    uCloudA: 2,
    uCloudB: 3,
    uPrint: 4,
    uSelf: 4,
    uModel: IDENTITY,
  };
  frame++;

  gl.disable(gl.DEPTH_TEST);
  gl.disable(gl.STENCIL_TEST);
  gl.disable(gl.BLEND);
  cull();
  gl.colorMask(true, true, true, true);
  gl.bindVertexArray(null);
  bind(0, noise);
  if (airs[0].f) {
    const next = airs[1 - turn];
    bind(1, null);
    bind(4, airs[turn].t);
    gl.bindFramebuffer(gl.FRAMEBUFFER, next.f);
    gl.viewport(0, 0, 128, 128);
    use('air', { uDt: dt, uTrain: [train.x, train.x + 35.8, 13.9, train.v], uGust: [...gust, 0] });
    gl.drawArrays(gl.TRIANGLES, 0, 3);
    turn = 1 - turn;
  }
  bind(1, airs[turn].t);
  bind(2, clouds[0]);
  bind(3, clouds[1]);
  bind(4, prints.sign);
  gl.bindFramebuffer(gl.FRAMEBUFFER, null);
  gl.viewport(0, 0, w, h);
  gl.depthMask(true);
  gl.clearDepth(1);
  gl.clearStencil(0);
  gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT | gl.STENCIL_BUFFER_BIT);
  gl.enable(gl.DEPTH_TEST);
  gl.depthFunc(gl.LEQUAL);
  gl.frontFace(gl.CW);

  // what is solid
  cull(gl.BACK);
  each('Body', use('body', { uGrow: 0, uRim: 0 }));
  each('cat', use('body', { uGrow: 0, uRim: 0.0045 }));
  each('Solid', use('solid', { uFlip: 1 }));
  for (const name of ['sign', 'timetable']) {
    bind(4, prints[name]);
    each(name, use('paper', { uKind: 0 }));
  }
  cull(gl.FRONT);
  each('Body', use('body', { uGrow: 1 }));
  each('cat', use('body', { uGrow: 1 }));
  each('cat', use('body', { uGrow: 2, uRim: 0.0045 })); // a white line, so it reads against dark tones
  cull();
  each('ink', use('ink'));
  bind(5, prints.letters);
  const print = use('sheet', { uStore: 4, uLetters: 5, uNow: model ? model.layer : -10, uPosition: model ? model.position : 0 });
  for (const o of sheets) {
    const layer = +o.mat.slice(6);
    bind(4, model?.t.store[layer]?.texture ?? blank);
    set(print, { uModel: o.m, uLayer: layer });
    draw(o.mesh);
  }
  for (const near of [true, false]) {
    use('grass', { uParts: near ? 4 : 2 });
    for (const c of meadow) {
      const far = hypot(...from.map((v, i) => v - clamp(v, c.lo[i], c.hi[i])));
      if (far < NEAR !== near || !seen(view, c)) continue;
      gl.bindVertexArray(c.vao);
      gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, near ? 9 : 5, near ? c.all : c.few);
    }
  }
  gl.enable(gl.SAMPLE_ALPHA_TO_COVERAGE);
  each('Flowers', use('flowers'));
  gl.disable(gl.SAMPLE_ALPHA_TO_COVERAGE);
  cull(gl.BACK);
  each('Hill', use('hill'));
  cull();
  // the sea, what it mirrors, its crests, its depth
  gl.enable(gl.STENCIL_TEST);
  gl.stencilOp(gl.KEEP, gl.KEEP, gl.REPLACE);
  gl.stencilFunc(gl.ALWAYS, 2, 255);
  gl.depthMask(false);
  each('Water', use('sea', { uTop: 0 }));
  gl.stencilFunc(gl.EQUAL, 2, 255);
  gl.depthMask(true);
  cull(gl.FRONT);
  each('Solid', use('solid', { uFlip: -1 }));
  cull();
  gl.disable(gl.STENCIL_TEST);
  gl.depthMask(false);
  each('Water', use('sea', { uTop: 1 }));
  gl.depthMask(true);
  gl.colorMask(false, false, false, false);
  gl.enable(gl.POLYGON_OFFSET_FILL);
  gl.polygonOffset(1, 1);
  each('Water', use('sea', { uTop: 2 }));
  gl.disable(gl.POLYGON_OFFSET_FILL);
  gl.colorMask(true, true, true, true);
  gl.depthMask(false);
  gl.bindVertexArray(null);
  use('sky');
  gl.drawArrays(gl.TRIANGLES, 0, 3);
  // what is light
  gl.enable(gl.BLEND);
  gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
  each('Seeds', use('seeds'));
  gl.blendFunc(gl.ONE, gl.ONE);
  for (const s of shells)
    if (s.age < 8) {
      const values = {
        uModel: s.m,
        uAge: s.age,
        uSeed: s.seed,
        uHang: +(s.kind === 1),
        uShape: +(s.kind > 1),
        uGrey: s.grey,
      };
      use('shell', { ...values, uFlip: 1 });
      draw(list.shells[s.kind]);
      gl.enable(gl.STENCIL_TEST);
      gl.stencilFunc(gl.EQUAL, 2, 255);
      gl.depthFunc(gl.ALWAYS);
      use('shell', { uFlip: -1 });
      draw(list.shells[s.kind]);
      gl.disable(gl.STENCIL_TEST);
      gl.depthFunc(gl.LEQUAL);
    }
  gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
  bind(4, prints.sounds);
  for (const o of words) {
    use('paper', { uKind: 1, uRow: o.row, uAge: o.age, uModel: move(...o.at, o.size) });
    draw(things.sounds[0].mesh);
  }
}

let last = 0;
function tick(now) {
  requestAnimationFrame(tick);
  const real = (now - last) / 1000,
    dt = min(real, 0.05);
  last = now;
  if (real > 0.5) return;
  // While Huci thinks, the model gives way (huci.js, Chat), not the picture.
  if (thinking()) slow = 0;
  else slow = real > 1 / 40 ? slow + 1 : max(0, slow - 0.5);
  if (slow > 30 && scale > 0.6) {
    scale *= 0.85;
    slow = 0;
  } // fewer pixels when the frames take too long
  places = {};
  clock += dt;
  time += dt;
  wind = toward(wind, still ? 0 : 1, dt * 0.7);
  t += dt * wind;
  gust[2] = toward(gust[2], 0, dt * 1.6);
  ride(dt);
  walk(dt);
  fireworks(dt);
  for (const o of words) o.age += dt;
  while (words[0]?.age > 1.6) words.shift();
  const from = eye(),
    plate = list.movers.plate.up,
    blow = wind * (0.34 + 0.24 * sin(t * 0.9) * sin(t * 0.37)),
    shove = hypot(plate[12] - me.at[0], plate[14] - me.at[2]) < 1.7 ? hypot(...me.speed) * 0.25 : 0;
  swingSpeed += (-swing * 26 - swingSpeed * 1.5 - blow * 0.75 + shove + sin(t * 2.3) * 0.3 * wind) * dt;
  swing = clamp(swing + swingSpeed * dt, -0.14, 0.14);
  const head = world('head'),
    to = from.map((v, i) => v - head[12 + i]),
    round_ = (a) => a - 2 * PI * Math.round(a / (2 * PI));
  if (hypot(to[0], to[2]) > 0.2) facing += clamp(round_(Math.atan2(to[0], to[2]) - facing), -2.1 * dt, 2.1 * dt);
  const
    watch =
      hypot(...to) < 9
        ? [clamp(round_(Math.atan2(to[0], to[2]) - facing), -1.2, 1.2), clamp(-Math.atan2(to[1], hypot(to[0], to[2])), -0.52, 0.44)]
        : [0, 0];
  look = look.map((v, i) => mix(v, watch[i], 1 - exp(-dt * 3)));
  places = {};
  render(dt);
  onframe();
}

// ---- for the page
let onframe = () => {},
  onpoke = () => {},
  thinking = () => false;

/** Loads the world and starts drawing it. Calls `frame` after every picture, `poke` when the cat is clicked. */
export async function enter({ frame, poke, busy }) {
  onframe = frame;
  onpoke = poke;
  thinking = busy;
  await setup();
  // In front of the cat, a little to its side, looking at it.
  const [x, y, z] = list.movers.cat.at;
  me.at = [x + 0.65, 0, z - 2.05];
  me.at[1] = ground(me.at[0], -me.at[2]);
  const from = eye(),
    to = [x + 0.1 - from[0], y + 0.5 - from[1], z - from[2]];
  me.yaw = Math.atan2(to[0], to[2]);
  me.pitch = -Math.atan2(to[1], hypot(to[0], to[2]));
  facing = me.yaw + PI;
  await new Promise((done) =>
    requestAnimationFrame((now) => {
      last = now - 16;
      tick(now);
      done();
    }),
  );
}

/** Prints the caches of this model on the sheets. */
export function show(huci) {
  model = huci;
}

/** Whether somebody has moved since the start. */
export const moved = () => hypot(...me.speed) > 0.5;

/** Where the cat's head is in the window, in pixels; `ahead` is false when it is behind the viewer. */
export function head() {
  const h = world('head'),
    m = shared.uView,
    p = [h[12], h[13] + 0.12, h[14]],
    [x, y, , w] = [0, 1, 2, 3].map((r) => m[r] * p[0] + m[r + 4] * p[1] + m[r + 8] * p[2] + m[r + 12]),
    k = max(abs(w), 0.01);
  return {
    x: (0.5 + x / k / 2) * innerWidth,
    y: (0.5 - y / k / 2) * innerHeight,
    size: ((0.17 / lens / k) * innerHeight) / 2, // half the width of the head
    far: hypot(...eye().map((v, i) => v - p[i])),
    ahead: w > 0.05,
  };
}
