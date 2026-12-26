// The three beam candidates and, for comparison, the released (v1.0.1) and the current beam, as DrawQuad calls with the vertex format of UI3DSessionComponent.
// Everything here maps 1:1 to the plugin: camera-relative positions, sRGB byte colours, half-float texture coordinates, the shade modes Solid / Dashed / SolidConstantWidth. engine.js draws the result.
// World: metres, z up. The beam runs from A (TX lens centre) to R (RX collector optic).
export const GAP = 30, A0 = [0, -1.964, 2.70], R0 = [0, -(GAP - .058), 2.70], KM50 = [0, -50001.964, 2.70];
export const START = 2.4, STOP = 7.2, END = 9.0;                       // s: the power-up is the plugin's StartupSeconds; the rest is the preview loop
export const VIEWS = {
  txclose: { title: 'TX lens, 3 m', pos: [2.35, -4.75, 3.35], look: [.05, -2.15, 2.66], fov: 60, rx: KM50, plate: ['tx'] },
  rxclose: { title: 'RX collector, 4 m', pos: [2.7, -26.2, 3.5], look: [.1, -29.5, 2.62], fov: 60, rx: R0, plate: ['rx'] },
  side: { title: 'Side, 30 m link', pos: [18.5, -16, 4.2], look: [0, -16, 1.7], fov: 60, rx: R0, plate: ['tx', 'rx'] },
  endon: { title: 'End-on, 0.4 m off the axis', pos: [.36, -9.2, 2.98], look: [.0, -1.9, 2.66], fov: 60, rx: KM50, plate: ['tx'] },
  axis: { title: 'End-on, inside the beam', pos: [.02, -14, 2.715], look: [0, -1.9, 2.70], fov: 60, rx: KM50, plate: ['tx'] },
  along: { title: 'Along the beam, 1.4 m beside it', pos: [-1.35, -400, 3.15], look: [.6, -407, 2.55], fov: 60, rx: KM50 },
  far: { title: '1.5 km from the beam', pos: [1500, -25000, 260], look: [0, -25600, 60], fov: 60, rx: KM50 },
  far50: { title: 'From the RX, 50 km to the TX', pos: [6, -50030, 5.5], look: [0, -50000, 2.9], fov: 60, rx: KM50 },
};
const add = (a, b, k = 1) => [a[0] + b[0] * k, a[1] + b[1] * k, a[2] + b[2] * k], sub = (a, b) => add(a, b, -1), dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]], len = a => Math.hypot(...a), norm = a => { const l = len(a) || 1; return [a[0] / l, a[1] / l, a[2] / l]; };
const clamp = (x, a = 0, b = 1) => Math.min(b, Math.max(a, x)), sq = x => x * x, mix = (a, b, t) => a + (b - a) * t;
export const ease = (x, a = 0, b = 1) => { x = clamp((x - a) / (b - a)); return x * x * (3 - 2 * x); };
const rgb = h => [1, 3, 5].map(i => parseInt(h.slice(i, i + 2), 16) / 255), TAU = Math.PI * 2, fract = x => x - Math.floor(x);

export function camera(pos, look, fov, resY) {
  const f = norm(sub(look, pos)), r = norm(cross(f, [0, 0, 1])), u = cross(r, f), tan = Math.tan(fov * Math.PI / 360);
  return { pos, f, r, u, tan, resY, near: .05, mpp: 2 * tan / resY };
}

// ------------------------------------------------------------------ vertex buffer: 28 bytes, as VertexFormatPosition + VertexFormatUI3DPreview
const f32 = new Float32Array(1), u32 = new Uint32Array(f32.buffer);
export function half(v) {
  f32[0] = v; const x = u32[0], s = x >>> 16 & 0x8000, e = (x >>> 23 & 255) - 112; let m = x & 0x7fffff;
  if (e <= 0) { if (e < -10) return s; m |= 0x800000; const n = 14 - e; return s | (m >> n) + (m >> n - 1 & 1); }
  if (e > 30) return s | 0x7bff;
  return (s | e << 10 | m >> 13) + (m >> 12 & 1);
}
export class UI {
  constructor(n = 4096) { this.reserve(n); this.quads = 0; }
  reserve(n) { const b = new ArrayBuffer(n * 4 * 28); if (this.buf) new Uint8Array(b).set(new Uint8Array(this.buf)); this.cap = n; this.buf = b; this.f = new Float32Array(b); this.b = new Uint8Array(b); this.h = new Uint16Array(b); }
  clear() { this.quads = 0; }
  v(i, p, c, a, x, y, mx, my, size) {
    const F = i * 7, H = i * 14 + 8; this.f[F] = p[0]; this.f[F + 1] = p[1]; this.f[F + 2] = p[2];
    const B = i * 28 + 12; for (let k = 0; k < 3; k++) this.b[B + k] = Math.round(clamp(c[k]) * 255); this.b[B + 3] = Math.round(clamp(a) * 255);
    this.h[H] = half(x); this.h[H + 1] = half(y); this.h[H + 2] = half(mx); this.h[H + 3] = half(my); this.h[H + 4] = half(5); this.h[H + 5] = half(size);
  }
  // p: 4 points, c: 4 colours, a: 4 alphas, t: 4 [x, y]
  quad(p, c, a, t, mx = 1, my = 1, size = 1) {
    if (!this.all && !(a[0] > .001 || a[1] > .001 || a[2] > .001 || a[3] > .001)) return;
    if (this.quads === this.cap) this.reserve(this.cap * 2);
    const o = this.quads++ * 4; for (let k = 0; k < 4; k++) this.v(o + k, p[k], c[k], a[k], t[k][0], t[k][1], mx, my, size);
  }
}
const SOLID = [[.5, .5], [.5, .5], [.5, .5], [.5, .5]];

