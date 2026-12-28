// The shaders of the world (world/Assets/MangaWorld/Shaders and Huci/Shaders) for WebGL2.
// Colours stay in gamma space here.
const INK = `#version 300 es
precision highp float;
precision highp sampler2D;
uniform mat4 uView, uModel;
uniform vec3 uEye;
uniform vec4 uHour, uFlash, uFeet;
uniform vec2 uPush;
uniform float uT, uTime, uPixel, uNear;
uniform sampler2D uNoise, uAir;
#define PEN .00115
const vec2 AIR_MIN = vec2(-32., -34.);
const float AIR_SIZE = 64., TAU = 6.2831853;
#define saturate(x) clamp(x, 0., 1.)
float pal(float d, float k, float n) {
  return dot(uHour.xyz, vec3(d, k, n));
}
vec3 site(vec3 w) {
  return vec3(w.xy, -w.z);
}
float cell() {
  return max(.0047, 6. * uPixel);
}
float vn(vec2 p) {
  vec2 i = floor(p), f = p - i;
  f = f * f * (3. - 2. * f);
  return textureLod(uNoise, (i + f + .5) / 256., 0.).r;
}
float hash(vec2 p) {
  vec3 q = fract(p.xyx * .1031);
  q += dot(q, q.yzx + 33.33);
  return fract((q.x + q.y) * q.z);
}
float haze(float c, float dist) {
  return mix(c, pal(1., .8, .25), 1. - exp(-dist * .0065));
}
vec2 air(vec3 w) {
  return textureLod(uAir, (w.xz - AIR_MIN) / AIR_SIZE, 0.).xy;
}
float fall(float a, float b, float x) {
  return 1. - smoothstep(b, a, x);
}
float darkness(float v) {
  return 1. - saturate(v);
}
vec4 paper(float g) {
  return vec4(vec3(saturate(g) * .985 + .008), 1.);
}
float flash(vec3 w, vec3 n) {
  return uFlash.w * saturate(dot(n, normalize(uFlash.xyz - w)) * .8 + .2);
}
`,
  TONE = `
out vec4 o;
float dots(vec2 p, float size, float px, float t) {
  float k = log2(size), f = fract(k), s = exp2(floor(k));
  vec2 g = vec2(p.x + p.y, p.x - p.y) * .70711 / s, i = round(g), c = g - 2. * round(g * .5);
  float w = max(px / s * .75, .02), r = .62 * sqrt(t);
  g -= i;
  float big = fall(w, -w, length(c) - r * sqrt(1. + 3. * f));
  vec2 odd = abs(i - 2. * round(i * .5));
  float small = fall(w, -w, length(g) - r * sqrt(1. - f)) * saturate(odd.x + odd.y);
  return mix(max(big, small), saturate(1.2 * t), smoothstep(.35, .7, px / s));
}
float skydots(vec3 d, float t) {
  const float k = 1024. / (TAU * .70711);
  float flat_ = max(length(d.xz), .02);
  vec2 m = vec2(atan(d.x, -d.z), .5 * log((1. + d.y + 1e-4) / (1. - d.y + 1e-4))) * k;
  return mix(dots(m, cell() * k / flat_, uPixel * k / flat_, t), saturate(1.2 * t), smoothstep(.95, .99, d.y));
}
vec2 plate(vec3 p, vec3 n) {
  n = abs(n);
  return n.y > max(n.x, n.z) ? p.xz : n.x > n.z ? p.zy : p.xy;
}
float surfacedots(vec2 p, float dist, float t) {
  return dots(p, cell() * dist, sqrt(length(dFdx(p)) * length(dFdy(p))), t);
}
float tone(float v, float d) {
  float t = darkness(v), g = mix(mix(v, 1., mix(.62, .12, uHour.z)), v * .42, d);
  g = mix(g, 1., fall(.17, .09, t));
  return mix(g, .03, smoothstep(.70, .79, t));
}
float line_(float g, float v, float e) {
  return mix(g, mix(.03, .86, fall(.52, .36, v) * smoothstep(.45, .9, uHour.y + uHour.z)), e);
}
float pen(float a) {
  return 1. - smoothstep(PEN - .55 * uPixel, PEN + .55 * uPixel, a);
}
`,
  HEAVEN = `
uniform sampler2D uCloudA, uCloudB;
const vec3 SUN = vec3(.2, 3.45, -41.), MOON = vec3(.095, .425, -.900);
float gInk;
vec4 clouds(vec3 d) {
  vec2 uv = vec2(atan(d.x, -d.z) / TAU + .5, d.y / max(length(d.xz), .01) / 1.2), gx = dFdx(uv), gy = dFdy(uv);
  gx.x -= round(gx.x);
  gy.x -= round(gy.x);
  vec4 c = mix(textureGrad(uCloudA, uv, gx, gy), textureGrad(uCloudB, uv, gx, gy),
               smoothstep(0., 1., abs(fract(uT / 120.) * 2. - 1.)));
  c.a *= fall(1., .9, uv.y);
  return c;
}
float at(float x, float edge) {
  return 1. - smoothstep(.9, 1.9, abs(x - edge) / max(fwidth(x), .002) * max(uPixel / .0008, .7));
}
float sky(vec3 d, float px, bool full) {
  float h = max(d.y, 0.), hor = pal(1., 1., .34),
        c = mix(mix(hor, pal(.84, .70, .10), smoothstep(0., .20, h)), pal(.52, .20, 0.), smoothstep(.12, .52, h));
  if (full) {
    vec2 q = d.xz / (h + .12);
    q.y += .25 * sin(q.x * .8);
    float ci = vn(q * vec2(.35, 1.9) + vec2(uT * .012, q.x * .4) + 90.) *
               vn(q * vec2(.9, 5.5) + vec2(uT * .02, q.x * 1.1) + 90.);
    c = mix(c, pal(1., .95, .22), smoothstep(.28, .75, ci) * .5 * smoothstep(.12, .3, h));
  }
  float sd = dot(d, normalize(SUN)), k0 = uHour.y;
  c += k0 * (pow(max(sd, 0.), 9.) * .35 + pow(max(sd, 0.), 220.) * .6);
  c = mix(c, .97, k0 * smoothstep(.99895 - px * .05, .99895 + px * .05, sd));
  if (uHour.z > .01) {
    float md = dot(d, normalize(MOON));
    if (full) {
      vec3 b = abs(d);
      vec2 s = (b.z > max(b.x, b.y) ? d.xy / b.z : b.x > b.y ? d.zy / b.x + 5. : d.xz / b.y + 9.) * 46.;
      float band = exp(-pow(abs((d.y - .30 - d.x * .55) * 4.2), 2.)), st = 0.;
      for (int k = 0; k < 2; k++) {
        float K = float(k);
        vec2 i = floor(s), f = fract(s) - .5;
        float r = hash(i + K * 17.);
        vec2 q = f - (vec2(hash(i + 3.1), hash(i + 7.7)) - .5) * .7;
        st += smoothstep(.90 - band * .2, 1., r) * (.65 + .35 * sin(uT * (1. + r * 3.) + r * 90.)) *
              exp(-dot(q, q) * (260. - K * 120.));
        s = s * 1.9 + 13.;
      }
      c += uHour.z * (st * 1.7 * smoothstep(.02, .18, h) +
                      band * (.35 + .65 * vn(d.xy * 9. + 40.)) * (.4 + .6 * vn(d.xy * 23. + 44.)) * .16);
    }
    float disc = smoothstep(.99925 - px * .04, .99925 + px * .04, md),
          cut = smoothstep(.9990 - px * .05, .9990 + px * .05, dot(d, normalize(MOON + vec3(-.017, .012, 0.))));
    c += uHour.z * .52 * pow(max(md, 0.), 60.) * .28;
    c = mix(c, .98, uHour.z * disc * (1. - cut));
  }
  c += uFlash.w * .22 * pow(max(dot(d, normalize(site(uFlash.xyz - uEye))), 0.), 24.);
  vec4 k = clouds(d);
  float j = full ? (vn(d.xy * 70. + d.z * 31. + 128.) - .5) * .05 : 0.;
  float a0 = smoothstep(.40, .44, k.r + j), a1 = smoothstep(.55, .60, k.r + j), b0 = smoothstep(.33, .38, k.g + j),
        b1 = smoothstep(.55, .61, k.g + j);
  float cc = pal(mix(.68 + .12 * k.b, 1., a0), mix(mix(.30 + .12 * k.b, .66, b0), 1., b1), mix(.05, .36, a1));
  cc = mix(cc, hor, .72 * exp(-h * 17.));
  c = mix(c, cc, k.a);
  gInk = 0.;
  if (full)
    gInk = smoothstep(.02, .07, h) * max(at(k.a, .5) * pal(.0, .55, 1.),
                                         step(.5, k.a) * max(at(k.g + j, .575) * uHour.y, at(k.r + j, .575) * uHour.z));
  float flat_ = max(length(d.xz), .001), y = d.y / flat_;
  vec2 a = d.xz / flat_;
  float r1 = .010 + .034 * vn(a * 3.1 + 60.) * vn(a * 7. + 80.) + .004 * vn(a * 50. + 100.), z = vn(a * 4.3 + 31.),
        r2 = .004 + .026 * z * z + .003 * vn(a * 80. + 130.), i1 = fall(px, -px, y - r1);
  c = mix(c, mix(hor, pal(.66, .42, .06), .62), i1);
  c = mix(c, mix(hor, pal(.42, .20, 0.), .8), fall(px, -px, y - r2));
  gInk *= 1. - i1;
  return c;
}
`,
  GROUND = `
float ground(vec2 p) {
  float g = (1. + .34 * smoothstep(-5., 3., p.x) + .1 * sin(p.x * .7 + 1.)) * smoothstep(-3.6, 2.4, p.y) -
            .3 * smoothstep(4., 10., p.y);
  vec2 k = vec2(p.x + 8., p.y - 16.);
  g += .55 * exp(-dot(k, k) / 40.);
  k = vec2(p.x / 25., (p.y - 7.) / 17.);
  k *= k;
  return g * (1. - smoothstep(.68, 1., sqrt(sqrt(dot(k, k))))) - .12;
}
`,
  IN = `
layout(location = 0) in vec3 aP;
layout(location = 1) in vec3 aN;
layout(location = 2) in vec4 aC;
layout(location = 3) in vec4 aU;
`,
  FULL = `#version 300 es
void main() {
  gl_Position = vec4(vec2(gl_VertexID & 1, gl_VertexID >> 1) * 4. - 1., 1., 1.);
}
`;

