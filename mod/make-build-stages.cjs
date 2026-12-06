// Writes three native construction stages and a damaged look into the TX/RX BlockModelDefinition partialdefs.
const fs = require('fs'), path = require('path'), crypto = require('crypto');
const root = path.join(__dirname, 'LaserPowerEndpoints/Assets');
const dead = { TX: ['Terminal','EmissiveGreen','LaserPowerCyanLens'], RX: ['Terminal','LaserPowerCollectorGold'] };
// Fractured FBX nodes Fracture_0N_S<stage> hold the parts built in that stage (see make-transmitter/receiver.cjs); each stage shows nodes up to its own.
function nodes(role) {
  const t = fs.readFileSync(path.join(root, role, `LaserPower${role}_Fractured.fbx`), 'latin1');
  const mats = [...t.matchAll(/Material: (\d+), "Material::(\w+)"/g)].map(m => m[2]);
  return t.split(/Geometry: /).slice(1).map(g => ({ name: g.match(/Geometry::(\w+)/)[1],
    mats: [...new Set(g.match(/LayerElementMaterial[\s\S]*?a: ([\d,]+)/)[1].split(',').map(i => mats[i]))] }));
}
const guid = seed => { const h = crypto.createHash('sha1').update(seed).digest('hex'); return `${h.slice(0,8)}-${h.slice(8,12)}-5${h.slice(13,16)}-8${h.slice(17,20)}-${h.slice(20,32)}`; };
const change = (seed, part, show, damaged = false) => ({ Key: guid(seed), Value: { MeshPart: part, ShowPart: show, SetMaterial: null, ResetToSkinMaterial: false, ApplyOnlyWhenDamaged: damaged } });
for (const role of ['TX', 'RX']) {
  const parts = nodes(role);
  const file = path.join(root, role, `LaserPower${role}_BlockModelDefinition.partialdef`);
  const doc = JSON.parse(fs.readFileSync(file, 'utf8'));
  const m = doc.$Value.Manipulator;
  const entry = (i, bound, model, changes) => ({ Key: guid(`${role}-stage-${i}`), Value: { BuildRatioLowerBound: bound, Model: model, PartChanges: { _data: changes } } });
  const stages = [0, 1, 2].map(i => entry(i, [0, 0.34, 0.67][i], i === 0 ? m.FractureModel : null,
    parts.flatMap(n => n.mats.map(mat => change(`${role}-${i}-${n.name}-${mat}`, `${n.name}-${mat}`, Math.min(+n.name.slice(-1), 2) <= i)))));
  stages.push(entry(3, 1, m.Model, dead[role].map(mat => change(`${role}-dead-${mat}`, mat, false, true))));
  m.BuildProgressModels = stages;
  fs.writeFileSync(file, JSON.stringify(doc, null, 2));
}