// ------------------------------------------------------------------ the beam in camera space, clipped at the near plane
function frame(cam, A, R) {
  const a = sub(A, cam.pos), d3 = sub(R, A), L = len(d3), d = norm(d3), za = dot(a, cam.f), dz = dot(d, cam.f); let s0 = 0, s1 = L;
  if (za < cam.near && za + dz * L < cam.near) return null;
  if (za < cam.near) s0 = (cam.near - za) / dz; else if (za + dz * L < cam.near) s1 = (cam.near - za) / dz;
  const at = s => add(a, d, s), depth = s => za + dz * s, p0 = at(s0), p1 = at(s1), nn = cross(cam.f, sub(p1.map(v => v / depth(s1)), p0.map(v => v / depth(s0))));
  if (dot(nn, nn) <= 1e-24) return null;
  const sc = clamp(-dot(a, d), 0, L), h = len(at(sc)); return { cam, a, d, L, s0, s1, sc, h, at, depth, n: norm(nn), mpp: cam.mpp, tx: a };
}

// ------------------------------------------------------------------ released (v1.0.1) and current beam: a port of Game/LaserBeam.cs
const OLD = {
  released: { core: '#F4FCFF', cw: 1.21, cr: .04, cb: 1, halo: '#14D8FF', hw: 4.55, hr: .18, ho: .6, env: '#1E6BFF', gw: 13.5, er: .85, eo: .121, pl: '#7FE6FF', pw: 9, pr: .22, po: .5, speed: 14, taper: 0,
    bands: [[0, 1, 17, .55, 1.8, .4], [0, .55, 9.5, .85, 1.4, .5], [-.52, .3, 7.3, 1, .85, .55], [.47, .28, 11.1, 1.15, .8, .55], [-.21, .22, 5.7, 1.35, .75, .65], [.24, .24, 13.3, .9, .85, .6], [-.74, .24, 8.6, .7, .8, .4], [.71, .22, 6.4, 1.25, .8, .4]] },
  current: { core: '#F4FDFF', cw: .85, cr: .02, cb: 1, halo: '#78E2FF', hw: 2.6, hr: .065, ho: .815, env: '#38AAFF', gw: 6.5, er: .19, eo: .435, pl: '#78E2FF', pw: 4, pr: .11, po: .5, speed: 14, taper: 1.2, bands: [[0, 1, 9.5, .95, 1.8, .6], [0, .6, 4.1, .67, 1.8, .45]] },
};
const RANGE = 400, STEPS = [3, 9, 25, 60, 140, 300, 650, 1400, 3000];
function oldBeam(ui, B, S, boost, time) {
  const at = (s, o, ms) => { const z = B.depth(s), sc = Math.max(z * B.mpp, ms); return add(B.at(s), B.n, o * sc * (S.taper ? Math.min(1, .55 + .45 * s / S.taper) : 1)); }, scale = (s, ms) => Math.max(B.depth(s) * B.mpp, ms);
  const quad = (a, b, lo, hi, ms, c, al, ah) => { const u = s => s / B.L; ui.quad([at(a, lo, ms), at(b, lo, ms), at(b, hi, ms), at(a, hi, ms)], [c, c, c, c], [al, al, ah, ah], [[u(a), .5], [u(b), .5], [u(b), .5], [u(a), .5]]); };
  const layer = (w, r, c, al, sh) => {
    const ms = r / w, cuts = [(ms / B.mpp - B.depth(0)) / ((B.depth(B.L) - B.depth(0)) / B.L || 1e-9), S.taper || 0].sort((x, y) => x - y).filter(s => s > B.s0 && s < B.s1); let f = B.s0; al = Math.min(1, al);
    for (const t of [...cuts, B.s1]) { quad(f, t, -w, -w * sh, ms, c, 0, al); if (sh) quad(f, t, -w * sh, w * sh, ms, c, al, al); quad(f, t, w * sh, w, ms, c, al, 0); f = t; }
  };
  const env = rgb(S.env), halo = rgb(S.halo);
  layer(S.gw, S.er, env, S.eo * boost, 0);
  if (!S.taper) layer(Math.sqrt(S.gw * S.hw), Math.sqrt(S.er * S.hr), env.map((v, i) => (v + halo[i]) / 2), .6 * S.eo * boost, 0);
  layer(S.hw, S.hr, halo, S.ho * boost, S.taper ? 0 : .3); layer(S.cw, S.cr, rgb(S.core), S.cb * boost, S.taper ? .66 : .5);
  if (B.h >= RANGE) return;
  const reach = Math.sqrt(RANGE * RANGE - B.h * B.h), cuts = [], cut = u => { u = clamp(u, B.s0, B.s1); if (!cuts.length || u > cuts[cuts.length - 1] + 1e-3) cuts.push(u); };
  cut(B.sc - reach); for (let i = STEPS.length - 1; i >= 0; i--) cut(B.sc - Math.min(STEPS[i], reach)); cut(B.sc); for (const s of STEPS) cut(B.sc + Math.min(s, reach)); cut(B.sc + reach);
  if (cuts.length < 2) return;
  const ref = Math.floor(cuts[0]), ms = S.pr / S.pw, pc = rgb(S.pl), fade = u => ease((RANGE - Math.hypot(B.h, u - B.sc)) / (.35 * RANGE));
  for (const [ce, wi, wl, sp, duty, al] of S.bands) {
    const ph = fract((ref - S.speed * sp * time) / wl), c = ce * S.pw, h = wi * S.pw, X = s => (s - ref) / wl + ph;
    for (let i = 1; i < cuts.length; i++) {
      const a = cuts[i - 1], b = cuts[i], aa = S.po * al * boost * fade(a), ab = S.po * al * boost * fade(b), px = s => scale(s, ms) / Math.max(1e-6, B.depth(s) * B.mpp), th = h * Math.max(px(a), px(b));
      for (const side of [0, 1]) { const lo = side ? c : c - h, hi = side ? c + h : c, va = scale(a, ms), vb = scale(b, ms);
        ui.quad([at(a, lo, ms), at(b, lo, ms), at(b, hi, ms), at(a, hi, ms)], [pc, pc, pc, pc], side ? [aa, ab, 0, 0] : [0, 0, ab, aa], side ? [[X(a), 0], [X(b), 0], [X(b), vb], [X(a), va]] : [[X(a), -va], [X(b), -vb], [X(b), 0], [X(a), 0]], -1, th, duty); }
    }
  }
}

