// Writes <role>_Damaged.fbx/.model(+meta): the "Deformed" counterpart of the Fractured model (native blocks use a distinct DamagedModel).
// Same GROUP/material parts as _Fractured so damaged fracture groups map 1:1; vertices get a bend plus broad dents that depend on position only, so shared edges stay closed; normals follow.
// The dents of base, arm and head are those of the intact base, Yoke and Optics: the parked arm and head look like the aiming ones the plugin draws, so impact marks still lie on them when the block breaks.
// Where two pieces meet the metal is torn: points on a cut move up to TEAR more, across the cut and so along the plates. In any other direction the broken faces would come out through them.
// Usage: node make-damaged.cjs   (rerun after regenerating the Fractured FBX; IDs are stable)
const fs = require('fs'), path = require('path'), crypto = require('crypto');
const root = path.join(__dirname, 'LaserPowerEndpoints/Assets');
const guid = seed => { const h = crypto.createHash('sha1').update(seed).digest('hex'); return `${h.slice(0,8)}-${h.slice(8,12)}-5${h.slice(13,16)}-8${h.slice(17,20)}-${h.slice(20,32)}`; };
// Broad dents instead of noise per vertex: everything within a dent moves together, so bolts, lamps and seams stay whole and only bend with the metal under them.
let zLo = 0, zHi = 1, dents = [], whole = null;
const TEAR = 0.022, PIVOT = { TX: 2.70, RX: 3.95 };      // PIVOT: the arm and head stand this much higher in the block
// The walls of the two pods are flat and coarse: in a dent the screen, lamp, grilles, lettering and labels on them would sink in. Each pod moves in one piece; the dent fades in over FADE around it.
const pods = (from, top) => [1, -1].map(s => [[s > 0 ? from : -2.5, -0.6, top], [s > 0 ? 2.5 : -from, 0.6, top + 1.02]]), PODS = { TX: pods(1.25, 1.14), RX: pods(0.9, -0.11) }, FADE = 0.2;
const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]], len = a => Math.hypot(...a), unit = a => { const l = len(a) || 1; return a.map(v => v / l); };
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
function setDents(points, normals) {
  // Spread over the outside: each next centre is the surface point farthest from the ones before it, starting at the outermost.
  const c = [0, 1, 2].map(k => (points.reduce((m, p) => Math.min(m, p[k]), 1e9) + points.reduce((m, p) => Math.max(m, p[k]), -1e9)) / 2);
  const out = points.map((p, i) => i).filter(i => unit(sub(points[i], c)).reduce((s, v, k) => s + v * normals[i][k], 0) > 0.45);
  const size = Math.max(...out.map(i => len(sub(points[i], c)))); dents = [];
  const score = new Map(out.map(i => [i, len(sub(points[i], c)) * 0.3]));
  for (let n = 0; n < 9; n++) {
    const i = [...score].reduce((m, e) => (e[1] > m[1] ? e : m))[0];
    dents.push({ at: points[i], push: normals[i].map(v => -v), r: size * (n % 3 === 0 ? 0.42 : 0.26), depth: size * (n % 3 === 0 ? 0.050 : 0.034) });
    for (const j of out) score.set(j, Math.min(n ? score.get(j) : 1e9, len(sub(points[j], points[i]))));
  }
}
function deform(p) {
  const q = dent(p), away = b => Math.hypot(...p.map((v, k) => Math.max(b[0][k] - v, 0, v - b[1][k]))) / FADE, box = whole?.find(b => away(b) < 1); if (!box) return q;
  const far = away(box);
  const mid = box[0].map((v, k) => (v + box[1][k]) / 2), move = sub(dent(mid), mid), w = far * far * (3 - 2 * far);
  return p.map((v, k) => (v + move[k]) * (1 - w) + q[k] * w);
}
function dent([x, y, z]) {
  const h = (z - zLo) / (zHi - zLo);             // 0..1 along the model's vertical extent
  const lean = 0.03 * h * h, twist = 0.018 * h;  // bent over and slightly twisted
  const c = Math.cos(twist), s = Math.sin(twist);
  const p = [x * c - y * s + lean, x * s + y * c, z - 0.012 * h * h];
  for (const d of dents) {
    const q = len(sub([x, y, z], d.at)) / d.r; if (q >= 1) continue;
    const w = d.depth * (1 - q * q) ** 2 * (1 + 0.25 * Math.sin(9 * q)); for (let k = 0; k < 3; k++) p[k] += d.push[k] * w;
  }
  return p;
}
function deformNormal(p, n) {
  const t = unit(cross(n, Math.abs(n[2]) < 0.9 ? [0, 0, 1] : [1, 0, 0])), b = cross(n, t), e = 0.004, o = deform(p);
  return unit(cross(sub(deform(p.map((v, k) => v + t[k] * e)), o), sub(deform(p.map((v, k) => v + b[k] * e)), o)));
}
const tear = p => TEAR * (Math.sin(17 * p[0] + 9 * p[2]) + Math.sin(19 * p[1] - 11 * p[0]) + Math.sin(23 * p[2] + 7 * p[1])) / 2;      // smooth, so that plates and the broken faces behind them tear alike; waves of about 0.3 m
// Normal of the plane that a cloud of points lies in.
function thinnest(points) {
  const c = [0, 1, 2].map(k => points.reduce((s, p) => s + p[k], 0) / points.length), M = [0, 1, 2].map(a => [0, 1, 2].map(b => -points.reduce((s, p) => s + (p[a] - c[a]) * (p[b] - c[b]), 0)));
  const all = -(M[0][0] + M[1][1] + M[2][2]); for (let k = 0; k < 3; k++) M[k][k] += all;
  let n = [0.6, 0.5, 0.4]; for (let i = 0; i < 200; i++) n = unit(M.map(row => row.reduce((s, v, k) => s + v * n[k], 0)));
  return n;
}
const key = p => p.map(v => Math.round(v * 500)).join();
for (const role of ['TX', 'RX']) {
  const dir = path.join(root, role), stem = path.join(dir, `LaserPower${role}`);
  const load = f => {
    const text = fs.readFileSync(f, 'utf8'), names = [...text.matchAll(/"Geometry::(\w+)"/g)].map(m => m[1]);
    const triples = (key) => [...text.matchAll(new RegExp(key + ': \\*\\d+ \\{ a: ([^}]*) \\}', 'g'))].map(m => { const v = m[1].split(',').map(Number), o = []; for (let i = 0; i < v.length; i += 3) o.push([v[i], v[i + 1], v[i + 2]]); return o; });
    const P = triples('Vertices'), N = triples('Normals');      // the exporter writes one vertex per corner, so both lists run in step
    if (P.length !== N.length || P.some((p, i) => p.length !== N[i].length)) throw new Error(f + ': vertices and normals differ');
    return { text, names, P, N };
  };
  // Dents of a part, measured on its intact model.
  const looks = Object.fromEntries([['', ''], ['_Yoke', '_Yoke'], ['_Optics', '_Optics']].map(([k, src]) => {
    const { P, N } = load(stem + src + '.fbx'), zs = P.flat().map(p => p[2]); zLo = zs.reduce((a, b) => Math.min(a, b)); zHi = zs.reduce((a, b) => Math.max(a, b)); setDents(P.flat(), N.flat());
    return [k, { zLo, zHi, dents, whole: k ? null : PODS[role] }];
  }));
  const use = k => { ({ zLo, zHi, dents, whole } = looks[k]); };
 for (const [src, out] of [['_Fractured', '_Damaged'], ['_Optics', '_Optics_Damaged'], ['_Yoke', '_Yoke_Damaged']]) {
  const read = f => JSON.parse(fs.readFileSync(f, 'utf8').replace(/^\uFEFF/, ''));
  const write = (f, v) => fs.writeFileSync(f, JSON.stringify(v, null, 2) + '\n');
  let { text, names, P, N } = load(stem + src + '.fbx');
  const n = P.flat().length, owner = new Map(), cut = new Map(), meet = new Map(), lift = names.map(g => src === '_Fractured' && /_(Arm|Head)/.test(g) ? PIVOT[role] : 0);
  if (src === '_Fractured') P.forEach((list, i) => { const id = names[i].slice(0, 11); for (const p of list) { const k = key(p); if (!owner.has(k)) owner.set(k, id); else if (owner.get(k) !== id && !cut.has(k)) { const pair = owner.get(k) + id; cut.set(k, pair); if (!meet.has(pair)) meet.set(pair, []); meet.get(pair).push(p); } } });
  const across = new Map([...meet].map(([pair, points]) => [pair, thinnest(points)]));
  const each = f => P.map((list, i) => { use(src === '_Fractured' ? (/_Arm/.test(names[i]) ? '_Yoke' : /_Head/.test(names[i]) ? '_Optics' : '') : src); return list.map((p, j) => f([p[0], p[1], p[2] + lift[i]], i, j, p)); });
  const put = (key, lists, digits) => { let i = 0; text = text.replace(new RegExp(key + ': \\*(\\d+) \\{ a: [^}]* \\}', 'g'), (_, count) => `${key}: *${count} { a: ${lists[i++].flat().map(q => Number(q.toFixed(digits))).join(',')} }`); };
  const inPod = p => PODS[role].some(b => p.every((v, k) => v > b[0][k] - 0.05 && v < b[1][k] + 0.05));
  put('Normals', each((p, i, j) => deformNormal(p, N[i][j])), 5);
  put('Vertices', each((p, i, j, at) => {
    const q = deform(p); q[2] -= lift[i]; if (!cut.has(key(at)) || inPod(at)) return q;
    const far = tear(at), n = across.get(cut.get(key(at))); return q.map((v, k) => v + far * n[k]);
  }), 6);
  const fbx = stem + out + '.fbx';
  fs.writeFileSync(fbx, text);
  const meta = (file, template, id) => {
    const m = read(template); m.$Value.AssetID = id;
    m.$Value.InternalItems[0].FileHash = crypto.createHash('md5').update(fs.readFileSync(file)).digest('base64');
    write(file + '.meta', m);
  };
  const fbxId = guid(`${role}${out}-fbx`), modelId = guid(`${role}${out}-model`);
  meta(fbx, stem + src + '.fbx.meta', fbxId);
  const model = read(stem + src + '.model');
  model.$Value.GeometryAssets[0].AssetReference = '{G}' + fbxId;
  // collision asset reference is required by the pipeline; it is kept from the Fractured model (the damaged model is render-only)
  write(stem + out + '.model', model);
  meta(stem + out + '.model', stem + src + '.model.meta', modelId);
  // Point the block's DamagedModel at it (everything else in the definition is untouched).
  if (src !== '_Fractured') { console.log(role, out, modelId); continue; }
  const def = stem + '_BlockModelDefinition.partialdef', d = read(def);
  d.$Value.Manipulator.DamagedModel = '{G}' + modelId;
  fs.writeFileSync(def, JSON.stringify(d, null, 2));
  console.log(role, 'damaged model', modelId, n, 'vertices');
}
}
