// Writes native-style construction texture progression and a damaged look into the TX/RX BlockModelDefinition partialdefs.
const fs = require('fs'), path = require('path'), crypto = require('crypto');
const root = path.join(__dirname, 'LaserPowerEndpoints/Assets');
const dead = { TX: ['Terminal','EmissiveGreen','LaserPowerCyanLens'], RX: ['Terminal','LaserPowerCollectorGold'] };
const guid = seed => { const h = crypto.createHash('sha1').update(seed).digest('hex'); return `${h.slice(0,8)}-${h.slice(8,12)}-5${h.slice(13,16)}-8${h.slice(17,20)}-${h.slice(20,32)}`; };
const change = (seed, part, show, damaged = false, material = null) => ({ Key: guid(seed), Value: { MeshPart: part, ShowPart: show, SetMaterial: material, ResetToSkinMaterial: false, ApplyOnlyWhenDamaged: damaged } });
// Mesh part names come from the content pipeline as "<FBX GROUP property>-<material>" (MeshGeometryMetadata), not from node names.
// Our Fractured FBX keeps the S0..S3 stage nodes inside the two fracture groups Fracture_01/02, so parts are per (group, material).
// Native construction look (vanilla Antenna150 and GatlingTurret600 BuildProgressModels): every structural metal part takes the stock
// ConstructionMetalNN material of the current build ratio (CM01 at 0, CM02 0.1, CM03 0.2, CM09 0.3, CM12 0.5333, CM14 0.7667), while
// emissive, screen and lens parts stay hidden until the finished model. Our stage thresholds 0 / 0.34 / 0.67 are kept as extra entries.
const cm = { 1: '2a8225c1-df6c-41a7-ad6f-b58a77bdd88d', 2: 'd5d7f641-9756-4776-abb5-ffd52f2f80a8', 3: '9f97552e-a56c-4f5a-8c6c-3be96ab453f5',
  9: '857c023a-0cbb-43e0-9af4-5ce18d9ab587', 12: 'f49fee87-8abf-4faf-89d1-d49b9ef46a0b', 14: '851d4d6e-9ec8-467f-87a5-06ef06e97336' };
const ratios = [[0, 1], [0.1, 2], [0.2, 3], [0.3, 9], [0.34, null], [0.5333, 12], [0.67, null], [0.7667, 14]];
const hidden = new Set(['EmissiveOff', 'Terminal', 'LaserPowerCyanLens', 'LaserPowerCollectorGold']);
function partNames(role) {
  const t = fs.readFileSync(path.join(root, role, `LaserPower${role}_Fractured.fbx`), 'latin1');
  const mats = [...t.matchAll(/Material: (\d+), "Material::(\w+)"/g)].map(m => m[2]);
  const group = Object.fromEntries([...t.matchAll(/Model: \d+, "Model::(\w+)", "Mesh" \{[^}]*?P: "GROUP", "KString", "", "U", "([^"]+)"/g)].map(m => [m[1], m[2]]));
  const out = new Set();
  for (const g of t.split(/Geometry: /).slice(1)) {
    const name = g.match(/Geometry::(\w+)/)[1];
    for (const i of new Set(g.match(/LayerElementMaterial[\s\S]*?a: ([\d,]+)/)[1].split(','))) out.add(`${group[name]}-${mats[i]}`);
  }
  return [...out].sort();
}
for (const role of ['TX', 'RX']) {
  const parts = partNames(role);
  const file = path.join(root, role, `LaserPower${role}_BlockModelDefinition.partialdef`);
  const doc = JSON.parse(fs.readFileSync(file, 'utf8'));
  const m = doc.$Value.Manipulator;
  const entry = (i, bound, model, changes) => ({ Key: guid(`${role}-stage-${i}`), Value: { BuildRatioLowerBound: bound, Model: model, PartChanges: { _data: changes } } });
  const stages = ratios.map(([bound, material], i) => entry(i, bound, i === 0 ? m.FractureModel : null,
    material === null ? [] : parts.filter(p => i === 0 || !hidden.has(p.split('-')[1])).map(p => change(`${role}-${i}-${p}`, p,
      i === 0 && hidden.has(p.split('-')[1]) ? false : null, false, hidden.has(p.split('-')[1]) ? null : cm[material]))));
  stages.push(entry(ratios.length, 1, m.Model, dead[role].map(mat => change(`${role}-dead-${mat}`, mat, false, true))));
  m.BuildProgressModels = stages;
  fs.writeFileSync(file, JSON.stringify(doc, null, 2));
}