// ------------------------------------------------------------------ building blocks of the candidates
// Beyond about 60 m the transparency pass cannot store low weights exactly: a lone soft layer comes out as colour x alpha squared. Asking for more alpha there keeps the look constant.
const weight = z => clamp(Math.pow(1 / (1 + z / 200), 8), .01, 1);
export const wanted = (e, z) => e <= 0 ? 0 : Math.min(1, Math.max(e, Math.sqrt(.01 * e / weight(z))));
const NEAR = [0, .4, 1, 2.2, 4.5, 9, 18, 36, 60, 90, 125, 160, 320, 900, 3000, 12000];
function cutsOf(B, extra = [], lo = B.s0, hi = B.s1) {
  const c = []; for (const k of NEAR) c.push(B.sc - k, B.sc + k);
  c.push(...extra, lo, hi); c.sort((a, b) => a - b); const out = []; for (const s of c) if (s >= lo && s <= hi && (!out.length || s > out[out.length - 1] + 1e-3)) out.push(s); return out;
}
const crossover = (B, r, px) => { const dz = dot(B.d, B.cam.f); return Math.abs(dz) < 1e-6 ? -1 : (r / (px * B.mpp) - B.depth(0)) / dz; };
// Looking along the beam from inside it: the part right in front of the eye fades out instead of filling the screen.
// All layers fade together: a core that stayed on its own would still be a bar across the screen a few centimetres off the axis.
const inside = (B, s) => { const D = Math.hypot(B.h, s - B.sc); return 1 - (1 - ease(B.h, .05, .62)) * ease(.1 / Math.max(D, 1e-3), .004, .04); };
// Cross-section in one sheet. rows: [near radius m, half width px, colour, brightness], from the axis outwards; the colours never overlap, so the white core stays white.
function sheet(ui, B, rows, o = {}) {
  const { k = () => 1, w = () => 1, lo = B.s0, hi = B.s1, extra = [] } = o, cuts = cutsOf(B, [...extra, ...rows.filter(r => r[0]).slice(0, 4).map(r => crossover(B, r[0], r[1]))], lo, hi);
  const R = cuts.map(s => { const z = B.depth(s), c = B.at(s), kk = k(s), ww = w(s); return rows.map(([r, px, col, e]) => { const x = Math.max(r, px * B.mpp * z) * ww; return { x, p: add(c, B.n, x), q: add(c, B.n, -x), c: col, a: wanted(e * kk * inside(B, s), z) }; }); });
  for (let i = 1; i < cuts.length; i++) for (let j = 1; j < rows.length; j++) for (const side of ['p', 'q']) {
    const a = R[i - 1][j - 1], b = R[i][j - 1], c = R[i][j], d = R[i - 1][j]; ui.quad([a[side], b[side], c[side], d[side]], [a.c, b.c, c.c, d.c], [a.a, b.a, c.a, d.a], SOLID);
  }
}
// Energy moving TX -> RX: the native soft-dash wave on a scrolled coordinate. The middle leads the edge (lag m), like the flow in a pipe.
// It fades by itself where one wave gets shorter than about 14 pixels, seen under whatever angle, so nothing can shimmer far away or end-on.
function flow(ui, B, time, { wl, v, lag, r0, px0, r1, px1, col, e, duty = 1, k = () => 1, w = () => 1 }) {
  const vis = s => { const D2 = B.h * B.h + sq(s - B.sc); return ease(wl * Math.max(B.h, .3) / (D2 * B.mpp), 14, 46); }, reach = Math.sqrt(Math.max(0, wl * Math.max(B.h, .3) / (14 * B.mpp) - B.h * B.h)); if (!(reach > .5)) return;
  const lo = Math.max(B.s0, B.sc - reach), hi = Math.min(B.s1, B.sc + reach); if (hi - lo < .1) return;
  const near = cutsOf(B, [], lo, hi), cuts = [near[0]]; for (const s of near.slice(1)) { const a = cuts[cuts.length - 1], n = Math.ceil((s - a) / (3 * wl)); for (let i = 1; i <= n; i++) cuts.push(a + (s - a) * i / n); }      // at most 3 waves per piece: half floats stay exact to 1/500 wave
  const X = s => (s - v * time) / wl;
  for (let i = 1; i < cuts.length; i++) {
    const a = cuts[i - 1], b = cuts[i], za = B.depth(a), zb = B.depth(b), ref = Math.floor(X(a) - lag / wl) - 1, ro = (r, px, z, s) => Math.max(r, px * B.mpp * z) * w(s), xa = [ro(r0, px0, za, a), ro(r1, px1, za, a)], xb = [ro(r0, px0, zb, b), ro(r1, px1, zb, b)], g = s => e * vis(s) * k(s) * sq(inside(B, s)), ea = wanted(g(a), za), eb = wanted(g(b), zb), mid = t => .5 * (t[0] + t[1]);
    const row = [[xa[0], xb[0], 1, 0, col], [mid(xa), mid(xb), .42, .3, col], [xa[1], xb[1], 0, 1, dim(col)]];
    for (const sd of [1, -1]) for (let j = 1; j < 3; j++) { const p = row[j - 1], q = row[j], P = (s, x) => add(B.at(s), B.n, sd * x), T = (s, l, y) => [X(s) + lag * l / wl - ref, y];
      ui.quad([P(a, p[0]), P(b, p[1]), P(b, q[1]), P(a, q[0])], [p[4], p[4], q[4], q[4]], [ea * p[2], eb * p[2], eb * q[2], ea * q[2]], [T(a, p[3], .1), T(b, p[3], .1), T(b, q[3], .9), T(a, q[3], .9)], -1, 60000, duty); }
  }
}
const basis = d => { const u = norm(cross(d, Math.abs(d[2]) > .9 ? [1, 0, 0] : [0, 0, 1])); return [u, cross(u, d)]; };
// The collector is a dish: effects on it follow its surface (measured on the released RX by plates.py --depth: flat to 0.25 m, then a 7 cm step and a gentle slope). A new RX model needs its own numbers here.
const dish = r => .07 * ease(r, .18, .30) + .12 * Math.max(0, r - .35);
// Round soft shape in a plane. rows: [radius m, colour, brightness]
function disc(ui, c, u, v, rows, z, k = 1, n = 20) {
  const P = (r, i) => { const a = TAU * i / n; return add(add(c, u, r * Math.cos(a)), v, r * Math.sin(a)); };
  for (let j = 1; j < rows.length; j++) { const [r0, c0, e0] = rows[j - 1], [r1, c1, e1] = rows[j], a0 = wanted(e0 * k, z), a1 = wanted(e1 * k, z); for (let i = 0; i < n; i++) ui.quad([P(r0, i), P(r0, i + 1), P(r1, i + 1), P(r1, i)], [c0, c0, c1, c1], [a0, a0, a1, a1], SOLID); }
}
const thin = (r, w, col, e) => [[Math.max(0, r - w), col, 0], [r, col, e], [r + w, col, 0]];
// Waves in the plane of the optic: rings (arms 0) or spiral arms, moving with `phase`. Per-pixel, from the same soft-dash wave.
function ripples(ui, c, u, v, { r0, r1, wl, arms = 0, phase, col, e, z, duty = 1, n = 28, up }) {
  const P = (r, i) => { const a = TAU * i / n, p = add(add(c, u, r * Math.cos(a)), v, r * Math.sin(a)); return up ? add(p, up, -dish(r)) : p; }, X = (r, i) => r / wl + arms * i / n + fract(phase) + 1, rows = up ? [[r0, 0], [.18, 1], [.30, r1 > .3 ? .75 : 0], ...(r1 > .3 ? [[r1, 0]] : [])] : [[r0, 0], [mix(r0, r1, .3), 1], [r1, 0]];
  for (let j = 1; j < rows.length; j++) { const [a, ka] = rows[j - 1], [b, kb] = rows[j], ea = wanted(e * ka, z), eb = wanted(e * kb, z); for (let i = 0; i < n; i++) ui.quad([P(a, i), P(a, i + 1), P(b, i + 1), P(b, i)], [col, col, col, col], [ea, ea, eb, eb], [[X(a, i), .1], [X(a, i + 1), .1], [X(b, i + 1), .9], [X(b, i), .9]], -1, 60000, duty); }
}
// Camera-facing point of light with a size in metres near and in pixels far away: this is what an end-on beam looks like, at any range (native flares end at 100 m).
function glint(ui, B, p, rows, k) {
  const z = dot(p, B.cam.f); if (z < B.cam.near || k <= 0) return; disc(ui, p, B.cam.r, B.cam.u, rows.map(([r, px, c, e]) => [Math.max(r, px * B.mpp * z), c.map((x, i) => mix(DEEP[i] * .8, x, Math.min(1, .25 + k))), e]), z, k, 16);
}
function streak(ui, B, p, half, w, col, e, up = false) {
  const z = dot(p, B.cam.f); if (z < B.cam.near || e <= 0) return; const u = up ? B.cam.u : B.cam.r, v = up ? B.cam.r : B.cam.u; w = Math.max(w, 1.1 * B.mpp * z);
  for (const s of [1, -1]) for (const t of [1, -1]) { const M = add(p, u, s * half * .3), E = add(p, u, s * half), a = wanted(e, z); ui.quad([p, M, add(M, v, t * w * .7), add(p, v, t * w)], [col, col, col, col], [a, a * .45, 0, 0], SOLID); ui.quad([M, E, E, add(M, v, t * w * .7)], [col, col, col, col], [a * .45, 0, 0, 0], SOLID); }
}
// A soft thread along pts: [position, half width m, brightness]; bright in the middle, coloured at the rim.
function thread(ui, B, pts, hot, col) {
  const N = pts.length, side = pts.map((p, i) => { const t = sub(pts[Math.min(N - 1, i + 1)][0], pts[Math.max(0, i - 1)][0]); return norm(cross(t, p[0])); });
  for (let i = 1; i < N; i++) { const [p, wp, ep] = pts[i - 1], [q, wq, eq] = pts[i], zp = dot(p, B.cam.f), zq = dot(q, B.cam.f); if (zp < B.cam.near || zq < B.cam.near) continue; const a = wanted(ep, zp), b = wanted(eq, zq); for (const s of [1, -1]) ui.quad([p, q, add(q, side[i], s * wq), add(p, side[i - 1], s * wp)], [hot, hot, dim(col, .7), dim(col, .7)], [a, b, 0, 0], SOLID); }
}

