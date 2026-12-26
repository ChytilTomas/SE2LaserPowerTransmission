"""Share of the terminal screen hidden by geometry up to 12 cm in front of it, on the intact, fractured and damaged models. The dented TX panel once hid 42 %.
  python checks/screen_cover.py [model.fbx ...]      exit 1 when anything covers a screen"""
import os, sys
import numpy as np
sys.path.insert(0, os.path.expanduser('~/.claude/skills/se2-asset-design/scripts')); import se2_asset
ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'mod', 'LaserPowerEndpoints', 'Assets')
files = sys.argv[1:] or [os.path.join(ROOT, r, f'LaserPower{r}{s}.fbx') for r in ('TX', 'RX') for s in ('', '_Fractured', '_Damaged')]
G = [(u, v) for u in np.linspace(.03, .94, 24) for v in np.linspace(.03, .94, 24) if u + v < .97]; bad = 0
for f in files:
    M = se2_asset.read_fbx(f); P = np.concatenate([m['P'] for m in M]); N = np.concatenate([m['N'] for m in M])[:, 0]
    mats = np.array([str(m['mats'][k]) for m in M for k in m['M']]); T = np.char.find(mats, 'Terminal') >= 0; a, U, V = P[:, 0], P[:, 1] - P[:, 0], P[:, 2] - P[:, 0]; hid = {}; n = 0
    for t, d in zip(P[T], N[T]):
        for u, v in G:
            h = np.cross(d, V); k = (U * h).sum(1); ok = abs(k) > 1e-12; i = np.where(ok, 1 / np.where(ok, k, 1), 0); n += 1
            s = t[0] + u * (t[1] - t[0]) + v * (t[2] - t[0]) - a; q = np.cross(s, U); x, y, z = i * (s * h).sum(1), i * (q @ d), i * (V * q).sum(1)
            for m in set(mats[ok & (x >= 0) & (y >= 0) & (x + y <= 1) & (z > .0004) & (z < .12)]): hid.setdefault(m, set()).add(n)
    c = len(set().union(*hid.values())) / n if n else 1; bad += c > 0
    print('FAIL' if c else 'ok  ', os.path.basename(f), 'no screen found' if not n else f'covered {100 * c:.0f} %', {m: len(v) for m, v in hid.items()} or '')
print('screen cover:', 'ALL PASS' if not bad else f'{bad} models'); sys.exit(bool(bad))
