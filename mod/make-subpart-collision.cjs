// Writes box colliders for the rotating Optics and Yoke subparts (the SDK leaves them empty).
// Boxes are the same model-local bounds Game/OpticalTracking.cs uses for swing obstruction checks.
const fs = require('fs');
const path = require('path');
const assets = path.join(__dirname, 'LaserPowerEndpoints', 'Assets');

const parts = {
  TX_Optics: [[-1.365,-2.301,-1.402,1.365,-1.700,1.099],[-1.400,-1.700,-1.530,1.400,-0.649,1.120],[-1.400,-0.650,-1.495,1.400,0.450,1.142],[-1.163,0.450,-1.158,1.163,1.450,1.158],[-1.120,1.450,-1.120,1.120,2.490,1.120]],
  RX_Optics: [[-1.978,-2.547,-0.452,1.978,-1.350,0.421],[-2.283,-1.350,-0.710,2.283,-0.649,0.440],[-2.470,-0.650,-1.030,2.470,0.651,0.326],[-2.206,0.649,-1.162,2.206,1.350,-0.034],[-1.798,1.350,-1.308,1.798,2.274,-0.317]],
  TX_Yoke: [[-1.59,-.27,2.405,1.59,.27,2.575],[-1.67,-.30,-.30,-1.35,.30,2.50],[1.35,-.30,-.30,1.67,.30,2.50]],
  RX_Yoke: [[-2.58,-.26,2.645,2.58,.26,2.815],[-2.70,-.27,-.269,-2.42,.27,2.73],[2.42,-.27,-.269,2.70,.27,2.73]],
};
const r = v => Math.round(v * 1e6) / 1e6;
for (const [key, boxes] of Object.entries(parts)) {
  const [role, part] = key.split('_');
  const gltf = {
    asset: { version: '2.0' },
    extensionsUsed: ['MSFT_collision_primitives', 'MSFT_rigid_bodies'],
    extensions: {
      MSFT_collision_primitives: { colliders: boxes.map(b => ({ collisionSystems: ['System_0'], collideWithSystems: ['System_0'], box: { size: [r(b[3]-b[0]), r(b[4]-b[1]), r(b[5]-b[2])] } })) },
      MSFT_rigid_bodies: { physicsMaterials: [{ staticFriction: 0.5, dynamicFriction: 0.5, restitution: 0 }] },
    },
    scene: 0,
    scenes: [{ nodes: boxes.map((_, i) => i) }],
    nodes: boxes.map((b, i) => ({ name: `${part}_${i}`, extensions: { MSFT_rigid_bodies: { rigidBody: { inverseMass: 1 }, collider: i, physicsMaterial: 0 } }, translation: [r((b[0]+b[3])/2), r((b[1]+b[4])/2), r((b[2]+b[5])/2)] })),
  };
  fs.writeFileSync(path.join(assets, role, `LaserPower${role}_${part}_collision.gltf`), JSON.stringify(gltf, null, 2) + '\n');
}