// ------------------------------------------------------------------ time line, shared by all: the light levels are those of Game/LaserBeam.Glow.cs, synchronous with the sounds
export function phase(t, blocked = false) {
  const x = clamp(t / START), a = t - START, p = t - STOP, flash = a >= 0 && a < .35 ? sq(1 - a / .35) : 0;
  if (t < START) { const c = .8 * ease(x) * (1 - .55 * ease(x, .93, 1)); return { mode: 'charge', x, a: -1, p: -1, flash: 0, tx: c, rx: 0 }; }
  if (p < 0) return { mode: 'on', x: 1, a, p: -1, flash, tx: .7 + .3 * flash, rx: Math.min(1, a / .12) };
  return { mode: blocked ? 'blocked' : 'stop', x: 1, a, p, flash: 0, tx: .7 * sq(clamp(1 - p / .4)), rx: sq(clamp(1 - p / .35)) };
}
const WHITE = rgb('#FFFFFF'), ICE = rgb('#E6FAFF'), CYAN = rgb('#5FE0FF'), SEA = rgb('#1FB4FF'), DEEP = rgb('#1C7BFF'), VIOLET = rgb('#8E86FF');
const dim = (c, k = .25) => c.map(x => x * k);      // rim colour: colour and alpha fall together, so an edge fades quadratically and shows no band after tone mapping

