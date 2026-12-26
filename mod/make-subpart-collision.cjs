// Writes the colliders of the rotating Optics and Yoke subparts (the SDK leaves them empty) and of the stationary bases.
// Spheres, cylinders and turned boxes that follow the visible parts; mod/gimbal/check_colliders.py (TX) and mod/collector/check_colliders.py (RX)
// prove them against the meshes.
// Model space, metres, z down, origin at the elevation pivot. A plain list of six numbers is a box from corner to corner.
const fs = require('fs');
const path = require('path');
const assets = path.join(__dirname, 'LaserPowerEndpoints', 'Assets');

const half = Math.SQRT1_2;
const alongX = (radius, reach) => ({ cylinder: { height: 2 * reach, radius }, rotation: [0, 0, half, half] });
const alongY = (radius, from, to) => ({ cylinder: { height: to - from, radius }, at: [0, (from + to) / 2, 0] });
const alongZ = (radius, from, to) => ({ cylinder: { height: to - from, radius }, at: [0, 0, (from + to) / 2], rotation: [half, 0, 0, half] });
// One stretch of the C-arm: a box turned to `angle` degrees (0 = right bearing, -90 = bottom), radially `inner` to `outer`.
const sector = (angle, inner, outer, across, depth) => {
  const a = angle * Math.PI / 180, m = (inner + outer) / 2;
  return { box: { size: [outer - inner, depth, across] }, at: [m * Math.cos(a), 0, -m * Math.sin(a)], rotation: [0, Math.sin(a / 2), 0, Math.cos(a / 2)] };
};
// The arm keeps 1.40 m from the pivot: the tail of the pod turns past it at 1.36 m. The carriage under it is one straight box, the neck part of the turntable.
const arc = [[-211.9,1.40,1.70,1.10,.62], [-171.8,1.40,1.97,1.10,1.00], [-131.6,1.40,1.85,1.20,.70], [-51.3,1.40,1.80,1.20,.70], [-11.1,1.40,1.82,1.10,.70]].map(v => sector(...v));
// The TX base stops at the visible plinth, pedestal, pods and console, so the space beside the pedestal can be walked through. The SDK turns
// every cylinder into an eight-sided one; the radii split the difference. checks/BaseCollider tests the exported model in the game's physics.
// A shape named occupancy* is not solid. It only claims grid cells: the full 5 m cube, so occupancy and mount points stay as released.
const base = [
  alongZ(2.45, 2.25, 2.50), alongZ(2.18, 2.03, 2.25), alongZ(1.58, 1.86, 2.03),      // plinth, in steps low enough to walk up
  alongZ(1.36, .80, 1.86), alongZ(1.00, .585, .80),                                  // cooling gallery, slewing ring
  [-2.15,-.50,1.235,2.15,.50,2.13],                                                  // both service pods
  { box: { size: [.20, .61, .472] }, at: [2.239, 0, 1.631], rotation: [0, Math.sin(Math.PI * 34.5 / 360), 0, Math.cos(Math.PI * 34.5 / 360)] },      // console, face along the screen
  { name: 'occupancy', box: { size: [5, 5, 5] } },
];
// RX: the collector is modelled at elevation 0; its model rests at Mount.Rest = 90 degrees - .27 rad. alongBeam puts a cylinder on the beam axis there.
const rest = Math.PI / 2 - .27;
const alongBeam = (radius, from, to) => ({ cylinder: { height: to - from, radius }, at: [0, -Math.cos(rest) * (from + to) / 2, -Math.sin(rest) * (from + to) / 2], rotation: [Math.sin(rest / 2), 0, 0, Math.cos(rest / 2)] });
const rxBase = [
  alongZ(2.45, 1.00, 1.25), alongZ(2.18, .80, 1.00),                                 // plinth, in steps low enough to walk up
  alongZ(1.36, -.46, .82), alongZ(1.06, -.665, -.46),                                // cooling gallery, slewing ring
  [-1.91,-.50,0,1.91,.50,.88],                                                       // both service pods
  { ...base[6], at: [2.009, 0, .631] },                                              // the same console, .23 m further in and 1 m higher
  { name: 'occupancy', box: { size: [5, 5, 2.5] } },
];
// The C-arm of the RX: angle, half length, inner and outer radius, half depth; angles as in rx_collector.py, the model is turned by 180 degrees.
// Five straight boxes fitted to the mesh (seven shapes are the SDK's limit); none comes nearer than 2.235 m, as the rim of the collector turns past at 2.21 m.
const rxArm = [[-167.4,.927,2.235,2.496,.243], [-118,1.422,2.284,2.541,.54], [-52.1,1.022,2.235,2.56,.30], [-6.1,.66,2.235,2.71,.335], [34.9,.82,2.235,2.403,.136]]
  .map(([angle, reach, inner, outer, depth]) => sector(180 - angle, inner, outer, 2 * reach, 2 * depth));
const parts = {
  RX: rxBase,
  TX: base,
  TX_Optics: [{ sphere: { radius: 1.13 } }, alongY(.67, .80, 2.30), alongY(.64, -1.15, -.80), alongY(.38, -1.31, -1.15), alongX(.47, 1.445), [-.20,1.02,-.99,.20,1.735,-.66]],
  RX_Optics: [alongBeam(2.13, .20, .56), alongBeam(1.75, .02, .24), alongBeam(1.40, -.42, .04), alongBeam(.62, -.78, -.40), alongX(.23, 2.46)],
  TX_Yoke: [...arc, [-1.25,-.50,1.40,1.25,.50,2.05], alongZ(1.02, 2.05, 3.27)],
  RX_Yoke: [...rxArm, [-1.05,-.36,2.24,1.05,.56,2.92], alongZ(1.00, 2.92, 3.265)],
};
const r = v => Math.round(v * 1e6) / 1e6;
const solid = b => Array.isArray(b) ? { box: { size: [r(b[3]-b[0]), r(b[4]-b[1]), r(b[5]-b[2])] } }
  : b.box ? { box: { size: b.box.size.map(r) } } : b.sphere ? { sphere: b.sphere } : { cylinder: { height: r(b.cylinder.height), radius: b.cylinder.radius } };
const place = b => Array.isArray(b) ? { translation: [r((b[0]+b[3])/2), r((b[1]+b[4])/2), r((b[2]+b[5])/2)] }
  : { translation: (b.at ?? [0, 0, 0]).map(r), ...(b.rotation && { rotation: b.rotation.map(r) }) };
for (const [key, boxes] of Object.entries(parts)) {
  const [role, part = 'Base'] = key.split('_');
  const gltf = {
    asset: { version: '2.0' },
    extensionsUsed: ['MSFT_collision_primitives', 'MSFT_rigid_bodies'],
    extensions: {
      MSFT_collision_primitives: { colliders: boxes.map(b => ({ collisionSystems: ['System_0'], collideWithSystems: ['System_0'], ...solid(b) })) },
      MSFT_rigid_bodies: { physicsMaterials: [{ staticFriction: 0.5, dynamicFriction: 0.5, restitution: 0 }] },
    },
    scene: 0,
    scenes: [{ nodes: boxes.map((_, i) => i) }],
    nodes: boxes.map((b, i) => ({ name: b.name ?? `${part}_${i}`, extensions: { MSFT_rigid_bodies: { rigidBody: { inverseMass: 1 }, collider: i, physicsMaterial: 0 } }, ...place(b) })),
  };
  fs.writeFileSync(path.join(assets, role, `LaserPower${key}_collision.gltf`), JSON.stringify(gltf, null, 2) + '\n');
}
