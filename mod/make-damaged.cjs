// Writes <role>_Damaged.fbx/.model(+meta): the "Deformed" counterpart of the Fractured model (native blocks use a distinct DamagedModel).
// Same GROUP/material parts as _Fractured so damaged fracture groups map 1:1; vertices get a bend plus dents, keyed on position so shared edges stay closed.
// Usage: node make-damaged.cjs   (rerun after regenerating the Fractured FBX; IDs are stable)
const fs = require('fs'), path = require('path'), crypto = require('crypto');
const root = path.join(__dirname, 'LaserPowerEndpoints/Assets');
const guid = seed => { const h = crypto.createHash('sha1').update(seed).digest('hex'); return `${h.slice(0,8)}-${h.slice(8,12)}-5${h.slice(13,16)}-8${h.slice(17,20)}-${h.slice(20,32)}`; };
const rnd = (x, y, z, k) => { const h = crypto.createHash('md5').update(`${k}:${x.toFixed(3)},${y.toFixed(3)},${z.toFixed(3)}`).digest(); return h[0] / 127.5 - 1; };
let zLo = 0, zHi = 1;
function deform([x, y, z]) {
  const h = (z - zLo) / (zHi - zLo);             // 0..1 along the model's vertical extent
  const lean = 0.02 * h * h, twist = 0.015 * h;  // bent over and slightly twisted
  const c = Math.cos(twist), s = Math.sin(twist);
  let nx = x * c - y * s + lean, ny = x * s + y * c, nz = z - 0.012 * h * h;
  const a = 0.012 * (0.4 + Math.min(1, Math.hypot(x, y, z) / 2.5));   // dents grow towards the outside
  return [nx + a * rnd(x, y, z, 'x'), ny + a * rnd(x, y, z, 'y'), nz + a * rnd(x, y, z, 'z')];
}
for (const role of ['TX', 'RX']) for (const [src, out] of [['_Fractured', '_Damaged'], ['_Optics', '_Optics_Damaged'], ['_Yoke', '_Yoke_Damaged']]) {
  const dir = path.join(root, role), stem = path.join(dir, `LaserPower${role}`);
  const read = f => JSON.parse(fs.readFileSync(f, 'utf8').replace(/^﻿/, ''));
  const write = (f, v) => fs.writeFileSync(f, JSON.stringify(v, null, 2) + '\n');
  let text = fs.readFileSync(stem + src + '.fbx', 'utf8');
  let n = 0;
  const zs = [...text.matchAll(/Vertices: \*\d+ \{ a: ([^}]*) \}/g)].flatMap(m => m[1].split(',').map(Number).filter((_, i) => i % 3 === 2));
  zLo = zs.reduce((a, b) => Math.min(a, b)); zHi = zs.reduce((a, b) => Math.max(a, b));
  text = text.replace(/Vertices: \*(\d+) \{ a: ([^}]*) \}/g, (_, count, list) => {
    const v = list.split(',').map(Number), out = [];
    for (let i = 0; i < v.length; i += 3) out.push(...deform(v.slice(i, i + 3)));
    n += v.length / 3;
    return `Vertices: *${count} { a: ${out.map(q => Number(q.toFixed(7))).join(',')} }`;
  });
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