// ------------------------------------------------------------------ A  Precision Photonic
function precision(ui, B, e, ph, t) {
  const [u, v] = basis(B.d), z = dot(e.tx, B.cam.f), zr = dot(e.rx, B.cam.f), D = 1 - clamp(ph.p / .12), on = ph.mode === 'on' ? Math.min(1, ph.a / .05) : ph.mode === 'stop' ? D * D : 0, facing = ease(-dot(B.d, norm(e.tx)), .05, .45), facingR = ease(dot(B.d, norm(e.rx)), .05, .45);
  if (on > 0) { const w = (ph.mode === 'stop' ? .35 + .65 * D : 1) + .7 * ph.flash, tp = s => w * Math.min(1, .6 + .4 * s / 1.2), g = on * (1 + .5 * ph.flash);
    sheet(ui, B, [[0, 0, WHITE, 1], [.0075, .72, WHITE, 1], [.0125, 1.3, CYAN, .50], [.027, 2.0, CYAN, .17], [.052, 3.0, SEA, .06], [.105, 4.8, dim(SEA), 0]], { k: () => g, w: tp, extra: [.6, 1.2] }); }
  if (ph.mode === 'charge') {      // the lens focuses: three fine rings close one after the other into a point
    for (let i = 0; i < 3; i++) { const q = clamp((ph.x - .08 - .24 * i) / .44), r = mix(.385, .035, q * q * (3 - 2 * q)); if (q > 0 && q < 1) disc(ui, e.txp, u, v, thin(r, .011 + .004 * (1 - q), CYAN, .75 * Math.sin(Math.PI * Math.pow(q, .8))), z, 1, 36); }
    glint(ui, B, e.txp, [[0, 0, WHITE, 1], [.018, .8, WHITE, 1], [.045, 1.6, CYAN, .45], [.13, 3, dim(SEA), 0]], ph.tx * 1.1 * facing);
  }
  const k = on + (ph.mode === 'stop' ? .6 * sq(clamp(1 - ph.p / .4)) * (1 - on) : 0);
  if (k > 0) {      // diffraction figure of a perfect lens: disc, one clear ring, one faint ring, a fine cross
    disc(ui, e.txp, u, v, thin(.115, .014, CYAN, .5), z, k, 36); disc(ui, e.txp, u, v, thin(.195, .012, SEA, .2), z, k, 36);
    glint(ui, B, e.txp, [[0, 0, WHITE, 1], [.030, 2.2, WHITE, 1], [.055, 4, CYAN, .4], [.17, 11, dim(SEA), 0]], k * facing * (1 + .5 * ph.flash)); streak(ui, B, e.txp, .52 + .3 * ph.flash, .008, ICE, .8 * k * facing); streak(ui, B, e.txp, .24 + .15 * ph.flash, .007, ICE, .6 * k * facing, true);
    glint(ui, B, e.rxp, [[0, 0, WHITE, 1], [.022, 1.8, WHITE, 1], [.045, 3.4, CYAN, .4], [.15, 9, dim(SEA), 0]], k * facingR); disc(ui, e.rxp, u, v, thin(.10, .012, CYAN, .5), zr, k, 36); disc(ui, e.rxp, u, v, thin(.17, .011, SEA, .2), zr, k, 36);
  }
  if (ph.a >= 0 && ph.a < .32) { const q = ph.a / .32, r = mix(.06, .40, 1 - sq(1 - q)); for (const [c, zz] of [[e.txp, z], [e.rxp, zr]]) disc(ui, c, u, v, thin(r, .008, CYAN, .75 * sq(1 - q)), zz, 1, 40); }      // ignition: one clean ring at each optic
  if (ph.mode === 'stop' && ph.p < .3) disc(ui, e.txp, u, v, thin(mix(.195, .02, ease(ph.p / .3)), .012, CYAN, .6 * (1 - ph.p / .3)), z, 1, 36);      // the iris closes
}

