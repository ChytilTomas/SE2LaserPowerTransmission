"""Gap between every label or sticker and the surface below it, on the exported models: a floating one shows a shadow around it in the game.
  python checks/label_gaps.py [-v]      exit 1 over LIMIT: 3.8 mm (triangle on the round RX rim) looked right in the game, 6.5 mm did not"""
import json, os, sys
import numpy as np
LIMIT, ROOT = .0045, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'bin', 'asset')
PLATES = ('LaserPowerLetters', 'AtlasDecal_Stickers02'); bad = 0
def gaps(p, n, T):
    """Distances from p against n to the triangles T below it, nearest first."""
    a, u, v = T[:, 0], T[:, 1] - T[:, 0], T[:, 2] - T[:, 0]; h = np.cross(-n, v); d = (u * h).sum(1); ok = abs(d) > 1e-12; f = np.where(ok, 1 / np.where(ok, d, 1), 0)
    s = p - a; x = f * (s * h).sum(1); q = np.cross(s, u); y = f * (q @ -n); t = f * (v * q).sum(1); return np.sort(t[ok & (x >= 0) & (y >= 0) & (x + y <= 1) & (t > -.002)])
for name in ('LaserPowerTX', 'LaserPowerRX'):
    D = json.load(open(os.path.join(ROOT, name, name + '-export.json'))); L = D['lods'][0]
    for g, M in L.items():
        if not any(M.get(m) for m in PLATES): continue
        tri = lambda m: np.array(M[m], float).reshape(-1, 3, 8); S = np.concatenate([tri(m)[:, :, :3] for m in M if m not in PLATES and len(M[m])])
        for m in PLATES:
            if m not in M: continue
            for t in tri(m):
                c = t[:, :3].mean(0); n = t[0, 3:6]; q = [gaps(.8 * p + .2 * c, n, S) for p in (*t[:, :3], c)]; q = [x[0] if len(x) else np.inf for x in q]; over = max(q) > LIMIT; bad += over
                if over or '-v' in sys.argv: print('FAIL' if over else 'ok  ', name, g, m, 'at', c.round(2), 'gap mm', [round(1000 * float(x), 1) for x in q])
print('label gaps:', 'ALL PASS' if not bad else f'{bad} triangles over {1000 * LIMIT} mm'); sys.exit(bool(bad))
