"""Rotating colliders of the TX gimbal against its mesh and against each other, over the whole travel.
  python mod/gimbal/check_colliders.py [--fit]      --fit prints the sector sizes measured on the mesh for mod/make-subpart-collision.cjs"""
import json, math, os, re, sys
import numpy as np
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..'); TX = os.path.join(ROOT, 'mod', 'LaserPowerEndpoints', 'Assets', 'TX')
def mesh(name):
    """Vertices of an exported model, model space (z down)."""
    t = open(os.path.join(TX, name + '.fbx'), encoding='latin1').read(); return np.unique(np.concatenate([np.array(v.split(','), float).reshape(-1, 3) for v in re.findall(r'Vertices: \*\d+ \{ a: ([^}]*) \}', t)]).round(4), axis=0)
def shapes(name):
    """[(name, kind, size, centre, rotation matrix)] of a collision gltf."""
    j = json.load(open(os.path.join(TX, name + '_collision.gltf'))); C = j['extensions']['MSFT_collision_primitives']['colliders']; out = []
    for n in j['nodes']:
        c = C[n['extensions']['MSFT_rigid_bodies']['collider']]; k = next(k for k in ('box', 'sphere', 'cylinder') if k in c); x, y, z, w = n.get('rotation', (0, 0, 0, 1))
        R = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)], [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)], [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
        out.append((n['name'], k, c[k], np.array(n.get('translation', (0, 0, 0)), float), R))
    return out
def gap(P, s):
    """Signed distance of points to a shape, negative inside."""
    _, k, c, t, R = s; q = np.abs((P - t) @ R)
    if k == 'sphere': return np.linalg.norm(q, axis=1) - c['radius']
    d = q - np.array(c['size']) / 2 if k == 'box' else np.stack([np.hypot(q[:, 0], q[:, 2]) - c['radius'], q[:, 1] - c['height'] / 2], 1)
    return np.linalg.norm(np.maximum(d, 0), axis=1) + np.minimum(d.max(1), 0)
def skin(s, n=17):
    """Points on the surface of a shape."""
    _, k, c, t, R = s; u = np.linspace(-1, 1, n)
    if k == 'box': P = np.array([(a, b, e) for a in u for b in u for e in u if max(abs(a), abs(b), abs(e)) == 1]) * np.array(c['size']) / 2
    elif k == 'sphere': i = np.arange(3000); z = 1 - (2 * i + 1) / 3000; r = np.sqrt(1 - z * z); P = np.stack([r * np.cos(i * 2.39996), r * np.sin(i * 2.39996), z], 1) * c['radius']
    else: a = np.linspace(0, math.tau, 73)[:-1]; P = np.array([(r * math.cos(x) * c['radius'], h * c['height'] / 2, r * math.sin(x) * c['radius']) for x in a for h in u for r in ((1,) if abs(h) < 1 else np.linspace(0, 1, 9))])
    return P @ R.T + t
def tilt(P, e):      # OpticalTracking.MakePose: elevation about x, +y (the beam) turns towards -z (up)
    a = math.radians(e); c, s = math.cos(a), math.sin(a); return P @ np.array([[1, 0, 0], [0, c, -s], [0, s, c]])
if __name__ == '__main__':
    yoke, optics = mesh('LaserPowerTX_Yoke'), mesh('LaserPowerTX_Optics'); base = mesh('LaserPowerTX')
    if '--fit' in sys.argv:
        r = np.hypot(yoke[:, 0], yoke[:, 2]); t = np.degrees(np.arctan2(-yoke[:, 2], yoke[:, 0])); t = np.where(t > 68, t - 360, t); arc = yoke[:, 2] < 2.62; e = np.linspace(-232, 9, 7)
        for a, b in zip(e, e[1:]):
            m = arc & (t > a - 2) & (t < b + 2); c = math.radians((a + b) / 2); d = yoke[m] @ (math.cos(c), 0, -math.sin(c)); w = yoke[m] @ (-math.sin(c), 0, -math.cos(c)); print('sector %.1f: radial %.3f..%.3f across %.3f..%.3f y %.3f..%.3f' % ((a + b) / 2, d.min(), d.max(), w.min(), w.max(), yoke[m][:, 1].min(), yoke[m][:, 1].max()))
        for n, m in (('left', yoke[:, 0] < -.86), ('right', yoke[:, 0] > 1.2), ('bottom', arc & (yoke[:, 2] > 1)), ('pedestal', yoke[:, 2] > 2)): m = m & (arc if n != 'pedestal' else True); print(n, yoke[m].min(0), yoke[m].max(0))
        sys.exit()
    Y, O = shapes('LaserPowerTX_Yoke'), shapes('LaserPowerTX_Optics'); ok = True
    def say(good, text):
        global ok; ok &= bool(good); print('PASS' if good else 'FAIL', text)
    for n, P, S in (('yoke', yoke, Y), ('optics', optics, O)):
        g = np.min([gap(P, s) for s in S], 0); say(g.max() < .12, f'{n} mesh: {100 * (g < .005).mean():.1f} % of the vertices inside {len(S)} colliders, furthest outside {1000 * g.max():.0f} mm at {P[g.argmax()].round(2)}')
    joint = lambda P: (np.abs(P[:, 0]) > 1.30) & (np.hypot(P[:, 1], P[:, 2]) < .5)      # the trunnions sit in the bearings
    worst = min(((float(np.min([gap(q[~joint(q)], y).min() for y in Y])), e, s[0]) for s in O for e in range(-30, 91) for q in [tilt(skin(s), e)]), key=lambda x: x[0]); say(worst[0] > 0, f'optics collider to yoke collider, -30 to +90 degrees: {1000 * worst[0]:.0f} mm at {worst[1]} degrees ({worst[2]})')
    m = min((float(np.min([gap(q[~joint(q)], y).min() for y in Y])), e) for e in range(-30, 91, 2) for q in [tilt(optics, e)]); say(m[0] > 0, f'optics mesh to yoke collider: {1000 * m[0]:.0f} mm at {m[1]} degrees')
    ring = lambda P: np.stack([np.hypot(P[:, 0], P[:, 1]), 2.70 - P[:, 2]], 1); top = {}      # radius, height: covers every azimuth at once
    for r, h in ring(np.c_[base[:, :2], base[:, 2] + 2.70]): k = int(r / .1); top[k] = max(top.get(k, -9), h)
    for n, S, E in (('yoke', Y, [0]), ('optics', O, range(-30, 91, 5))):
        low = min((h - 2.70 + 2.70 - top.get(int(r / .1), -9), n_) for n_, P in ((s[0], skin(s)) for s in S) for e in E for r, h in ring(tilt(P, e) if n == 'optics' else P)); say(low[0] > -.03, f'{n} collider above the base mesh at any azimuth: {1000 * low[0]:.0f} mm ({low[1]})')
    beam = np.array([(.19 * math.cos(a), y, .19 * math.sin(a)) for y in np.linspace(1.964, 12, 200) for a in np.linspace(0, math.tau, 13)[:-1]])
    b = min((float(np.min([gap(tilt(beam, e), y).min() for y in Y])), e) for e in range(-30, 91)); say(b[0] > .2, f'beam (outer sheath, 0.19 m) to yoke collider: {b[0]:.2f} m at {b[1]} degrees')
    c = min((h - top.get(int(r / .1), -9), e) for e in range(-30, 91, 2) for r, h in ring(tilt(beam, e)) if r < 2.5); say(c[0] > .2, f'beam above the base mesh, 360 degrees of azimuth: {c[0]:.2f} m at {c[1]} degrees')
    cs = open(os.path.join(ROOT, 'Game', 'OpticalTracking.cs'), encoding='utf-8').read()      # the boxes of the plugin's swing obstruction test
    for n, P in (('TxYoke', yoke), ('TxSweep', optics[~joint(optics)])):      # the shaft ends sit in the bearings, which TxYoke holds
        B = np.array([[float(v) for v in re.findall(r'(-?[\d.]+)f', l)] for l in re.search(n + r' =\s*\[(.*?)\];', cs, re.S)[1].splitlines() if 'new(' in l]); out = np.min([np.max(np.maximum(b[:3] - P, P - b[3:]), axis=1) for b in B], 0); say(out.max() < .003, f'{n}: {len(B)} boxes hold the mesh, furthest outside {1000 * max(out.max(), 0):.0f} mm at {P[out.argmax()].round(2)}')
    sys.exit(not ok)