// ------------------------------------------------------------------ B  Energy Stream
function stream(ui, B, e, ph, t) {
  const [u, v] = basis(B.d), z = dot(e.tx, B.cam.f), zr = dot(e.rx, B.cam.f), live = ph.mode === 'on' || ph.mode === 'stop' && ph.p < .2, facing = ease(-dot(B.d, norm(e.tx)), .05, .45), facingR = ease(dot(B.d, norm(e.rx)), .05, .45);
  if (live) {      // the front reaches RX after 0.12 s, exactly when the RX light comes up; at the end the stream drains the same way
    const soft = .16 * B.L, front = ph.mode === 'on' ? ph.a / .12 * (B.L + soft) : 1e9, tail = ph.mode === 'stop' ? ph.p / .2 * (B.L + soft) - soft : -1e9, k = s => clamp((front - s) / soft) * clamp((s - tail) / soft), ex = [front - soft, front, tail, tail + soft, .5, 1.2], w = s => Math.min(1, .5 + .5 * s / 1.6) * (1 + .35 * ph.flash), g = s => k(s) * (1 + .4 * ph.flash);
    sheet(ui, B, [[0, 0, ICE, 1], [.0095, .72, ICE, 1], [.018, 1.4, CYAN, .28], [.042, 2.6, SEA, .075], [.064, 4.0, DEEP, .032], [.112, 6.2, dim(DEEP), 0]], { k: g, w, extra: ex });
    const c = rgb('#7FE4FF'), f = { k: g, w, col: c };
    flow(ui, B, t, { ...f, wl: 6.2, v: 9.5, lag: 1.1, r0: .010, px0: .8, r1: .070, px1: 4.6, e: .42, duty: .55 }); flow(ui, B, t, { ...f, wl: 2.6, v: 7, lag: .5, r0: .010, px0: .8, r1: .045, px1: 3.1, e: .15, duty: .7 });
    flow(ui, B, t, { ...f, wl: 80, v: 105, lag: 10, r0: .010, px0: .8, r1: .10, px1: 4.6, e: .30, duty: .7 }); flow(ui, B, t, { ...f, wl: 900, v: 1050, lag: 90, r0: .012, px0: .8, r1: .11, px1: 4.6, e: .32, duty: .7 });      // the same stream for viewers 0.1 - 1 km and 1 - 5 km away
  }
  if (ph.mode === 'charge') { const g = ease(ph.x, .02, .8) * (1 - .5 * ease(ph.x, .93, 1)), run = 1.1 * t + 1.3 * sq(t) / START; ripples(ui, e.txp, u, v, { r0: .05, r1: .40, wl: .15, phase: run, col: SEA, e: .75 * g, z }); ripples(ui, e.txp, u, v, { r0: .03, r1: .26, wl: .095, phase: run * 1.37 + .4, col: CYAN, e: .55 * g, z }); }
  const s = ph.mode === 'stop' ? sq(clamp(1 - ph.p / .4)) : 1, kt = ph.mode === 'blocked' ? 0 : ph.mode === 'charge' ? ph.tx : s, r = ph.mode === 'charge' ? .5 + .5 * ph.x : 1;
  if (kt > 0) glint(ui, B, e.txp, [[0, 0, WHITE, 1], [.030 * r, 2.2, ICE, .95], [.070 * r, 4.5, CYAN, .36], [.15 * r, 8, SEA, .085], [.27 * r, 14, dim(DEEP), 0]], kt * facing * (1 + .3 * ph.flash));
  const kr = ph.mode === 'on' ? ease(ph.a, .10, .22) : ph.mode === 'stop' ? 1 - ease(ph.p, .12, .42) : 0;
  if (kr > 0) {      // arriving energy spreads over the collector in soft rings
    ripples(ui, e.rxp, u, v, { r0: .04, r1: .46, wl: .17, phase: -t * 1.5, col: SEA, e: .60 * kr, z: zr, up: B.d }); ripples(ui, e.rxp, u, v, { r0: .03, r1: .30, wl: .11, phase: -t * 1.9, col: CYAN, e: .32 * kr, z: zr, up: B.d });
    glint(ui, B, e.rxp, [[0, 0, WHITE, 1], [.028, 2, ICE, .95], [.066, 4, CYAN, .36], [.15, 7, SEA, .085], [.28, 12, dim(DEEP), 0]], kr * facingR);
  }
}

