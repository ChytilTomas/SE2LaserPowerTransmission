// Writes three native construction stages and a damaged look into the TX/RX BlockModelDefinition partialdefs.
const fs = require('fs'), path = require('path'), crypto = require('crypto');
const root = path.join(__dirname, 'LaserPowerEndpoints/Assets');
const roles = {
  TX: { all: ['PaintedMetalColorable','PaintedMetalDarker','Chrome','PaintedMetalGrey','Rubber','LaserPowerCyanLens','EmissiveGreen','Terminal'],
        stages: [['PaintedMetalDarker','PaintedMetalGrey'], ['PaintedMetalDarker','PaintedMetalGrey','PaintedMetalColorable','Chrome'],
                 ['PaintedMetalDarker','PaintedMetalGrey','PaintedMetalColorable','Chrome','Rubber','Terminal']],
        dead: ['Terminal','EmissiveGreen','LaserPowerCyanLens'] },
  RX: { all: ['PaintedMetalColorable','PaintedMetalDarker','Chrome','PaintedMetalGrey','PaintedMetalYellow','LaserPowerCollectorGold','Terminal'],
        stages: [['PaintedMetalDarker','PaintedMetalGrey'], ['PaintedMetalDarker','PaintedMetalGrey','PaintedMetalColorable','Chrome'],
                 ['PaintedMetalDarker','PaintedMetalGrey','PaintedMetalColorable','Chrome','PaintedMetalYellow','Terminal']],
        dead: ['Terminal','LaserPowerCollectorGold'] }
};
const guid = seed => { const h = crypto.createHash('sha1').update(seed).digest('hex'); return `${h.slice(0,8)}-${h.slice(8,12)}-5${h.slice(13,16)}-8${h.slice(17,20)}-${h.slice(20,32)}`; };
const change = (seed, part, show, damaged = false) => ({ Key: guid(seed), Value: { MeshPart: part, ShowPart: show, SetMaterial: null, ResetToSkinMaterial: false, ApplyOnlyWhenDamaged: damaged } });
for (const [role, cfg] of Object.entries(roles)) {
  const file = path.join(root, role, `LaserPower${role}_BlockModelDefinition.partialdef`);
  const doc = JSON.parse(fs.readFileSync(file, 'utf8'));
  const m = doc.$Value.Manipulator;
  const entry = (i, bound, model, changes) => ({ Key: guid(`${role}-stage-${i}`), Value: { BuildRatioLowerBound: bound, Model: model, PartChanges: { _data: changes } } });
  const stages = cfg.stages.map((visible, i) => entry(i, [0, 0.34, 0.67][i], i === 0 ? m.FractureModel : null,
    [1, 2].flatMap(f => cfg.all.map(mat => change(`${role}-${i}-${f}-${mat}`, `Fracture_0${f}-${mat}`, visible.includes(mat))))));
  stages.push(entry(3, 1, m.Model, cfg.dead.map(mat => change(`${role}-dead-${mat}`, mat, false, true))));
  m.BuildProgressModels = stages;
  fs.writeFileSync(file, JSON.stringify(doc, null, 2));
}
