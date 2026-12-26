"""Rotating colliders of the RX collector against its exported mesh and against each other, over the whole travel, and the point where the beam ends.
  python mod/collector/check_colliders.py [--fit]      --fit prints the plugin's obstruction boxes (RxSweep, RxYoke) measured on the mesh"""
import math, os, re, sys
import numpy as np
HERE = os.path.dirname(os.path.abspath(__file__)); sys.path.insert(0, os.path.join(HERE, '..', 'gimbal'))
import check_colliders as T      # the TX check: readers and distances
CS = open(os.path.join(HERE, '..', '..', 'Game', 'OpticalTracking.cs'), encoding='utf-8').read(); T.TX = os.path.join(T.ROOT, 'mod', 'LaserPowerEndpoints', 'Assets', 'RX')
REST = 90 - math.degrees(.27); PIVOT, END, SHEATH = 3.95, .42 - .362, .19      # Mount Rx in the plugin
assert 'new(0, 0, -3.95f), .42f - .362f, -1, MathF.PI / 2 - .27f' in CS, 'Mount Rx changed: update the numbers here'
pose = lambda P, e: T.tilt(P, REST - e)      # MakePose with ForwardSign -1: the model rests at REST
gaps = lambda P, S: np.min([T.gap(P, s) for s in S], 0)
joint = lambda P: (np.abs(P[:, 0]) > 1.98) & (np.hypot(P[:, 1], P[:, 2]) < .45)      # the trunnions sit in the bearings
def tris(name):
    t = open(os.path.join(T.TX, name + '.fbx'), encoding='latin1').read(); return np.concatenate([np.array(v.split(','), float).reshape(-1, 3, 3) for v in re.findall(r'Vertices: \*\d+ \{ a: ([^}]*) \}', t)])
def axis_hits(Q, o, d):
    """Distance from o along d to the first triangle."""
    a, u, v = Q[:, 0], Q[:, 1] - Q[:, 0], Q[:, 2] - Q[:, 0]; h = np.cross(d, v); det = (u * h).sum(1); ok = np.abs(det) > 1e-12; f = np.where(ok, 1 / np.where(ok, det, 1), 0); s = o - a; b = f * (s * h).sum(1); q = np.cross(s, u); c = f * (q @ d); t = f * (v * q).sum(1)
    m = ok & (b >= -1e-6) & (c >= -1e-6) & (b + c <= 1 + 1e-6) & (t > 0); return t[m].min() if m.any() else math.inf
yoke, optics, base = T.mesh('LaserPowerRX_Yoke'), T.mesh('LaserPowerRX_Optics'), T.mesh('LaserPowerRX')
if '--fit' in sys.argv:
    show = lambda n, B: print(f'    private static readonly BoundingBox[] {n} =\n    [\n' + ''.join('        new(new(%s), new(%s)),\n' % tuple(','.join('%.3ff' % x for x in v) for v in b) for b in B) + '    ];')
    out = lambda P: (np.floor((P.min(0) - .002) * 1e3) / 1e3, np.ceil((P.max(0) + .002) * 1e3) / 1e3)
    def cut(Q, ax, lo, hi):      # triangles clipped to a slab, so long ones do not widen the neighbouring slices
        res = []
        for t in Q[(Q[:, :, ax].max(1) >= lo) & (Q[:, :, ax].min(1) <= hi)]:
            for v, sg in ((lo, 1), (hi, -1)):
                n = []
                for i in range(len(t)):
                    a, b = t[i], t[(i + 1) % len(t)]; da, db = sg * (a[ax] - v), sg * (b[ax] - v)
                    if da >= 0: n.append(a)
                    if da * db < 0: n.append(a + (b - a) * da / (da - db))
                t = np.array(n).reshape(-1, 3)
                if not len(t): break
            res += list(t)
        return np.array(res)
    O, Y = tris('LaserPowerRX_Optics'), tris('LaserPowerRX_Yoke'); e = [-2.6, -1.35, -.65, .65, 1.35, 2.6]
    show('RxSweep', [out(cut(O, 1, a, b)) for a, b in zip(e, e[1:])])
    z = [-2.4, -1.0, .6, 1.7, 2.0, 3.4]; print('yoke by height:'); [print(a, b, *(None if not len(q) else (q.min(0).round(3), q.max(0).round(3)) for c in [cut(Y, 2, a, b)] for q in (c[c[:, 0] < 0], c[c[:, 0] >= 0]))) for a, b in zip(z, z[1:])]; sys.exit()
Y, O, ok = T.shapes('LaserPowerRX_Yoke'), T.shapes('LaserPowerRX_Optics'), True
def say(good, text):
    global ok; ok &= bool(good); print('PASS' if good else 'FAIL', text)
