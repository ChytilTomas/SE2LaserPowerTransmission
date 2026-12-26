"""The pieces of the broken blocks (mod/pieces.py), measured on the game files.
  python checks/pieces.py      exit 1 when something is wrong
- every piece has a shape and visible parts, all pieces hang together (the game joins shapes up to .1 m apart), no shape reaches below the floor;
- repair space: the game does not repair a piece while anybody is within .1 m of its shape. Share of the plinth's outside where a player can stand or touch and still repair;
- the damaged model has the same parts; standing and flying arm and head carry the same dents (compared with _Yoke_Damaged and _Optics_Damaged)."""
import json, os, re, struct, sys
import numpy as np
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'mod')); import pieces as p
FAR = .1; bad = []
def say(ok, text): print('ok  ' if ok else 'FAIL', text); ok or bad.append(text)

def shapes(role):
    f = os.path.join(p.ROOT, role, f'LaserPower{role}_Fractured_collision.gltf'); d = p.load(f); b = open(os.path.join(os.path.dirname(f), d['buffers'][0]['uri']), 'rb').read(); out = {}
    for n in d['nodes']:
        a = d['accessors'][d['meshes'][n['mesh']]['primitives'][0]['attributes']['POSITION']]; v = d['bufferViews'][a['bufferView']]; out[int(n['name'][9:11])] = np.frombuffer(b, '<f4', a['count'] * 3, v['byteOffset']).reshape(-1, 3) * p.GAME
    return out
def apart(A, B, steps=300):
    """Distance of two convex shapes (Gilbert)."""
    M = (A[:, None] - B[None]).reshape(-1, 3); x = M[(M ** 2).sum(1).argmin()]
    for _ in range(steps):
        s = M[(M @ x).argmin()]; d = s - x; g = -(x @ d)
        if g < 1e-7: break
        x = x + d * min(1, g / (d @ d))
    return np.linalg.norm(x)
def outside(P, planes): return np.max([P @ n - d for n, d, _ in planes], 0)      # at least this far from a convex shape
def groups(role, name):
    t = open(os.path.join(p.ROOT, role, f'LaserPower{role}{name}.fbx')).read(); out = {}
    for g in t.split('Geometry: ')[1:]:
        v = np.array(re.search(r'Vertices: \*\d+ \{ a: ([^}]*) \}', g)[1].split(','), float).reshape(-1, 3) * p.GAME; out.setdefault(re.search(r'"Geometry::(\w+)"', g)[1], []).append(v)
    return {k: np.concatenate(v) for k, v in out.items()}

for role in ('TX', 'RX'):
    H = shapes(role); ids = list(H); F = {i: p.hull(v) for i, v in H.items()}; model = p.load(os.path.join(p.ROOT, role, f'LaserPower{role}_Fractured.model'))['$Value']['CollisionShapesAsset']['GroupsByFracture']
    say(len(ids) == len(model) == (14 if role == 'TX' else 15) and all(g['ModelGroups'] for g in model) and sum(map(len, H.values())) <= 180, f'{role}: {len(ids)} pieces, {sum(map(len, H.values()))} corners')
    near = {i: [j for j in ids if j != i and apart(H[i], H[j]) <= FAR] for i in ids}; seen, todo = set(), [ids[0]]
    while todo: i = todo.pop(); seen.add(i); todo += [j for j in near[i] if j not in seen]
    say(len(seen) == len(ids), f'{role}: pieces hang together, neighbours {({i: len(v) for i, v in near.items()})}')
    say(min(v[:, 2].min() for v in H.values()) >= p.FLOOR[role] - .02, f'{role}: nothing below the floor')
    C, N = p.surface(role, 3000); C = C + N * .02; free = np.min([outside(C, F[i]) for i in ids], 0) >= FAR; share, box = 100 * free.mean(), np.array([[-2.5, -2.5, -9], [2.5, 2.5, p.FLOOR[role] + (5 if role == 'TX' else 2.5)]])
    say(share > 85, f'{role}: repair works beside {share:.0f} % of the outside of the base (two boxes until HybridFinal4: {100 * ((C < box[0]) | (C > box[1])).any(1).mean():.0f} %)')
    fr, da = groups(role, '_Fractured'), groups(role, '_Damaged'); say({k: len(v) for k, v in fr.items()} == {k: len(v) for k, v in da.items()}, f'{role}: damaged model has the same {len(da)} groups')
    for part, suffix in (('Yoke', '_Arm'), ('Optics', '_Head')):
        whole, bent = groups(role, f'_{part}'), groups(role, f'_{part}_Damaged'); a = np.concatenate(list(whole.values())); b = np.concatenate(list(bent.values())); at = {q.tobytes(): i for i, q in enumerate(np.round(a, 3).astype('f4') + 0)}; miss = []
        for g in fr:
            if not g.endswith(suffix): continue
            q = np.round(fr[g] - (0, 0, p.PIVOT[role]), 3).astype('f4') + 0; i = np.array([at.get(v.tobytes(), -1) for v in q]); miss.append(np.linalg.norm(da[g][i >= 0] - (0, 0, p.PIVOT[role]) - b[i[i >= 0]], axis=1))
        m = np.concatenate(miss); say(np.percentile(m, 95) < .005, f'{role} {part}: {len(m)} shared points, flying and standing dents differ {1000 * np.percentile(m, 95):.1f} mm at most (95 %)')
print('pieces:', 'ALL PASS' if not bad else f'{len(bad)} faults'); sys.exit(bool(bad))
