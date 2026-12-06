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
const change = (seed, part, show, damaged = false, material = null) => ({ Key: guid(seed), Value: { MeshPart: part, ShowPart: show, SetMaterial: material, ResetToSkinMaterial: false, ApplyOnlyWhenDamaged: damaged } });
// Native construction look (see vanilla Antenna150 BuildProgressModels): structural metal takes the stock ConstructionMetalNN
// material of the current stage, while emissive, screen and lens parts stay hidden until the finished model.
// Vanilla ConstructionMetal01 / 09 / 12 are the stock materials for build ratios 0 / 0.3 / 0.53 (our stages start at 0, 0.34, 0.67).
const stageMaterial = ['2a8225c1-df6c-41a7-ad6f-b58a77bdd88d', '857c023a-0cbb-43e0-9af4-5ce18d9ab587', 'f49fee87-8abf-4faf-89d1-d49b9ef46a0b'];
const hidden = new Set(['EmissiveOff', 'Terminal', 'LaserPowerCyanLens', 'LaserPowerCollectorGold']);
for (const role of ['TX', 'RX']) {
  const parts = nodes(role);
  const file = path.join(root, role, `LaserPower${role}_BlockModelDefinition.partialdef`);
  const doc = JSON.parse(fs.readFileSync(file, 'utf8'));
  const m = doc.$Value.Manipulator;
  const entry = (i, bound, model, changes) => ({ Key: guid(`${role}-stage-${i}`), Value: { BuildRatioLowerBound: bound, Model: model, PartChanges: { _data: changes } } });
  const stages = [0, 1, 2].map(i => entry(i, [0, 0.34, 0.67][i], i === 0 ? m.FractureModel : null,
    parts.flatMap(n => n.mats.map(mat => change(`${role}-${i}-${n.name}-${mat}`, `${n.name}-${mat}`,
      Math.min(+n.name.slice(-1), 2) <= i && !hidden.has(mat), false, hidden.has(mat) ? null : stageMaterial[i])))));
  stages.push(entry(3, 1, m.Model, dead[role].map(mat => change(`${role}-dead-${mat}`, mat, false, true))));
  m.BuildProgressModels = stages;
  fs.writeFileSync(file, JSON.stringify(doc, null, 2));
}