for n, P, S in (('yoke', yoke, Y), ('optics', optics, O)): g = gaps(P, S); say(g.max() < .14, f'{n} mesh: {100 * (g < .005).mean():.1f} % of the vertices inside {len(S)} colliders, furthest outside {1000 * g.max():.0f} mm at {P[g.argmax()].round(2)}')
free = lambda P: P[~joint(P)]
w = min((float(gaps(free(pose(T.skin(s), e)), Y).min()), e, s[0]) for s in O for e in range(-30, 91)); say(w[0] > 0, f'optics collider to yoke collider, -30 to +90 degrees: {1000 * w[0]:.0f} mm at {w[1]} degrees ({w[2]})')
w = min((float(gaps(free(pose(optics, e)), Y).min()), e) for e in range(-30, 91, 2)); say(w[0] > 0, f'optics mesh to yoke collider: {1000 * w[0]:.0f} mm at {w[1]} degrees')
top = {}; ring = lambda P: np.stack([np.hypot(P[:, 0], P[:, 1]), PIVOT - P[:, 2]], 1)      # radius and height: covers every azimuth at once
for r, h in ring(np.c_[base[:, :2], base[:, 2] + PIVOT]): k = int(r / .1); top[k] = max(top.get(k, -9), h)
for n, S, E in (('yoke', Y, [None]), ('optics', O, range(-30, 91, 5))): w = min((h - top.get(int(r / .1), -9), s[0]) for s in S for e in E for r, h in ring(T.skin(s) if e is None else pose(T.skin(s), e))); say(w[0] > -.03, f'{n} collider above the base mesh at any azimuth: {1000 * w[0]:.0f} mm ({w[1]})')
f = lambda e: np.array([0, -math.cos(math.radians(e)), -math.sin(math.radians(e))])
beam = lambda e: np.array([f(e) * d + SHEATH * (np.array([1., 0, 0]) * math.cos(a) + np.cross(f(e), [1, 0, 0]) * math.sin(a)) for d in np.linspace(END, 12, 200) for a in np.linspace(0, math.tau, 13)[:-1]])
w = min((float(gaps(beam(e), Y).min()), e) for e in range(-30, 91)); say(w[0] > .2, f'beam (outer sheath, 0.19 m) to yoke collider: {w[0]:.2f} m at {w[1]} degrees')
w = min((h - top.get(int(r / .1), -9), e) for e in range(-30, 91, 2) for r, h in ring(beam(e)) if r < 2.5); say(w[0] > .2, f'beam above the base mesh, 360 degrees of azimuth: {w[0]:.2f} m at {w[1]} degrees')
# ---- the beam's end: the plugin's Centre against the exported absorber, the pose built from the plugin's own quaternions
quat = lambda ax, a: np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * q), 2 * (x * z + y * q)] and r for x, y, z, q in [(*(np.array(ax) * math.sin(a / 2)), math.cos(a / 2))] for r in ([1 - 2 * (y * y + z * z), 2 * (x * y - z * q), 2 * (x * z + y * q)], [2 * (x * y + z * q), 1 - 2 * (x * x + z * z), 2 * (y * z - x * q)], [2 * (x * z - y * q), 2 * (y * z + x * q), 1 - 2 * (x * x + y * y)])])
Q = tris('LaserPowerRX_Optics'); rest = math.radians(REST); C = Q.mean(1); Q = Q[np.linalg.norm(np.cross(C, f(REST)), axis=1) < 1.2]; worst = [0., 0., 0.]; count = 0
for az in range(0, 360, 15):
    for e in range(-30, 91, 5):
        R = quat((0, 0, -1), math.radians(az)) @ quat((1, 0, 0), math.radians(e) - rest); d = R @ f(REST); end = d * END; P = Q @ R.T; hit = 4 - axis_hits(P, d * 4, -d)
        off = np.linalg.norm(np.cross((P.reshape(-1, 3)[np.abs(P.reshape(-1, 3) @ d - END) < .02]).mean(0), d)); lift = abs(math.degrees(math.asin(max(-1, min(1, -d[2])))) - e); worst = [max(worst[0], abs(hit - END)), max(worst[1], off), max(worst[2], lift)]; count += 1
say(worst[0] < .012 and worst[1] < .01 and worst[2] < .01, f'beam end in {count} poses (azimuth 0-345, elevation -30 to +90): at most {1000 * worst[0]:.1f} mm from the absorber face along the beam, absorber centre {1000 * worst[1]:.1f} mm off the beam axis')
for n, P in (('RxYoke', yoke), ('RxSweep', free(optics))):      # the shaft ends sit in the bearings, which RxYoke holds
    B = np.array([[float(v) for v in re.findall(r'(-?[\d.]+)f', l)] for l in re.search(n + r' =\s*\[(.*?)\];', CS, re.S)[1].splitlines() if 'new(' in l]); o = np.min([np.max(np.maximum(b[:3] - P, P - b[3:]), axis=1) for b in B], 0); say(o.max() < .003, f'{n}: {len(B)} boxes hold the mesh, furthest outside {1000 * max(o.max(), 0):.0f} mm')
sys.exit(not ok)      # .14 m: straight boxes on an arc; the worst spot is the inner corner of a bearing
