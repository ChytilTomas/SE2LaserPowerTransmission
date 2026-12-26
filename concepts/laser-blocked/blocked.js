// Three proposals for the look of a blocked link, in the vocabulary of beams.js (same quads, same vertex format). bundled after beams.js, so its helpers are in scope.
// Rules shared by all: the working beam is cyan-white, steady and unbroken, so a blocked one is never cyan and never steady; every width and mark has a floor in pixels, so
// the line can be followed at any range; the end of the line is marked on the obstacle, facing back along the beam.
const AMBER = rgb('#FFB02E'), AMBERHOT = rgb('#FFE2A0'), RED = rgb('#FF2B1C'), REDHOT = rgb('#FFD9C8'), CORAL = rgb('#FF6A3D'), GHOST = rgb('#7FA6B8');
const HITFOR = L => L > 1000 ? 24700 : 15.036;      // metres from the TX lens to the obstacle
function cutBeam(cam, B) { const H = Math.min(HITFOR(B.L), B.L), A = add(cam.pos, B.a), F = frame(cam, A, add(A, B.d, H)), p = add(B.a, B.d, H - .03); return { F, H, p, z: dot(p, cam.f), uv: basis(B.d) }; }
const ringAt = (ui, C, B, r, w, px, col, e, n = 40) => { if (C.z < B.cam.near || e <= 0) return; const m = B.mpp * C.z, s = Math.max(1, px * m / r); disc(ui, C.p, C.uv[0], C.uv[1], thin(r * s, Math.max(w, 1.1 * m), col, e), C.z, 1, n); };
const mark = (ui, C, B, r0, r1, w, px, col, e, turn = 0, n = 4) => {      // n short bars pointing at the hit
  if (C.z < B.cam.near) return; const m = B.mpp * C.z, s = Math.max(1, px * m / r1); w = Math.max(w * s, 1.0 * m); const a = wanted(e, C.z);
  for (let i = 0; i < n; i++) { const q = TAU * i / n + turn, d = add(C.uv[0].map(x => x * Math.cos(q)), C.uv[1], Math.sin(q)), o = add(C.uv[0].map(x => -x * Math.sin(q)), C.uv[1], Math.cos(q)); const P = (r, y) => add(add(C.p, d, r * s), o, y * w); ui.quad([P(r0, -1), P(r1, -1), P(r1, 1), P(r0, 1)], [col, col, col, col], [a, a, a, a], SOLID); }
};
// Dashes at every range: each length shows only where the next shorter one has become finer than about 30 pixels.
function dashes(ui, F, time, list, o) {
  const vis = (s, wl) => ease(wl * Math.max(F.h, .3) / ((F.h * F.h + sq(s - F.sc)) * F.mpp), 14, 46);
  list.forEach(([wl, v], i) => flow(ui, F, time, { lag: 0, r0: 0, px0: 0, ...o, wl, v, k: s => (o.k ? o.k(s) : 1) * (i ? 1 - vis(s, list[i - 1][0]) : 1) }));
}
// 1  Amber Guide: a broken line that walks towards the obstacle and ends in a sight mark
function guide(ui, B, e, ph, t) {
  precision(ui, B, e, ph, t); if (ph.mode !== 'blocked') return; const C = cutBeam(B.cam, B), F = C.F, g = ease(ph.p, 0, .18); if (!F) return;
  sheet(ui, F, [[0, 0, AMBER, .10], [.009, .7, AMBER, .08], [.040, 2.4, dim(AMBER), 0]], { k: () => g });
  dashes(ui, F, t, [[1.5, 2.4], [9, 12], [60, 70], [400, 420], [2600, 2400]], { k: () => g, col: AMBER, r1: .024, px1: 2.3, e: 1.6, duty: .5 });
  const b = .5 + .5 * Math.sin(TAU * t / 1.6); ringAt(ui, C, B, .42 + .05 * b, .018, 15 + 2 * b, AMBER, g); ringAt(ui, C, B, .13, .014, 5, AMBERHOT, .9 * g); mark(ui, C, B, .32, .66, .018, 24, AMBERHOT, g);
  glint(ui, B, C.p, [[0, 0, AMBERHOT, 1], [.02, 1.6, AMBER, .8], [.12, 6, dim(AMBER), 0]], g); glint(ui, B, e.txp, [[0, 0, AMBER, .6], [.03, 2, AMBER, .35], [.10, 5, dim(AMBER), 0]], g);
}
// 2  Red Burn: the same fine beam, but red, restless, and visibly burning where it stops
const SPARKS = Array.from({ length: 22 }, (_, i) => { const h = k => fract(Math.sin((i + 1) * 12.9898 * k) * 43758.5453); return { f: h(1), l: .35 + .5 * h(2), a: TAU * h(3), o: .5 + 2.6 * h(4), n: 1.0 + 2.2 * h(5) }; });
function burn(ui, B, e, ph, t) {
  precision(ui, B, e, ph, t); if (ph.mode !== 'blocked') return; const C = cutBeam(B.cam, B), F = C.F, g = ease(ph.p, 0, .06); if (!F) return; const fl = .86 + .09 * Math.sin(t * 37) * Math.sin(t * 13.7) + .05 * Math.sin(t * 91), hot = fl * (1 + 1.2 * sq(clamp(1 - ph.p / .35)));
  sheet(ui, F, [[0, 0, REDHOT, .75], [.0055, .55, REDHOT, .7], [.013, 1.35, RED, .62], [.034, 2.7, RED, .16], [.085, 5, dim(RED), 0]], { k: () => g * fl });
  glint(ui, B, C.p, [[0, 0, WHITE, 1], [.045, 2.2, REDHOT, 1], [.10, 4, CORAL, .55], [.42, 13, dim(RED), 0]], g * hot); streak(ui, B, C.p, .75 * hot, .012, CORAL, .7 * g); streak(ui, B, C.p, .38 * hot, .010, CORAL, .5 * g, true); ringAt(ui, C, B, .17, .05, 5, RED, .55 * g * fl, 28);
  if (C.z > B.cam.near && C.z < 160) for (const s of SPARKS) {      // glowing drops, thrown back from the surface and falling
    const q = fract(t / s.l + s.f), at = x => { const k = x * s.l, r = s.o * k * .55, c = add(add(add(C.p, B.d, -s.n * k * .6), C.uv[0], r * Math.cos(s.a)), C.uv[1], r * Math.sin(s.a)); return [c[0], c[1], c[2] - 3.2 * k * k]; }, k = g * (1 - q) * Math.min(1, ph.p / .1);
    if (k > .02) thread(ui, B, [0, 1, 2].map(i => { const x = Math.max(0, q - .06 * (2 - i)); return [at(x), Math.max(.007, .7 * B.mpp * C.z), k * (.3 + .35 * i)]; }), REDHOT, CORAL);
  }
  glint(ui, B, e.txp, [[0, 0, REDHOT, .8], [.025, 1.8, RED, .5], [.09, 5, dim(RED), 0]], g * fl);
}
// 3  Probe Pulse: a faint line; every 1.5 s a bright pulse runs to the obstacle and bursts there; a dotted ghost shows the missing rest up to RX
function probe(ui, B, e, ph, t) {
  precision(ui, B, e, ph, t); if (ph.mode !== 'blocked') return; const C = cutBeam(B.cam, B), F = C.F, g = ease(ph.p, 0, .2); if (!F) return; const T0 = 1.5, q = (ph.p % T0) / T0, run = clamp(q / .5), head = C.H * run, len_ = .22 * C.H, hit = q > .5 ? (q - .5) / .5 : -1;
  sheet(ui, F, [[0, 0, CORAL, .30], [.009, .75, CORAL, .26], [.040, 2.4, dim(RED), 0]], { k: () => g });
  if (run < 1 || hit < .25) { const k = s => { const d = head - s; return d < 0 ? 0 : sq(clamp(1 - d / len_)) * g * (hit < 0 ? 1 : 1 - hit / .25); }; sheet(ui, F, [[0, 0, REDHOT, 1], [.012, 1.1, REDHOT, 1], [.026, 2.0, CORAL, .7], [.09, 5, dim(RED), 0]], { k, lo: Math.max(F.s0, head - len_), hi: Math.min(F.s1, head + .001), extra: [.25, .5, .75].map(x => head - x * len_) }); }
  if (hit >= 0) { const o = 1 - sq(1 - hit); ringAt(ui, C, B, mix(.06, .95, o), .024, mix(3, 34, o), CORAL, 1.2 * sq(1 - hit)); if (hit > .16) { const o2 = 1 - sq(1 - (hit - .16) / .84); ringAt(ui, C, B, mix(.05, .60, o2), .018, mix(2, 22, o2), REDHOT, .9 * sq(1 - o2)); } }
  glint(ui, B, C.p, [[0, 0, REDHOT, 1], [.03, 2, CORAL, .9], [.14, 7, dim(RED), 0]], g * (.55 + (hit >= 0 ? .9 * sq(1 - hit) : 0))); mark(ui, C, B, .20, .42, .016, 16, CORAL, .85 * g, Math.PI / 4);
  const G = B.L - C.H > 1 ? frame(B.cam, add(add(B.cam.pos, B.a), B.d, C.H + .6), add(add(B.cam.pos, B.a), B.d, B.L)) : null; if (G) { dashes(ui, G, 0, [[.9, 0], [6, 0], [40, 0], [260, 0], [1700, 0]], { k: () => g, col: GHOST, r1: .014, px1: 1.5, e: .7, duty: .4 }); }
  glint(ui, B, e.txp, [[0, 0, CORAL, .7], [.025, 1.8, CORAL, .4], [.09, 5, dim(RED), 0]], g * (run < .3 && q < .5 ? 1.3 : .7));
}
// The view cameras. Obstacle: a hull wall whose front stands 15 m in front of the TX lens. Views with "wall" have two plates: before and after it moved into the beam.
Object.assign(VIEWS, {
  bside: { title: 'Side, 20 m away', pos: [20, -8, 5], look: [0, -10, 1.8], fov: 60, rx: R0 }, bhit: { title: 'At the obstacle, 5 m', pos: [3.2, -12.6, 3.6], look: [0, -16.6, 2.65], fov: 60, rx: R0 },
  btx: { title: 'Beside the TX head, along the beam', pos: [2.4, -1.2, 3.9], look: [0, -17, 2.4], fov: 60, rx: R0 }, bfar: { title: '1.6 km away, obstacle at 25 km', pos: [1500, -24000, 260], look: [0, -24700, 60], fov: 60, rx: KM50 },
});
for (const k of ['bside', 'bhit', 'btx']) VIEWS[k + 'w'] = VIEWS[k];
for (const [id, name, draw] of [['now', 'Today: red line', precision], ['P1', '1  Amber Guide', guide], ['P2', '2  Red Burn', burn], ['P3', '3  Probe Pulse', probe]]) { VARIANTS[id] = { name, draw, own: id !== 'now' }; FLARES[id] = FLARES.A; }
