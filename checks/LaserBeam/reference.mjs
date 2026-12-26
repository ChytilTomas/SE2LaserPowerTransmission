// node reference.mjs OUT : the approved beam A of concepts/laser-vfx and the approved "Amber Guide" of concepts/laser-blocked as numbers, for Program.cs.
import fs from 'node:fs'; import * as V from '../../concepts/laser-vfx/beams.js';
const read = f => fs.readFileSync(new URL('../../concepts/' + f, import.meta.url), 'utf8');      // blocked.js is written to be joined to beams.js
const G = await import('data:text/javascript;base64,' + Buffer.from(read('laser-vfx/beams.js') + '\n' + read('laser-blocked/blocked.js') + '\nexport { guide, frame, HITFOR };').toString('base64'));
const unhalf = h => { const e = h >> 10 & 31, m = h & 1023, s = h & 0x8000 ? -1 : 1; return s * (e ? (1 + m / 1024) * 2 ** (e - 15) : m * 2 ** -24); };
const ui = new V.UI(), out = [], T = [.6, 1.5, 2.35, 2.41, 2.5, 2.7, 3, 6.9, 7.23, 7.3, 7.5];
for (const [name, v] of Object.entries(V.VIEWS)) for (const t of T) {
  const c = V.camera(v.pos, v.look, v.fov, 1080), { ph } = V.build(ui, 'A', c, t, { R: v.rx }), rel = p => p.map((x, i) => x - v.pos[i]), q = [];
  for (let i = 0; i < ui.quads * 4; i++) q.push(ui.f[i * 7], ui.f[i * 7 + 1], ui.f[i * 7 + 2], ...ui.b.subarray(i * 28 + 12, i * 28 + 16));
  out.push({ name: `${name} ${t}`, view: [...c.f, ...c.r, ...c.u, c.near, c.mpp], tx: rel(V.A0), rx: rel(v.rx), phase: [['charge', 'on', 'stop'].indexOf(ph.mode) + 1, ph.x, ph.a, ph.p, ph.flash, ph.tx], q });
}
for (const [name, v] of Object.entries(G.VIEWS)) for (const t of [.03, .1, .5, 1.37, 5.7, 61.3]) {
  const c = V.camera(v.pos, v.look, v.fov, 1080), B = G.frame(c, V.A0, v.rx), g = new G.UI(), q = []; if (!B) continue;
  const at = s => B.a.map((x, i) => x + B.d[i] * s), H = Math.min(G.HITFOR(B.L), B.L);
  G.guide(g, B, { tx: B.a, rx: at(B.L), txp: at(.06), rxp: at(B.L - .06) }, { mode: 'blocked', x: 1, a: 9, p: t, flash: 0, tx: 0, rx: 0 }, t);
  for (let i = 0; i < g.quads * 4; i++) q.push(g.f[i * 7], g.f[i * 7 + 1], g.f[i * 7 + 2], ...g.b.subarray(i * 28 + 12, i * 28 + 16));
  const uv = []; for (let i = 0; i < g.quads * 4; i++) uv.push(...[8, 9, 10, 11, 13].map(k => unhalf(g.h[i * 14 + k])));
  out.push({ name: `blocked ${name} ${t}`, view: [...c.f, ...c.r, ...c.u, c.near, c.mpp], tx: B.a, rx: at(H), guide: t, q, uv });
}
fs.writeFileSync(process.argv[2], JSON.stringify(out));
