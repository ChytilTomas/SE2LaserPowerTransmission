// Adds a thin collider slab over the bottom face of TX/RX. The game derives attach mount points from collider contact with block faces; the 26-box base missed them.
const fs = require('fs'), path = require('path');
for (const role of ['TX', 'RX']) {
  const file = path.join(__dirname, `LaserPowerEndpoints/Assets/${role}/LaserPower${role}_collision.gltf`);
  const g = JSON.parse(fs.readFileSync(file, 'utf8'));
  const colliders = g.extensions.MSFT_collision_primitives.colliders;
  if (g.nodes.some(n => n.name === `LaserPower${role}_plate`)) continue;
  colliders.push({ collisionSystems: ['System_0'], collideWithSystems: ['System_0'], box: { size: [4.6, 4.6, 0.25] } });
  g.nodes.push({ name: `LaserPower${role}_plate`, translation: [0.125, 0.125, 0.0],
    extensions: { MSFT_rigid_bodies: { rigidBody: { inverseMass: 1 }, collider: colliders.length - 1, physicsMaterial: 0 } } });
  g.scenes[0].nodes.push(g.nodes.length - 1);
  fs.writeFileSync(file, JSON.stringify(g, null, 2));
}