// ------------------------------------------------------------------ C  Quantum Filament
const STRAND = [{ hot: rgb('#C4F6FF'), col: rgb('#45D6FF'), f: 0, m: 9.1 }, { hot: rgb('#A6D2FF'), col: rgb('#2E93FF'), f: TAU / 3 + .25, m: 7.3 }, { hot: rgb('#CFC2FF'), col: rgb('#8A7BFF'), f: 2 * TAU / 3 - .2, m: 11.7 }];
function filament(ui, B, e, ph, t) {
  const [u, v] = basis(B.d), z = dot(e.tx, B.cam.f), zr = dot(e.rx, B.cam.f), facing = ease(-dot(B.d, norm(e.tx)), .05, .45), facingR = ease(dot(B.d, norm(e.rx)), .05, .45);
  const q = ph.mode === 'stop' ? clamp(ph.p / .25) : 0, on = ph.mode === 'on' ? Math.min(1, ph.a / .05) : ph.mode === 'stop' ? sq(1 - q) : 0, open = ph.mode === 'on' ? 1 + 1.5 * sq(1 - clamp(ph.a / .5)) : 1 + 1.4 * q;
  if (on > 0) {
    const far = s => ease(B.depth(s), 14, 42), g = on * (1 + .4 * ph.flash), tp = s => Math.min(1, .5 + .5 * s / 1.5);
    sheet(ui, B, [[0, 0, DEEP, .12], [.030, 1.2, DEEP, .095], [.065, 2.4, DEEP, .040], [.135, 4.4, dim(VIOLET), 0]], { k: () => g, w: s => tp(s) * (1 + .3 * (open - 1)), extra: [.7, 1.5] });
    sheet(ui, B, [[0, 0, ICE, 1], [.008, .68, ICE, 1], [.016, 1.3, CYAN, .45], [.036, 2.6, DEEP, 0]], { k: s => g * far(s), w: tp, lo: Math.max(B.s0, B.sc - 1e6), extra: [14, 20, 28, 42].map(d => crossover(B, d * B.mpp, 1)) });      // beyond 14 - 42 m the threads are finer than a pixel and become one steady line
    const step = d => d < 12 ? (B.h < 1.5 ? .168 : .28) : d < 26 ? (B.h < 1.5 ? .28 : .42) : .84, half = 44;
    if (B.h < 42) for (const S of STRAND) {
      const pts = []; let s = Math.max(B.s0, B.sc - half), hi = Math.min(B.s1, B.sc + half); s = Math.max(B.s0, Math.floor(s / .84) * .84);      // fixed lattice along the beam: points never swim with the camera
      for (;;) {
        const zz = B.depth(s), ends = Math.min(1, s / 1.8, (B.L - s) / 1.8), w = TAU * (s - 1.7 * t) / 3.4 + S.f, R = .044 * (.60 + .40 * Math.sin(TAU * (s - .6 * t) / S.m + S.f * 2)) * open * ease(ends), c = Math.cos(w), n = Math.sin(w), P = add(add(B.at(s), u, R * c), v, R * n);
        const front = .5 - .5 * dot(add(u.map(x => x * c), v, n), norm(B.at(s))), pulse = .82 + .18 * Math.sin(TAU * (s - 5.5 * t) / (S.m * .8) + S.f * 3);
        pts.push([P, Math.max(.0115, 1.25 * B.mpp * zz), g * (1 - far(s)) * mix(.42, .95, front) * pulse * ease(half - Math.abs(s - B.sc), 0, 8) * inside(B, s)]);
        if (s >= hi) break; const l = Math.abs(s - B.sc); s = Math.min(hi, (Math.floor(s / step(l) + 1e-6) + 1) * step(l));
      }
      thread(ui, B, pts, S.hot, S.col);
    }
  }
  // threads of light wind into the lens while charging and unwind on the collector
  const arcs = (c, zz, r1, turn, wind, k, up) => { if (k > .01) for (const S of STRAND) { const pts = []; for (let i = 0; i <= 14; i++) { const x = i / 14, r = r1 * Math.pow(x, 1.15) + .004, a = S.f + turn + wind * x; const p = add(add(c, u, r * Math.cos(a)), v, r * Math.sin(a)); pts.push([up ? add(p, B.d, -dish(r)) : p, Math.max(.012, 1.1 * B.mpp * zz), k * Math.pow(1 - x, .8) * ease(x, -.05, .1)]); } thread(ui, B, pts, S.hot, S.col); } };
  if (ph.mode === 'charge') { const g = ease(ph.x, .02, .5) * (1 - .4 * ease(ph.x, .93, 1)); arcs(e.txp, z, mix(.39, .13, ease(ph.x, .25, 1)), -(1.6 * t + 1.5 * sq(t) / START), 2.6, .95 * g); }
  const s = ph.mode === 'stop' ? sq(clamp(1 - ph.p / .4)) : 1, kt = ph.mode === 'blocked' ? 0 : ph.mode === 'charge' ? ph.tx : s, kr = ph.mode === 'on' ? ease(ph.a, .04, .16) : ph.mode === 'stop' ? sq(clamp(1 - ph.p / .35)) : 0;
  if (kt > 0) glint(ui, B, e.txp, [[0, 0, WHITE, 1], [.024, 2, ICE, .95], [.060, 4, CYAN, .40], [.13, 7.5, DEEP, .13], [.23, 12, dim(VIOLET), 0]], kt * facing * (1 + .4 * ph.flash));
  if (kt > 0 && ph.mode !== 'charge') arcs(e.txp, z, .13, -2.2 * t, 2.2, .5 * kt);
  if (kr > 0) { arcs(e.rxp, zr, .42, 1.8 * t, -2.4, .9 * kr, true); glint(ui, B, e.rxp, [[0, 0, WHITE, 1], [.022, 1.8, ICE, .95], [.055, 3.6, CYAN, .40], [.12, 6.5, DEEP, .13], [.22, 11, dim(VIOLET), 0]], kr * facingR); }
}

