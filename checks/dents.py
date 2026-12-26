"""Do the dents hide what was visible, or push the inside out? The same points of the outside on the fractured and on the damaged model: how many are covered from close by
only on the damaged one, and by what. The dents move fine parts exactly and coarse plates only at their corners, so grilles sink in and broken faces show through.
  python checks/dents.py [folder with TX and RX]      exit 1 above 1.5 % covered or .2 % covered by broken faces. Models that looked right have 0.4 to 1.2 %, faulty ones 3 %;
  one covered grille is below the limit, so look at the pods as well"""
import os, sys
from multiprocessing import Pool
import numpy as np
sys.path.insert(0, os.path.expanduser('~/.claude/skills/se2-asset-design/scripts')); import se2_asset
SHOW = int(os.environ.get('SHOW', 3)); ROOT = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'mod', 'LaserPowerEndpoints', 'Assets')

def load(role, name):
    M = se2_asset.read_fbx(os.path.join(ROOT, role, f'LaserPower{role}{name}.fbx')); return np.concatenate([m['P'] for m in M]), np.array([str(m['mats'][k]) for m in M for k in m['M']])
def covered(P, k, w, far):
    """For points w (weights) on triangles k: index of a triangle at most far in front, or -1."""
    a, U, V = P[:, 0], P[:, 1] - P[:, 0], P[:, 2] - P[:, 0]; lo, hi = P.min(1), P.max(1); at = (P[k] * w[:, :, None]).sum(1); n = np.cross(U[k], V[k]); n /= np.linalg.norm(n, axis=1)[:, None]; out = np.full(len(k), -1); deep = np.zeros(len(k))
    for i, (o, d) in enumerate(zip(at, n)):
        e = o + d * far; t = np.flatnonzero(((hi >= np.minimum(o, e)) & (lo <= np.maximum(o, e))).all(1)); h = np.cross(d, V[t]); q = (U[t] * h).sum(1); ok = abs(q) > 1e-12; f = np.where(ok, 1 / np.where(ok, q, 1), 0); s = o - a[t]; c = np.cross(s, U[t])
        x, y, z = f * (s * h).sum(1), f * (c @ d), f * (V[t] * c).sum(1); hit = ok & (x >= 0) & (y >= 0) & (x + y <= 1) & (z > .0015) & (z < far)
        if hit.any(): j = np.where(hit, z, 9).argmin(); out[i], deep[i] = t[j], z[j]
    return out, deep, at
def role_(role, n=9000):
    P, m = load(role, '_Fractured'); D, md = load(role, '_Damaged'); area = np.linalg.norm(np.cross(P[:, 1] - P[:, 0], P[:, 2] - P[:, 0]), axis=1) * (m != 'FracturedMaterial01'); r = np.random.default_rng(1); k = r.choice(len(P), n, p=area / area.sum()); w = r.dirichlet((1, 1, 1), n)
    free = covered(P, k, w, .12)[0] < 0; k, w = k[free], w[free]; j, deep, at = covered(D, k, w, .05); hid = j >= 0; by = md[j]; wall = hid & (by == 'FracturedMaterial01'); worst = {}
    for a, b in zip(m[k[hid]], by[hid]): worst[f'{a} by {b}'] = worst.get(f'{a} by {b}', 0) + 1
    return role, len(k), 100 * hid.mean(), 100 * wall.mean(), sorted(worst.items(), key=lambda x: -x[1])[:5], [(' '.join(f'{v:.2f}' for v in x), m[a], b, f'{1000 * z:.0f} mm') for x, a, b, z in zip(at[hid], k[hid], by[hid], deep[hid])][:SHOW]
if __name__ == '__main__':
    bad = 0
    with Pool(2) as pool:
        for role, n, hid, wall, worst, at in pool.map(role_, ('TX', 'RX')):
            fail = hid > 1.5 or wall > .2; bad += fail; print('FAIL' if fail else 'ok  ', f'{role}: {n} points of the outside, {hid:.2f} % covered once dented, {wall:.2f} % by broken faces', worst, 'at', at)
    print('dents:', 'ALL PASS' if not bad else f'{bad} models'); sys.exit(bool(bad))
