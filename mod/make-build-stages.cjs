// Writes the construction steps, the smoke dummy and the 5 m effects into the TX/RX definitions. Run after the exporters and make-damaged.cjs.
const fs = require('fs'), path = require('path'), crypto = require('crypto');
const root = path.join(__dirname, 'LaserPowerEndpoints/Assets');
const guid = seed => { const h = crypto.createHash('sha1').update(seed).digest('hex'); return `${h.slice(0,8)}-${h.slice(8,12)}-5${h.slice(13,16)}-8${h.slice(17,20)}-${h.slice(20,32)}`; };
// Mesh part names come from the content pipeline as "<FBX GROUP property>-<material>" (MeshGeometryMetadata), not from node names.
// Native construction look: every structural metal part takes the stock ConstructionMetalNN material of the current build ratio. As on the native 5 m blocks the
// frame stands first and the rest follows: core and floor, C-arm at 0.3, optical head at 0.5333, service pods at 0.7667; plinth armour, lamps, screen, glass and
// signs come with the finished model. The groups are cut in mod/far_models.py.
const cm = { 1: '2a8225c1-df6c-41a7-ad6f-b58a77bdd88d', 2: 'd5d7f641-9756-4776-abb5-ffd52f2f80a8', 3: '9f97552e-a56c-4f5a-8c6c-3be96ab453f5',
  9: '857c023a-0cbb-43e0-9af4-5ce18d9ab587', 12: 'f49fee87-8abf-4faf-89d1-d49b9ef46a0b', 14: '851d4d6e-9ec8-467f-87a5-06ef06e97336' };
const ratios = [[0, 1], [0.1, 2], [0.2, 3], [0.3, 9], [0.5333, 12], [0.7667, 14]];
const appears = { '': 0, _Arm: 0.3, _Head: 0.5333, _Pod: 0.7667, _Cover: 1 };
const last = new Set(['EmissiveOff', 'Terminal', 'LaserPowerCyanLens', 'LaserPowerTXGlass', 'AtlasDecal_Stickers02', 'LaserPowerLetters']);
function partNames(role) {
  const out = new Set();
  for (const f of fs.readdirSync(path.join(root, role)).filter(f => new RegExp(`^LaserPower${role}_Fractured(_LOD\\d)?\\.fbx$`).test(f))) {
    const t = fs.readFileSync(path.join(root, role, f), 'latin1'), mats = [...t.matchAll(/Material: (\d+), "Material::(\w+)"/g)].map(m => m[2]);
    const group = Object.fromEntries([...t.matchAll(/Model: \d+, "Model::(\w+)", "Mesh" \{[^}]*?P: "GROUP", "KString", "", "U", "([^"]+)"/g)].map(m => [m[1], m[2]]));
    for (const g of t.split(/Geometry: /).slice(1))
      for (const i of new Set(g.match(/LayerElementMaterial[\s\S]*?a: ([\d,]+)/)[1].split(','))) out.add(`${group[g.match(/Geometry::(\w+)/)[1]]}-${mats[i]}`);
  }
  return [...out].sort();
}
for (const role of ['TX', 'RX']) {
  const parts = partNames(role).map(name => { const [g, m] = name.split('-'), s = g.replace(/^Fracture_\d\d/, ''); if (!(s in appears)) throw new Error(name); return { name, lamp: last.has(m), at: last.has(m) ? 1 : appears[s] }; });
  const file = path.join(root, role, `LaserPower${role}_BlockModelDefinition.partialdef`), doc = JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, '')), m = doc.$Value.Manipulator;
  const change = (i, p, show, material) => ({ Key: guid(`${role}-${i}-${p.name}`), Value: { MeshPart: p.name, ShowPart: show, SetMaterial: material, ResetToSkinMaterial: false, ApplyOnlyWhenDamaged: false } });
  const stage = (i, bound, model, changes) => ({ Key: guid(`${role}-stage-${i}`), Value: { BuildRatioLowerBound: bound, Model: model, PartChanges: { _data: changes } } });
  m.BuildProgressModels = ratios.map(([bound, k], i) => stage(i, bound, i === 0 ? m.FractureModel : null, parts.map(p => {
    const show = i === 0 ? (p.at > 0 ? false : null) : p.at === bound ? true : null, material = p.lamp ? null : cm[k];
    return show === null && material === null ? null : change(i, p, show, material);
  }).filter(Boolean)));
  // The finished model has other part names; the entries clear the "not built yet" marks, or a block damaged right after it was welded would keep undamaged covers.
  m.BuildProgressModels.push(stage(ratios.length, 1, m.Model, parts.filter(p => p.at === 1).map(p => change(ratios.length, p, true, null))));
  // Sparks and smoke of a damaged block start at this dummy (native type ParticleEffects), in the middle of the cooling core.
  const key = guid(`${role}-particles`), D = m.Dummies, z = role === 'TX' ? 1.4 : 0.3, at = D.Keys.indexOf(key), value = { Kind: 'Insert', Index: at < 0 ? D.Keys.length : at, Value: { Name: 'Particles',
    Transform: { Transform: { Position: { X: 0.125, Y: 0.125, Z: z }, Orientation: { X: 0, Y: 0, Z: 0, W: 1 } }, EulerHint: { X: 0, Y: 0, Z: 0 } }, Scale: { X: 1, Y: 1, Z: 1 }, Type: 'e9f28118-a0cf-4c6c-b6ad-2e0719e6cf5a', SupportingFracture: null } };
  if (at < 0) { D.Keys.push(key); D.Changed.push(value); } else D.Changed[D.Changed.findIndex(c => c.Value.Name === 'Particles')] = value;
  fs.writeFileSync(file, JSON.stringify(doc, null, 2));
  // Damage and destruction effects of the native 5 m Gravity Generator without its running hum (LaserPowerEndpoint_BlockEffects) instead of the 1.5 m sorter's.
  const comp = path.join(root, role, `LaserPower${role}_ClientComposition.partialdef`), text = fs.readFileSync(comp, 'utf8');
  if (!/eb5eef9e-45d2-48f5-836e-9a871c952e81|fa13a26c-7e04-5f0e-87c9-dee11ea0bd37/.test(text)) throw new Error(comp);
  fs.writeFileSync(comp, text.replace('eb5eef9e-45d2-48f5-836e-9a871c952e81', 'fa13a26c-7e04-5f0e-87c9-dee11ea0bd37'));
  console.log(role, parts.length, 'parts, visible per step:', [...ratios.map(r => r[0]), 1].map(b => parts.filter(p => p.at <= b).length).join(' '));
}
