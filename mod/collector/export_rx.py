"""Turns the bake of rx_collector.py into the RX assets of the mod under the file names and asset ids the released block uses.

  python mod/collector/export_rx.py            (after rx_collector.py -- --bake; then the three node scripts it prints)

Runs mod/gimbal/export_tx.py, the exporter of the approved TX, with the RX numbers put in place (each replacement is asserted). Only the RX folder is touched."""
import os
HERE = os.path.dirname(os.path.abspath(__file__)); GIMBAL = os.path.abspath(os.path.join(HERE, '..', 'gimbal', 'export_tx.py')); code = open(GIMBAL, encoding='utf-8').read()
def put(a, b, n=1):
    global code
    assert code.count(a) == n, (code.count(a), a); code = code.replace(a, b)
a, b = code.index("D['block']['impostor'] ="), code.index("stage = tempfile"); code = code[:a] + '''# The model rests as the plugin expects it at zero rotation: yoke and optics turned to look along model -y, the optics raised to Mount.Rest = 90 degrees - .27 rad.
import numpy as np
REST = np.pi / 2 - .27; YAW = np.diag([-1., -1., 1.]); TILT = np.array([[1, 0, 0], [0, np.cos(REST), -np.sin(REST)], [0, np.sin(REST), np.cos(REST)]])
def posed(m, R): return {k: (lambda q: np.concatenate([q[:, :3] @ R.T, q[:, 3:6] @ R.T, q[:, 6:]], 1).ravel().tolist())(np.array(v, float).reshape(-1, 8)) for k, v in m.items() if v}
for lod in D['lods']: lod['ring1'] = posed(lod['ring1'], YAW); lod['ring2'] = posed(lod['ring2'], TILT @ YAW)
for k in ('signs', 'letters'): signs = json.load(open(os.path.join(BAKE, f'LaserPowerRX-{k}.json'))); D[k] = {'base': signs['base'], **{g: posed({'sign': signs[g]}, R)['sign'] for g, R in (('ring1', YAW), ('ring2', TILT @ YAW))}}
def foot(m, r0=2.30, lift=.035, z=-1.25):
    """The plinth stands on a disc of 2.30 m like the released RX, so exactly the same grid cells take a mount point (checks/BaseCollider); its rim of 2.42 m starts
    3.5 cm higher. A slope between them would count as floor, so it is a step: a low wall and a ledge that faces the floor."""
    add = []; inn = lambda p, h: np.r_[p[:2] * r0 / np.hypot(*p[:2]), h]
    for k, v in m.items():
        q = np.array(v, float).reshape(-1, 3, 8); low = q[:, :, 2] < z + 1e-3; r = np.hypot(q[:, :, 0], q[:, :, 1]); floor = low.all(1)
        for t, l in zip(q[~floor], low[~floor]):
            if l.sum() == 2:      # a wall triangle with an edge on the floor
                i = [j for j in range(3) if l[j] and l[(j + 1) % 3]][0]; a, b = t[i, :3], t[(i + 1) % 3, :3]; top = z + lift
                for P in ([np.r_[b[:2], top], np.r_[a[:2], top], inn(a, top), inn(b, top)], [inn(b, top), inn(a, top), inn(a, z), inn(b, z)]):
                    n = np.cross(P[1] - P[0], P[2] - P[0]); n /= np.linalg.norm(n); flat = abs(n[2]) > .5; assert n[2] < -.9 if flat else n[:2] @ a[:2] > 0
                    c = [np.r_[p, n, .4 * np.array(p[:2] if flat else (np.arctan2(p[1], p[0]) * r0, p[2]))] for p in P]; add += [[c[0], c[1], c[2]], [c[0], c[2], c[3]]]
        f = (floor[:, None] & (r > r0))[..., None]; q[..., :2] = np.where(f, q[..., :2] * (r0 / np.maximum(r, 1e-9))[..., None], q[..., :2]); q[..., 2] += lift * (~floor[:, None] & low); m[k] = q.ravel().tolist()
    assert len(add) == 288, len(add); m['PaintedMetalGrey'] = m.get('PaintedMetalGrey', []) + np.array(add).ravel().tolist()
foot(D['lods'][0]['base'])
D['block']['impostor'] = {'debris': {'': [((-1.05, 0, -.60), (2.1, 4.0, 1.2)), ((1.05, 0, -.60), (2.1, 4.0, 1.2))], '_Arm': [((-1.05, 0, 2.2), (2.1, 3.6, 3.2)), ((1.05, 0, 2.2), (2.1, 3.6, 3.2))]}}      # no box may cross the fracture plane x = 0, or it is cut and costs double
FLOOR = -1.25
def disc(n=8, r=2.515):
    """Collector: a shallow dish, gold in front, the painted back drawn in to the converter behind it, so that it still reads as one at 150 m."""
    at = lambda i, a, r: (r * np.cos(2 * np.pi * (i + .5) / n), -a, r * np.sin(2 * np.pi * (i + .5) / n)); out = []
    for i in range(n):
        P = np.array((at(i, .51, r), at(i + 1, .51, r), (0, -.02, 0))); m = np.cross(P[1] - P[0], P[2] - P[0]); out.append(np.concatenate([P, np.tile(m / np.linalg.norm(m), (3, 1)), np.zeros((3, 2))], 1))
        assert m[1] < 0, 'the front faces -y'
    return out + hull([[at(i, .49, r) for i in range(n)], [at(i, -.47, 1.19) for i in range(n)]], cap1=True)
def turn_(a, R): q = np.array(a, float); q[:, :, :3] = q[:, :, :3] @ R.T; q[:, :, 3:6] = q[:, :, 3:6] @ R.T; return q
# Fitted to the outline of the full model from five sides. The three groups must reach into each other (arm into plinth and dish), or they float apart at a distance.
LAST = {'base': hull([ring(6, 2.335, 2.70, -1.25), ring(6, 1.96, 1.42, -.26), ring(6, 1.08, 1.38, .555)], cap1=True),
    'ring1': turn_(hull([ring(4, 1.29, 1.29, -3.455, np.pi / 4), ring(4, 1.47, .53, -2.23, np.pi / 4)]) + bow((-180, -128, -54, 0, 40), (1.95, 2.65, 2.605, 1.95, 2.51), (2.60, 2.78, 2.80, 2.73, 2.50), (.12, .30, .24, .22, .12)), YAW),
    'ring2': turn_(disc(), TILT @ YAW)}
''' + code[b:]
put("D['zc'] = 2.70", "D['zc'] = 3.95"); put("'Assets', 'TX')", "'Assets', 'RX')", 2); put("prefix='LPT-gimbal-'", "prefix='LPT-collector-'"); put("yoke and optics stand above the 5 m cell on purpose; tx_gimbal.py has checked the base", "yoke and optics stand above the cell on purpose; kit_rx.py has checked the base")
code = code.replace('LaserPowerTX', 'LaserPowerRX').replace('git checkout -- mod/LaserPowerEndpoints/Assets/RX', 'git checkout -- mod/LaserPowerEndpoints/Assets/TX').replace('RX stays as committed', 'TX stays as committed')
exec(compile(code, GIMBAL, 'exec'), {'__name__': '__main__', '__file__': GIMBAL})
# ---- one copy of the shared kit materials per project: the TX folder has them, the RX models use them by id
import glob, json, shutil
ASSETS = os.path.join(HERE, '..', 'LaserPowerEndpoints', 'Assets'); ident = lambda f: json.load(open(f, encoding='utf-8-sig'))['$Value']['AssetID']; metas = lambda d: {f: ident(f) for f in glob.glob(os.path.join(ASSETS, d, '**', '*.meta'), recursive=True)}
have = set(metas('TX').values())
for f, i in metas('RX').items():
    if i in have: os.path.isfile(f[:-5]) and os.remove(f[:-5]); os.remove(f); print('shared with TX:', os.path.relpath(f[:-5], ASSETS))
shared = os.path.join(ASSETS, 'RX', 'Textures', 'Shared')
if os.path.isdir(shared) and not os.listdir(shared): os.rmdir(shared); os.path.exists(shared + '.meta') and os.remove(shared + '.meta')
ids = list(metas('RX').values()) + list(have); assert len(ids) == len(set(ids)), 'duplicate asset ids'