// ------------------------------------------------------------------ one frame of one variant
export const VARIANTS = {
  released: { name: 'Released v1.0.1', draw: null }, current: { name: 'Current build', draw: null },
  A: { name: 'A  Precision Photonic', draw: precision }, B: { name: 'B  Energy Stream', draw: stream }, C: { name: 'C  Quantum Filament', draw: filament },
};
// Native lens flares (additive, up to 100 m): [half size m, colour, multiplier, texture 0 glow | 1 streak, half height]. Released and current as in the flare definitions; the candidates use the glow only, smaller.
const FLARES = {
  released: { tx: [[.64, '#E8FAFF', 4], [2.6, '#1EC8FF', .6]], rx: [[.56, '#E8FAFF', 4], [2.8, '#1EC8FF', .6]] }, current: { tx: [[.48, '#E8FAFF', 4], [1.9, '#1EC8FF', .6], [2, '#40C8FF', 1.5, 1, .12]], rx: [[.56, '#E8FAFF', 4], [2.8, '#1EC8FF', .6]] },
  A: { tx: [[.20, '#F2FCFF', 4]], rx: [[.17, '#F2FCFF', 4]] }, B: { tx: [[.34, '#E8FAFF', 3.2], [1.0, '#1EB4FF', .40]], rx: [[.30, '#E8FAFF', 3.2], [1.1, '#1EB4FF', .40]] }, C: { tx: [[.24, '#EAF4FF', 3.6], [.62, '#5A78FF', .32]], rx: [[.22, '#EAF4FF', 3.6], [.62, '#5A78FF', .32]] },
};
export function build(ui, id, cam, t, { A = A0, R = R0, blocked = false } = {}) {
  ui.clear(); ui.all = !VARIANTS[id].draw; const ph = phase(t, blocked), B = frame(cam, A, R), d = norm(sub(R, A)), rel = p => sub(p, cam.pos), off = Math.min(.06, len(sub(R, A)) / 4), e = { tx: rel(A), rx: rel(R), txp: rel(add(A, d, off)), rxp: rel(add(R, d, -off)) };
  if (ph.mode === 'blocked' && B) {      // the existing red diagnostic line, up to the obstacle
    const F = frame(cam, A, add(A, d, Math.min(len(sub(R, A)) * .6, 400))); if (F) { const c = [1, 0, 0], w = 1.6, P = (s, y) => add(F.at(s), F.n, y * w * F.mpp * F.depth(s)), q = cutsOf(F); for (let i = 1; i < q.length; i++) ui.quad([P(q[i - 1], -1), P(q[i], -1), P(q[i], 1), P(q[i - 1], 1)], [c, c, c, c], [1, 1, 1, 1], [[0, -1], [1, -1], [1, 1], [0, 1]], -1, -1.25); }
  }
  const V = VARIANTS[id];
  if (V.draw) { if (B) V.draw(ui, B, e, ph, t); }
  else if (B) {
    const old = id === 'released', a = ph.a, fl = old ? .4 : .5; let boost = 0;
    if (ph.mode === 'on') boost = (old ? 1 : Math.min(1, a / .05)) * (1 + fl * ph.flash); else if (!old && (ph.mode === 'stop' || ph.mode === 'blocked') && ph.p < .12) boost = sq(1 - ph.p / .4);      // the current build also draws its afterglow after an obstruction
    if (boost > 0) oldBeam(ui, B, OLD[id], boost, t);
  }
  let tx = ph.tx, rx = ph.rx, ptx = id === 'released' ? 36 : 28; if (id === 'released') tx = ph.mode === 'charge' ? .9 * ease(ph.x) : ph.mode === 'on' ? .55 + .45 * ph.flash : .55 * sq(clamp(1 - ph.p / .35));
  const flares = []; for (const [end, lv, pk, lc] of [['tx', tx, ptx, [.55, .9, 1]], ['rx', rx, 30, [.12, .65, 1]]]) { const p = e[end + 'p'], D = len(p), fall = D > 100 ? 0 : D > 80 ? 1 - (D - 80) / 20 : 1; if (lv > .004 && fall > 0) for (const [r, c, m, tex = 0, r2] of FLARES[id][end]) flares.push({ p, r: r * fall, r2: (r2 ?? r) * fall, tex, c: rgb(c), k: m * 6 / 4 * fall * fall, light: lc.map(x => x * pk * lv) }); }
  return { ph, light: { tx: tx * ptx / 28, rx }, flares };
}