const flowers = `
vec3 arc(vec3 root, float h, float s, float a, vec2 dir) {
  float k = abs(a) < .02 ? .02 : a;
  return root + h * vec3(dir.x * (1. - cos(k * s)) / k, sin(k * s) / k, dir.y * (1. - cos(k * s)) / k);
}
float bend(vec3 r, vec2 w, float rnd) {
  float g = vn(r.xz * vec2(.8, 1.1) + vec2(uT * 1.5, uT * .3)), l = length(w);
  return clamp(l * 2.1 + g * .5 - .12 + .07 * sin(uT * (3. + rnd * 3.) + rnd * 40.) * (1. + l * 2.), -.2, 1.9);
}
vec3 across(vec3 p) {
  vec3 d = p - uEye;
  return normalize(vec3(d.z, 0., -d.x) + 1e-5);
}
`;

export const sources = {
  air: [
    FULL,
    INK +
      `
uniform sampler2D uSelf;
uniform vec4 uTrain, uGust;
uniform float uDt;
out vec4 o;
void main() {
  float dt = clamp(uDt, .001, .05), t = uT;
  vec2 uv = gl_FragCoord.xy / 128., v = texture(uSelf, uv).xy;
  v = texture(uSelf, uv - v * dt * 3.2 / AIR_SIZE).xy;
  vec2 w = uv * AIR_SIZE + AIR_MIN, q = w / 7.;
  float gust = sin(q.x * 2.1 + t * .9 + sin(q.y * 3. + t * .31) * 1.3) * sin(t * .37 + q.x * .8);
  vec2 aim = vec2(-.34 - .24 * gust, .11 * sin(q.x * 3.7 + t * 1.3 + q.y * 5.)) * uHour.w;
  v += (aim - v) * (1. - exp(-dt * .8));
  vec2 z = w - uFeet.xz;
  v += (uPush * .55 + z * .8 * min(uFeet.w, 2.)) * exp(-dot(z, z) / .5) * dt * 5.;
  z = w - uGust.xy;
  float far = length(z);
  v += z / max(far, .3) * exp(-far * far / 9.) * uGust.z * dt * 14.;
  float inside = smoothstep(uTrain.x - 3., uTrain.x + 2., w.x) * fall(uTrain.y + 3., uTrain.y - 2., w.x);
  v.x += uTrain.w * .09 * inside * exp(-abs(w.y - uTrain.z) * .16) * dt;
  o = vec4(clamp(v, -1.6, 1.6), 0., 1.);
}
`,
  ],
  // four grey layers of one picture become one texture
  unpack: [
    FULL,
    `#version 300 es
precision highp float;
uniform sampler2D uSelf;
out vec4 o;
void main() {
  ivec2 p = ivec2(gl_FragCoord.xy), s = ivec2(0, 1024);
  o = vec4(texelFetch(uSelf, p, 0).r, texelFetch(uSelf, p + s, 0).r, texelFetch(uSelf, p + s * 2, 0).r,
           texelFetch(uSelf, p + s * 3, 0).r);
}
`,
  ],
  sky: [
    INK +
      `
uniform vec2 uRay;
out vec3 vD;
void main() {
  vec2 p = vec2(gl_VertexID & 1, gl_VertexID >> 1) * 4. - 1.;
  gl_Position = vec4(p, 1., 1.);
  vD = p.x * uRay.x * vec3(uView[0][0], uView[1][0], uView[2][0]) +
       p.y * uRay.y * vec3(uView[0][1], uView[1][1], uView[2][1]) + vec3(uView[0][3], uView[1][3], uView[2][3]);
}
`,
    INK +
      TONE +
      HEAVEN +
      `
in vec3 vD;
void main() {
  vec3 d = site(normalize(vD));
  float v = sky(d, uPixel * .8, true);
  o = paper(line_(tone(v, skydots(d, darkness(v))), v, gInk));
}
`,
  ],
  sea: [
    INK +
      IN +
      `
out vec3 vW;
void main() {
  vW = (uModel * vec4(aP, 1.)).xyz;
  gl_Position = uView * vec4(vW, 1.);
}
`,
    INK +
      TONE +
      HEAVEN +
      GROUND +
      `
uniform float uTop;
in vec3 vW;
float wave(vec2 p) {
  float t = uT;
  return vn(p * vec2(.42, 1.5) + vec2(t * .35, t * .55)) * .6 + vn(p * vec2(1.1, 3.6) - vec2(t * .5, -t * .7)) * .28 +
         vn(p * vec2(2.7, 8.) + vec2(t * .9, t)) * .12;
}
float rings(vec2 w) {
  if (uFeet.y >= .12)
    return 0.;
  float r = distance(w, uFeet.xz);
  return sin(r * 15. - uTime * 9.) * exp(-r * 1.5) * (.12 + min(uFeet.w, 2.) * .5);
}
void main() {
  if (uTop > 1.5) {
    o = vec4(0.);
    return;
  }
  vec3 to = site(vW - uEye), d = normalize(to);
  d.y = min(d.y, -1e-4);
  vec2 p = site(vW).xz;
  float t = length(to), calm = 1. / (1. + t * .022), ring = rings(vW.xz), h0 = wave(p) + ring * .35;
  float shore = ground(p) + .115,
        foam = smoothstep(.075, .1, shore + .05 * sin(uT * .8 + p.x * .35) * vn(p * .7) + .018 * vn(p * 6.)) +
               fall(.012, 0., abs(shore - .035 - .02 * sin(uT * .6 + p.x * .2) + .02 * vn(p * 3. + uT * .1))) *
                   step(.004, shore);
  float crest = smoothstep(.70, .74, h0 + .02) * exp(-t * .02), v;
  if (uTop > .5) {
    if (max(crest, foam) < .5)
      discard;
    o = paper(pal(1., .95, .6));
    return;
  }
  vec2 e = vec2(.05, 0.) * (1. + t * .05), g = vec2(wave(p + e) - h0, wave(p + e.yx) - h0) / e.x * .8;
  g += ring * 2.;
  vec3 n = normalize(vec3(-g.x * .035 * calm, 1., -g.y * .05 * calm)), r = reflect(d, n);
  r.y = abs(r.y) + .002;
  r = normalize(r);
  float c = sky(r, .003, false), fr = .42 + .58 * pow(1. - max(dot(-d, n), 0.), 4.),
        deep = mix(pal(.60, .22, .02), pal(.95, .55, .10), fall(28., 6., t) * .8 + .2 * h0);
  v = mix(deep, c, fr);
  v += crest * pal(.4, .4, .3);
  v += uHour.y * .74 * smoothstep(.10, .5, pow(max(dot(r, normalize(SUN)), 0.), 90.) * (.4 + h0)) * .75 +
       uHour.z * .74 * smoothstep(.2, .7, pow(max(dot(r, normalize(MOON)), 0.), 120.) * (.5 + h0)) * .6;
  v = mix(v, pal(1., .95, .6), foam);
  o = paper(tone(v, skydots(vec3(d.x, -d.y, d.z), darkness(v))));
}
`,
  ],
  solid: [
    INK +
      IN +
      `
uniform float uFlip;
out vec3 vW, vN, vO;
out vec4 vC, vU;
void main() {
  vec3 w = (uModel * vec4(aP, 1.)).xyz;
  vO = aP;
  vN = mat3(uModel) * aN;
  vC = aC;
  vU = aU;
  float far = max(distance(w.xz, uEye.xz) - 170., 0.);
  w.y -= far * far * .00022;
  vW = w;
  w.y *= uFlip;
  gl_Position = uView * vec4(w, 1.);
}
`,
    INK +
      TONE +
      `
uniform float uFlip;
in vec3 vW, vN, vO;
in vec4 vC, vU;
void main() {
  vec2 fw = max(fwidth(vU.xy), 1e-6);
  vec2 cover = plate(vO, vN);
  float dist = distance(vW, uEye);
  if (vW.y < 0.)
    discard;
  vec3 p = site(vW), n = normalize(vN), m = site(n);
  if (uFlip < 0. && vn(vec2(p.x * .5 + p.z * .3, p.y * 5. - uT * 1.1)) + vn(vec2(p.x * 1.7, p.y * 13. + uT * 2.)) * .5 -
                            .32 - .035 * p.y <
                        0.)
    discard;
  float l = uHour.x * smoothstep(.28, .32, dot(m, normalize(vec3(.5, .75, .45)))) +
            uHour.y * smoothstep(.12, .18, dot(m, normalize(vec3(-.8, .25, -.35)))) +
            uHour.z * smoothstep(.45, .5, dot(m, normalize(vec3(.45, .8, -.1)))),
        c = vC.r;
  float v = min(c * 1.12, 1.) * (mix(pal(.62, .10, .05), pal(1.08, 1.15, .42), l) + flash(vW, n) * .5) *
            (1. - .10 * vn(p.xy * vec2(.5, .12) + 9.));
  float wet = fall(.55, 0., p.y + .12 * vn(p.xz * 3. + uT * .6));
  v *= 1. - .35 * wet;
  v += pal(.10, .08, .03) * wet * vn(p.xy * 3. + uT);
  v = haze(v, dist * .3);
  v = mix(v, c * 1.15, vC.g * max(uHour.y * .75 + uHour.z, step(.948, c) * uHour.x));
  float g = tone(v, surfacedots(cover, dist, darkness(v))), a = uPixel,
        shake = (vn(p.xy * 2.3 + p.zz * 1.7 + floor(uT * 8.) * 7.3) - .5) * PEN * 1.1;
  vec2 size = vU.zw / fw * a, one = vU.xy / fw * a, two = (vU.zw - vU.xy) / fw * a,
       e = min(mix(vec2(1e3), one, vec2(1., vC.b)), mix(vec2(1e3), two, vec2(1., vC.a)));
  bool ink = vU.z < -1.5;
  float edge = ink ? 1. : pen(min(e.x, e.y) + shake + max(PEN - .24 * min(size.x, size.y), 0.));
  o = paper(line_(g, ink ? 0. : v, edge * (1. - .6 * smoothstep(60., 260., dist))));
}
`,
  ],
  body: [
    INK +
      IN +
      `
uniform float uGrow, uRim; // uRim: metres of a white line around the figure
out vec3 vW, vN;
out vec2 vC, vQ;
vec3 swing() {
  vec3 w = (uModel * vec4(aP, 1.)).xyz;
  float s = aC.b, k = aC.a;
  if (k * s < .002)
    return w;
  vec2 v = air(uModel[3].xyz) * mix(.35, 1., uHour.w);
  float speed = length(v);
  vec2 dir = v / max(speed, .001);
  float t = uT,
        a = k * (speed * 1.9 / (1. + speed * .9) + .13 * sin(t * 2.1 + aU.y * 3. - s * 2.5) +
                 .09 * (.4 + speed) * sin(t * 5.3 + aU.y * 6. - s * 6.)) +
            1e-3,
        L = aU.x;
  w.xz += dir * L * (1. - cos(a * s)) / a;
  w.y += L * (s - sin(a * s) / a);
  w.xz += vec2(-dir.y, dir.x) * L * k * s * s * .07 * sin(t * 3.1 + aU.y * 5. - s * 4.);
  return w;
}
void main() {
  vec3 w = swing(), c = uModel[3].xyz, to = c - uEye;
  vN = mat3(uModel) * aN;
  vC = aC.rg;
  to.y = 0.;
  to = normalize(to + vec3(0., 0., 1e-4));
  vQ = vec2(dot(w - c, vec3(to.z, 0., -to.x)), w.y);
  w += normalize(vN) * (min(uGrow, 1.) * (.8 + .5 * vn(w.xy * 9. + floor(uT * 8.) * 5.3)) *
       min(distance(w, uEye) * PEN * 1.8, .012) + step(1.5, uGrow) * uRim);
  vW = w;
  gl_Position = uView * vec4(w, 1.);
}
`,
    INK +
      TONE +
      `
uniform float uGrow, uRim;
in vec3 vW, vN;
in vec2 vC, vQ;
void main() {
  if (uGrow > 1.5) {
    o = paper(.99);
    return;
  }
  if (uGrow > .5) {
    o = paper(line_(0., vC.x * pal(1., .5, .4), 1.));
    return;
  }
  vec3 n = normalize(vN), m = site(n);
  float l = uHour.x * smoothstep(.12, .16, dot(m, normalize(vec3(.5, .75, .45)))) +
            uHour.y * .55 * smoothstep(.1, .16, dot(m, normalize(vec3(-.8, .35, -.35)))) +
            uHour.z * .55 * smoothstep(.2, .26, dot(m, normalize(vec3(.45, .8, -.1))));
  float v = (mix(vC.y, vC.x, l) + flash(vW, n) * .35 * vC.x) * pal(1., .86, .62), dist = distance(vW, uEye);
  float rim = smoothstep(.55, .62, 1. - abs(dot(n, normalize(uEye - vW)))) *
              smoothstep(.35, .5, dot(m, normalize(vec3(-.6, .5, -.6))));
  v = mix(v, 1., rim * step(.2, vC.x) * pal(0., .9, .5));
  v = mix(v, 1., step(.97, vC.x) * step(1e-5, uRim)); // her eyes stay white at night
  o = paper(tone(v, surfacedots(vQ, dist, darkness(v))));
}
`,
  ],
  hill: [
    INK +
      IN +
      `
out vec3 vW;
void main() {
  vW = aP;
  gl_Position = uView * vec4(aP, 1.);
}
`,
    INK +
      TONE +
      `
in vec3 vW;
void main() {
  vec3 p = site(vW);
  float dist = distance(vW, uEye);
  if (vW.y < 0.)
    discard;
  float c = pal(.92, .05, 0.) * (.85 + .3 * vn(p.xz * 5.));
  c += flash(vW, vec3(0., 1., 0.)) * .25;
  c = mix(pal(1., .8, .2), c, smoothstep(.05, .13, p.y + .04 * vn(p.xz * 4.)));
  o = paper(tone(c, surfacedots(p.xz, dist, darkness(c))));
}
`,
  ],
  grass: [
    INK +
      flowers +
      `
layout(location = 0) in vec4 aA;
layout(location = 1) in vec4 aB;
uniform float uParts;
out vec3 vW;
out vec4 vD;
void main() {
  vec3 r = aA.xyz;
  float h = aA.w, s = floor(float(gl_VertexID) * .5) / uParts, side = s > .99 ? 0. : float(gl_VertexID & 1) * 2. - 1.,
        lean = aB.x * TAU, rnd = aB.y, dist = distance(r, uEye);
  vec2 v = air(r);
  float a = bend(r, v, rnd);
  vec2 dir = normalize(v * 2. + vec2(cos(lean), sin(lean)) * vec2(.22, .35) + 1e-4);
  float thin = smoothstep(uNear - 4., uNear, dist);
  h *= 1. - aB.w * thin;
  float tread = fall(.42, .1, distance(r.xz, uFeet.xz)) * step(abs(uFeet.y - r.y), .6);
  a = mix(a, 1.75, tread * .8);
  h *= 1. - .45 * tread;
  vec3 w = arc(r, h, s, a, dir) + across(r) * side * max(.0105, dist * .0011) * (1. - s * s) * (s < .01 ? .25 : 1.) *
                                      (1. + .5 * rnd) * (1. + .9 * thin);
  vD = vec4(s, smoothstep(.75, 1.45, a), aB.z, dist);
  vW = w;
  gl_Position = uView * vec4(w, 1.);
}
`,
    INK +
      TONE +
      `
in vec3 vW;
in vec4 vD;
void main() {
  float s = vD.x, t = pal(1., .62, .42), root = .14 + .26 * fract(vD.z * 37.31), soft = fwidth(s) + 1e-4;
  // Paper blades over roots in a light screentone, each blade's tone ending at its own height.
  float c = mix(pal(.74, 0., 0.), pal(.97, .16, .03), smoothstep(root - soft, root + soft, s));
  c = mix(c, t, smoothstep(.55, 1., s) * (.2 + .8 * step(.55, vD.z)));
  c = mix(c, mix(t, 1., .35), vD.y * smoothstep(.35, .9, s) * .65);
  c += flash(vW, vec3(0., 1., 0.)) * .35 * s;
  c = haze(c, vD.w * .6);
  o = paper(tone(c, surfacedots(vec2(vW.x + vW.z, vW.y), vD.w, darkness(c))));
}
`,
  ],
  flowers: [
    INK +
      IN +
      flowers +
      `
out vec2 vQ;
out vec2 vD;
void main() {
  vec3 r = aP, w;
  float h = aU.z, rnd = aC.g, lean = aC.b * 6.283;
  vec2 v = air(r);
  float a = bend(r, v, rnd) * .6 + (rnd - .5) * .7;
  vec2 dir = normalize(v * 2. + vec2(cos(lean), sin(lean)) * .9);
  bool stem = aU.x > 5.;
  w = arc(r, h, stem ? aU.y : 1., a, dir);
  if (stem && aU.x < 8.) // a leaf: a thread from the stem, its tip carried by the normal
    w = arc(r, h, aU.y, a, dir) + aN * h + across(r) * aU.w * max(.004, distance(r, uEye) * .0005);
  else if (stem)
    w += across(r) * aU.w * max(.006, distance(r, uEye) * .0008);
  else {
    vec3 n = normalize(aN + vec3(dir.x, 0., dir.y) * a * .8), t = normalize(cross(n, vec3(.1, 1., .2))),
         b = cross(t, n);
    w += (t * aU.x + b * aU.y + n * .22 * dot(aU.xy, aU.xy)) * aU.w;
  }
  vD = vec2(aC.r, aC.g);
  vQ = aU.xy;
  gl_Position = uView * vec4(w, 1.);
}
`,
    INK +
      TONE +
      `
in vec2 vQ;
in vec2 vD;
void main() {
  if (vQ.x > 5.) {
    o = paper(pal(.1, .02, .5));
    return;
  }
  // A cosmos: eight petals, narrow at the base, each ending in small teeth at its own length,
  // a vein down the middle, and a seeded heart.
  float r = length(vQ), px = fwidth(r) + 1e-5, turn = atan(vQ.y, vQ.x) * 8. / TAU + vD.y * 8., petal = floor(turn),
        k = abs(fract(turn) - .5) * 2., own = fract(sin(petal * 12.9898 + vD.y * 78.233) * 43758.5453);
  float span = r * .3927, w = max(.06, px * 1.6);
  float end = .9 + .14 * own - .05 * abs(sin(k * 4.71)), wide = mix(.4, .95, smoothstep(.16, .6, r)),
        fine = fall(.09, .03, px); // veins and hatching fade where the flower is small in the eye
  float d = max(min((wide - k) * span, end - r), .2 - r); // how far inside the flower
  float ink = 1. - smoothstep(w - px, w, d);
  ink = max(ink, fine * (1. - smoothstep(px * .4, px * 1.2, k * span)) * step(.3, r) * step(r, .5 + .25 * own));
  ink = max(ink, fine * (1. - smoothstep(px * .4, px * 1.1, abs(k - .4) * span)) * step(.27, r) * step(r, .38 + .1 * own));
  if (vD.x < .6) { // one in four is still a bud
    d = .46 - length(vec2(vQ.x * 1.7, vQ.y - .08 * (1. - vQ.y)));
    ink = 1. - smoothstep(w - px, w, d);
    ink = max(ink, fine * (1. - smoothstep(px * .5, px * 1.3, abs(abs(vQ.x) - .1 * (1. - vQ.y)))) * step(vQ.y, .1));
  } else if (r < .2)
    ink = max(1. - smoothstep(px * .6, px * 1.6, .2 - r), step(length(fract(vQ * 21.) - .5), .3) * fine + (1. - fine) * .5);
  o = paper(mix(pal(.99, .97, .85), .04, ink));
  o.a = saturate(d / px + .5);
  if (o.a < .02)
    discard;
}
`,
  ],
  paper: [
    INK +
      IN +
      `
uniform float uKind, uRow, uAge;
out vec3 vU;
void main() {
  vec3 w = (uModel * vec4(aP, 1.)).xyz;
  vU = vec3(aU.xy, 1.);
  if (uKind > .5) {
    vec3 c = uModel[3].xyz, z = normalize(c - uEye), x = normalize(cross(vec3(0., 1., 0.), z)), y = cross(z, x);
    float s = smoothstep(0., .12, uAge) * (1. + .35 * exp(-uAge * 9.)),
          turn = (hash(vec2(uRow, floor(c.x))) - .6) * .35;
    vec2 q = aP.xy * s;
    q = vec2(q.x * cos(turn) - q.y * sin(turn), q.x * sin(turn) + q.y * cos(turn));
    w = c + (x * q.x + y * (q.y + uAge * .12)) * length(uModel[0].xyz);
    vU.y = 1. - (uRow + 1. - aU.y) / 5.;
    vU.z = fall(1.5, 1.1, uAge);
  }
  gl_Position = uView * vec4(w, 1.);
}
`,
    INK +
      TONE +
      `
uniform sampler2D uPrint;
uniform float uKind;
in vec3 vU;
void main() {
  vec4 t = texture(uPrint, vU.xy);
  if (uKind < .5) {
    o = paper(t.r * pal(1., .96, .88));
    return;
  }
  o = paper(t.r);
  o.a = t.a * vU.z;
  if (o.a < .004)
    discard;
}
`,
  ],
  // lines, pegs and poles
  ink: [
    INK +
      IN +
      `
void main() {
  gl_Position = uView * (uModel * vec4(aP, 1.));
}
`,
    INK +
      TONE +
      `
void main() {
  o = paper(pal(.03, .03, .86));
}
`,
  ],
  // One layer of the model as a sheet of paper: the queries, keys and values it stored for the
  // conversation so far. Positive values are dots, negative ones diamonds; the sheet turns to its
  // negative while its layer is being computed.
  sheet: [
    INK +
      IN +
      `
out vec2 vU;
void main() {
  vU = aU.xy;
  gl_Position = uView * (uModel * vec4(aP, 1.));
}
`,
    INK +
      TONE +
      `
uniform sampler2D uStore, uLetters;
uniform float uLayer, uNow, uPosition;
in vec2 vU;
const vec2 SIZE = vec2(.56, .84);
float block(vec2 from, vec2 size) {
  float sum = 0.;
  for (int k = 0; k < 4; k++)
    sum += texelFetch(uStore, ivec2(from + size * (vec2(k & 1, k >> 1) * .5 + .25)), 0).r;
  return sum * .25;
}
void main() {
  vec2 p = vU * SIZE, edge = min(p, SIZE - p);
  float px = length(fwidth(p));
  const float margin = .035, foot = .085, cells = 22.;
  vec2 inner = SIZE - vec2(2. * margin, margin + foot), q = (p - vec2(margin, foot)) / inner;
  float size = inner.x / cells;
  vec2 grid = vec2(cells, floor(inner.y / size)), one = floor(q * grid), local = fract(q * grid) - .5;
  float on = step(0., min(q.x, q.y)) * step(max(q.x, q.y), 1.);
  // The rows written so far fill the sheet, the first row at the top.
  float used = max(uPosition + 1., 24.), across = float(textureSize(uStore, 0).x);
  vec2 from = vec2(one.x / grid.x * across, (1. - (one.y + 1.) / grid.y) * used);
  float v = on > .5 ? tanh(block(from, vec2(across / grid.x, used / grid.y)) * .35) : 0., t = abs(v);
  float r = .62 * sqrt(t), aa = px / size, mark = v > 0. ? length(local) : (abs(local.x) + abs(local.y)) * .78;
  float ink = t > 0. ? fall(r + aa, r - aa, mark) : 0.;
  ink = mix(ink, t * .8, smoothstep(.35, .8, aa)) * on; // too far away to see the marks: plain grey
  float down = 1. - q.y, lit = step(down, saturate(uNow - uLayer + 1.)) * step(saturate(uNow - uLayer), down);
  ink = mix(ink, 1. - ink, lit * on);
  float number = uLayer + 1., em = .042;
  for (int k = 0; k < 2; k++) {
    float digit = k == 0 ? floor(number / 10.) : mod(number, 10.);
    vec2 at = (p - vec2(margin + em * (.45 + .62 * float(k)), foot * .5 + .004)) / (em * 1.6) + .5;
    if (all(greaterThan(at, vec2(0.))) && all(lessThan(at, vec2(1.)))) {
      float glyph = 16. + digit, row = floor(glyph / 10.);
      ink = max(ink, smoothstep(.38, .62, textureLod(uLetters, vec2((glyph - row * 10. + at.x) / 10., 1. - (row + 1. - at.y) / 10.), 0.).r));
    }
  }
  float frame = fall(.009 + px, .009 - px, min(edge.x, edge.y));
  o = paper(mix(pal(1., .97, .1), pal(.03, .03, .92), max(ink, frame)));
}
`,
  ],
  seeds: [
    INK +
      IN +
      `
out vec3 vU;
void main() {
  float k = aU.z, t = uT;
  vec2 drift = vec2(-.75, .1) * t * (.6 + k);
  vec3 s = vec3(44., 5., 30.), w = aP * s;
  w.xz += drift;
  w.xz = fract(w.xz / s.xz) * s.xz;
  vec2 rim = min(w.xz, s.xz - w.xz);
  w += vec3(-22., .5, -20.);
  w += vec3(sin(aP.y * 9. + t * .7), cos(aP.x * 40. + t * .9 + k * 20.) * .8, sin(aP.x * 31. + t * .5)) *
       (.25 + .35 * uHour.z);
  w.xz += air(w) * .8;
  float dist = distance(w, uEye);
  float blink = pow(max(sin(t * (.6 + k) + k * 60.), 0.), 2.),
        a = mix(.95, blink, uHour.z) * smoothstep(.5, 1.4, dist) * smoothstep(0., 2., min(rim.x, rim.y)) *
            step(k, mix(1., .55, uHour.z));
  vec3 z = normalize(w - uEye), x = normalize(cross(vec3(0., 1., 0.), z)), y = cross(z, x);
  w += (x * aU.x + y * aU.y) * max(mix(.017, .06, uHour.z) * (.6 + k), dist * uPixel * 1.2);
  if (a < .01)
    w = vec3(0.);
  vU = vec3(aU.xy, a);
  gl_Position = uView * vec4(w, 1.);
}
`,
    INK +
      TONE +
      `
in vec3 vU;
void main() {
  float r = length(vU.xy), an = atan(vU.y, vU.x),
        tuft = fall(.35, .1, abs(fract(an * 9. / TAU) - .5) * r * 3.) * fall(1., .5, r) * .55 + fall(.28, .18, r),
        glow = exp(-r * r * 7.) * .8 * fall(1., .7, r) + fall(.22, .12, r), a = vU.z * mix(tuft, 0., uHour.z),
        f = glow * vU.z * uHour.z;
  o = vec4(vec3(a + f), saturate(a + f * .5));
}
`,
  ],
  shell: [
    INK +
      IN +
      `
uniform float uFlip, uAge, uSeed, uHang, uShape, uGrey;
out vec3 vU;
vec3 place(vec3 c, vec3 dir, float r, float a) {
  a = max(a, 0.);
  float drag = 1.9 - uHang * .7, e = (1. - exp(-drag * a)) / drag;
  vec3 p = c + dir * (.97 + .06 * r) * e * 15.;
  p.y -= (1.1 + uHang * .9) * (a - e) * 2.2;
  return p;
}
vec3 climb(vec3 c, float s) {
  return vec3(c.x + sin(s * 19.) * .09, c.y * (1. - pow(max(1. - s, 0.), 2.2)), c.z);
}
void main() {
  vec3 c = uModel[3].xyz, dir = mat3(uModel) * aP, a, b;
  float id = aU.z, r = hash(vec2(id, uSeed)), glow, wide = .13;
  if (uAge < 0.) {
    float s = saturate(1. + uAge / .95);
    a = climb(c, s);
    b = climb(c, saturate(s - .22));
    glow = id < .5 && uAge > -.95 ? .9 : 0.;
    wide = .09;
  } else {
    float life = 1.9 + uHang * 1.5 + r * .7, f = saturate(1. - uAge / life),
          tw = uAge > life * .62 ? step(.45, hash(vec2(id, floor(uTime * 18.)))) : 1.;
    a = place(c, dir, r, uAge);
    b = place(c, dir, r, uAge - mix(.27, .035, uShape));
    glow = mix(uGrey, 1., smoothstep(.15, .7, f)) * pow(f, .8) * tw + exp(-uAge * 7.) * .8;
  }
  a.y *= uFlip;
  b.y *= uFlip;
  vec3 way = a - b;
  float l = length(way);
  way = l > 1e-4 ? way / l : vec3(0., 1., 0.);
  vec3 side = normalize(cross(way, a - uEye));
  vec3 w = mix(b - way * wide, a + way * wide, aU.y) + side * aU.x * wide * mix(.35, 1., aU.y);
  if (glow < .02)
    w = vec3(0.);
  vU = vec3(aU.xy, glow * smoothstep(.1, .6, uHour.z));
  gl_Position = uView * vec4(w, 1.);
}
`,
    INK +
      TONE +
      `
uniform float uFlip;
in vec3 vU;
void main() {
  float g = vU.z * fall(1., .35, abs(vU.x)) * smoothstep(0., .9, vU.y) * fall(1., .93, vU.y);
  if (uFlip < 0.)
    g *= .55;
  o = vec4(vec3(saturate(g)), 1.);
}
`,
  ],
};
