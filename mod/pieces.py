"""Breaks the finished TX and RX models into the 14 and 15 pieces of their fractured models; native blocks of this size have 15.

  python mod/pieces.py            (after the exporters; then make-damaged.cjs and make-build-stages.cjs)

Reads the game files of base, arm (Yoke) and head (Optics) and writes _Fractured*.fbx, the .model entries, one convex shape per piece and the piece numbers in the
block definitions. Each group is cut along the planes between its SEEDS, so the pieces fit together without a gap; the cut is closed with a rough wall of the game's
FracturedMaterial01. Small parts (bolts, lamps, the console) stay whole with the piece they sit on. make-damaged.cjs tears the cut edges.
Numbers, also in Game/OpticalTracking.cs: 1-6 plinth, 7-8 service pods, 9-10 core, 11-12 arm, 13 and up head. From 9 on they are critical: without one of them the block
stops. A piece has the strength of its volume, critical ones twice that, so the TX head is not cut into three: a few hits would stop the block."""
import base64, hashlib, json, os, re, sys, uuid
from multiprocessing import Pool
import numpy as np
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.join(HERE, 'LaserPowerEndpoints', 'Assets'); SKILL = os.path.expanduser('~/.claude/skills/se2-asset-design')
sys.path[:0] = [HERE, os.path.join(SKILL, 'scripts')]
from far_models import loose_parts, split_base
from se2_asset import area3
_code = open(os.path.join(SKILL, 'assets', 'export', 'block_export.py'), encoding='utf-8').read(); exec(_code[_code.index("HEAD = ("):_code.index('def boxes(')])      # HEAD, GAME, fbx(): the writer of every other model of the block
WALL = 'FracturedMaterial01'
CRITICAL = 9; SMALL, LIFT = .75, .12      # LIFT: the plinth's shapes stay this far under its surface; the game refuses to repair a piece while somebody is within .1 m of its shape
ring = lambda r, z: [(r * np.cos(a), r * np.sin(a), z) for a in np.radians(30 + 60 * np.arange(6))]
SEEDS = {      # block space, z up, metres
    'TX': {'': ring(1.95, -2.25) + [(1.9, 0, -1.55), (-1.9, 0, -1.55), (.45, .5, -1.5), (-.45, -.5, -1.25)], '_Arm': [(-1, .2, 1.2), (1, -.2, .7)], '_Head': [(.25, -1.35, 2.9), (-.2, .3, 2.5)]},
    'RX': {'': ring(1.95, -1.05) + [(1.7, 0, -.35), (-1.7, 0, -.35), (.45, .5, -.2), (-.45, -.5, .05)], '_Arm': [(-1.2, .2, 2.4), (1.2, -.2, 1.8)], '_Head': None}}
PIVOT, FLOOR = {'TX': 2.70, 'RX': 3.95}, {'TX': -2.5, 'RX': -1.25}
SCREEN = {'TX': ((2.17, -.236, -1.8), (2.47, .236, -1.35)), 'RX': ((1.94, -.236, -.8), (2.24, .236, -.35))}      # the access panel, a section of its own
STEP = {0: {'': .16, '_Arm': .09, '_Head': .08}, 1: {'': .28, '_Arm': .15, '_Head': .15}, 2: {'': .6, '_Arm': .35, '_Head': .35}}      # mesh width of the walls per LOD; native ones have edges of .26 m

def read(path):
    """{material: triangles x 3 x (position, normal, uv)} of a model file, z up."""
    t = open(path).read(); names = dict((int(a), b) for a, b in re.findall(r'Material: (\d+), "Material::(\w+)"', t)); out = {}
    for g in t.split('Geometry: ')[1:]:
        v = lambda k: np.array(re.search(k + r': \*\d+ \{ a: ([^}]*) \}', g)[1].split(','), float)
        a = np.concatenate([v('Vertices').reshape(-1, 3) * GAME, v('Normals').reshape(-1, 3) * GAME, v('UV').reshape(-1, 2)], 1).reshape(-1, 3, 8); m = v('Materials').astype(int)
        for i in np.unique(m): out.setdefault(names[100 + i], []).append(a[m == i])
    return {k: np.concatenate(v) for k, v in out.items() if 'Glass' not in k}      # glass shatters

def noise(p, k=0):
    """Three numbers in -1..1 that depend on the place only, so both sides of a cut move alike."""
    q = np.round(p, 3); return np.stack([np.modf(np.abs(np.sin(q @ np.array(w) + k) * 43758.5453))[0] * 2 - 1 for w in ((12.9898, 78.233, 37.719), (39.346, 11.135, 83.155), (73.156, 52.235, 9.151))], -1)
def winding(T, Q):
    """How often the surface T goes round each point: over .5 is inside, also where hidden faces were left out."""
    T = T.astype(np.float32); out = np.zeros(len(Q))
    for s in range(0, len(Q), 128):
        q = Q[s:s + 128, None].astype(np.float32); a, b, c = (T[None, :, i] - q for i in range(3)); A, B, C = (np.sqrt((x * x).sum(2)) for x in (a, b, c))
        det = (a * np.cross(b, c)).sum(2); den = A * B * C + (a * b).sum(2) * C + (b * c).sum(2) * A + (c * a).sum(2) * B; out[s:s + 128] = np.arctan2(det, den).sum(1) / (2 * np.pi)
    return out

def clip(tris, n, d, fine):
    """The part of the triangles where x·n <= d. New edges on the plane are split evenly, on both sides at the same points."""
    s = tris[:, :, :3] @ n - d; s[np.abs(s) < 1e-5] = 0; keep = [tris[(s <= 0).all(1)]]
    for t, h in zip(tris[~((s <= 0).all(1) | (s >= 0).all(1))], s[~((s <= 0).all(1) | (s >= 0).all(1))]):
        q, on = [], []
        for i in range(3):
            j = (i + 1) % 3
            if h[i] <= 0: q.append(t[i]); on.append(h[i] == 0)
            if h[i] * h[j] < 0:
                a, b = (i, j) if tuple(t[i, :3]) < tuple(t[j, :3]) else (j, i); x = t[a] + (t[b] - t[a]) * h[a] / (h[a] - h[b]); x[3:6] /= max(np.linalg.norm(x[3:6]), 1e-9); q.append(x); on.append(True)
        full = []
        for i in range(len(q)):
            a, b = q[i], q[(i + 1) % len(q)]; full.append(a); k = int(np.ceil(np.linalg.norm(a[:3] - b[:3]) / fine)) if fine and on[i] and on[(i + 1) % len(q)] else 1
            full += [a + (b - a) * m / k for m in range(1, k)]
        if len(full) == len(q): keep.append(np.array([[q[0], q[i], q[i + 1]] for i in range(1, len(q) - 1)])); continue
        m = np.mean(full, 0); keep.append(np.array([[m, full[i], full[(i + 1) % len(full)]] for i in range(len(full))]))
    return np.concatenate(keep)

def wall(S, i, j, solid, h):
    """The rough inner surface between the pieces of seeds i and j, facing from i to j."""
    si, sj = S[i], S[j]; c, n = (si + sj) / 2, (sj - si) / np.linalg.norm(sj - si); u = np.cross(n, (0, 0, 1) if abs(n[2]) < .9 else (1, 0, 0)); u /= np.linalg.norm(u); v = np.cross(n, u); s = (solid - c) @ n; hit = solid[(s.min(1) < 0) & (s.max(1) > 0)]
    if not len(hit): return np.zeros((0, 3, 8))
    f = (hit.reshape(-1, 3) - c) @ np.stack([u, v], 1); lo = np.floor(f.min(0) / h).astype(int) - 1; hi = np.ceil(f.max(0) / h).astype(int) + 2; at = lambda p: c + p[..., :1] * u + p[..., 1:] * v; low, high = solid.min((0, 1)) - 1e-4, solid.max((0, 1)) + 1e-4      # the shells are open below, where winding numbers reach outside
    def inside(p):
        P = at(p); d = ((P[:, None] - S[None]) ** 2).sum(2); ok = (d[:, i] <= d.min(1) + 1e-6) & (P >= low).all(1) & (P <= high).all(1)
        if ok.any(): ok[ok] = winding(solid, P[ok]) > .5
        return ok
    X, Y = np.meshgrid(np.arange(lo[0], hi[0]), np.arange(lo[1], hi[1]), indexing='ij'); G = np.stack([X, Y], -1) * h; I = inside(G.reshape(-1, 2)).reshape(X.shape); edge = {}
    for ax in (0, 1):      # where the outline crosses the net
        A, B = (I[:-1], I[1:]) if ax == 0 else (I[:, :-1], I[:, 1:]); w = np.argwhere(A != B)
        if not len(w): continue
        o = np.eye(2, dtype=int)[ax]; a, b = G[w[:, 0], w[:, 1]], G[w[:, 0] + o[0], w[:, 1] + o[1]]; flip = ~I[w[:, 0], w[:, 1]]; a, b = np.where(flip[:, None], b, a), np.where(flip[:, None], a, b)
        for _ in range(5): m = (a + b) / 2; k = inside(m)[:, None]; a, b = np.where(k, m, a), np.where(k, b, m)
        for q, p in zip(w, (a + b) / 2): edge[(ax, *q)] = at(p)
    P = at(G); r = noise(P, i * 7 + j); deep = np.pad(I, 1); deep = np.all([np.roll(deep, (a, b), (0, 1)) for a in (-1, 0, 1) for b in (-1, 0, 1)], 0)[1:-1, 1:-1]; k = np.where(deep, 1, .35)[..., None]
    P = P + k * h * (.28 * r[..., :1] * u + .28 * r[..., 1:2] * v) + k * min(.3 * h, .035) * r[..., 2:] * n; out = []
    for a, b in np.argwhere(I[:-1, :-1] | I[1:, :-1] | I[:-1, 1:] | I[1:, 1:]):
        ring_ = ((a, b), (0, a, b)), ((a + 1, b), (1, a + 1, b)), ((a + 1, b + 1), (0, a, b + 1)), ((a, b + 1), (1, a, b)); q = []
        for corner, e in ring_:
            if I[corner]: q.append(P[corner])
            if e in edge: q.append(edge[e])
        for x in range(1, len(q) - 1):
            t = np.array([q[0], q[x], q[x + 1]]); m = np.cross(t[1] - t[0], t[2] - t[0]); L = np.linalg.norm(m)
            if L < 1e-7: continue
            if m @ n < 0: t, m = t[::-1], -m
            out.append(np.concatenate([t, np.tile(m / L, (3, 1)), .39 * np.stack([(t - c) @ u, (t - c) @ v], 1)], 1))
    return np.array(out).reshape(-1, 3, 8)
other = lambda a: np.concatenate([a[:, ::-1, :3], -a[:, ::-1, 3:6], a[:, ::-1, 6:]], 2)

def hull(P):
    """Faces of the convex hull of a few points: normal, distance, corners in order."""
    I = np.array([(a, b, c) for a in range(len(P)) for b in range(a + 1, len(P)) for c in range(b + 1, len(P))]); n = np.cross(P[I[:, 1]] - P[I[:, 0]], P[I[:, 2]] - P[I[:, 0]]); L = np.linalg.norm(n, axis=1); I, n = I[L > 1e-7], n[L > 1e-7] / L[L > 1e-7, None]
    d = (n * P[I[:, 0]]).sum(1); s = n @ P.T - d[:, None]; up, down = s.max(1) < 1e-5, s.min(1) > -1e-5; n = np.concatenate([n[up], -n[down]]); d = np.concatenate([d[up], -d[down]]); F = {}
    for m, e in zip(n, d): F.setdefault(tuple(np.round([*m, e], 3) + 0.), (m, e))
    out = []
    for m, e in F.values():
        on = np.flatnonzero(np.abs(P @ m - e) < 2e-5); c = P[on] - P[on].mean(0); u = c[np.linalg.norm(c, axis=1).argmax()]; u = u / np.linalg.norm(u); out.append((m, e, on[np.argsort(np.arctan2(c @ np.cross(m, u), c @ u))]))
    return out
fan = lambda F: [(f[2][0], f[2][k], f[2][k + 1]) for f in F for k in range(1, len(f[2]) - 1)]
def size(P):
    c = P.mean(0); return sum(abs((P[a] - c) @ np.cross(P[b] - c, P[d] - c)) / 6 for a, b, d in fan(hull(P)))
def cut_off(P, F, n, d):
    """The part of a convex shape (corners, faces) where x·n <= d, as its corners."""
    s = P @ n - d; Q = list(P[s <= 0])
    for f in F:
        for a, b in zip(f[2], np.roll(f[2], -1)):
            if s[a] < 0 < s[b]: Q.append(P[a] - (P[b] - P[a]) * s[a] / (s[b] - s[a]))
            elif s[b] < 0 < s[a]: Q.append(P[b] - (P[a] - P[b]) * s[b] / (s[a] - s[b]))
    return np.unique(np.round(Q, 3), axis=0) if len(Q) > 3 else P[:0]
def shape(P, most=12):
    """At most 12 corners of the convex hull: always the one that sticks out farthest next."""
    D = np.array([(x, y, z) for x in (-1, 0, 1) for y in (-1, 0, 1) for z in (-1, 0, 1) if abs(x) + abs(y) + abs(z) == 1], float); keep = list(dict.fromkeys(int(i) for i in (P @ D.T).argmax(0)))
    while len(keep) < 4: d = np.linalg.norm(P[:, None] - P[keep][None], axis=2).min(1); keep.append(int(d.argmax()))
    while len(keep) < most:
        F = hull(P[keep])
        if not F: d = np.linalg.norm(P[:, None] - P[keep][None], axis=2).min(1); keep.append(int(d.argmax())); continue
        d = (P @ np.array([f[0] for f in F]).T - np.array([f[1] for f in F])).max(1)
        if d.max() < .02: break
        keep.append(int(d.argmax()))
    return P[keep]

def surface(role, n=2500):
    """Points and normals spread evenly over the outside of the base, where there is room for somebody to stand or touch it."""
    P = np.concatenate([a[:, :, :3] for a in read(os.path.join(ROOT, role, f'LaserPower{role}.fbx')).values()]); N = np.cross(P[:, 1] - P[:, 0], P[:, 2] - P[:, 0]); A = np.linalg.norm(N, axis=1); rng = np.random.default_rng(1); k = rng.choice(len(P), n, p=A / A.sum()); u = rng.random((n, 2)); u = np.where(u.sum(1, keepdims=True) > 1, 1 - u, u)
    at = P[k, 0] + u[:, :1] * (P[k, 1] - P[k, 0]) + u[:, 1:] * (P[k, 2] - P[k, 0]); N = N[k] / A[k, None]; ok = (at[:, 2] > FLOOR[role] + .06) & (np.hypot(*at[:, :2].T) > 1.2) & (N[:, 2] > -.3); at, N = at[ok], N[ok]
    for o in np.concatenate([np.zeros((1, 3)), .2 * np.eye(3), -.2 * np.eye(3)[:2]]): ok = winding(P, at + N * .3 + o) < .3; at, N = at[ok], N[ok]
    return at, N
def duck(P, skin, least=.4):
    """Cuts a shape back until it stays LIFT under the outside of the base, by the plane that costs least. It keeps 40 % of its size: a piece without volume has no strength."""
    at, N = skin; todo = np.ones(len(at), bool); full = size(P)
    while True:
        F = hull(P); s = (at @ np.array([f[0] for f in F]).T - np.array([f[1] for f in F])).max(1); s[~todo] = 9; i = s.argmin()
        if s[i] > LIFT - .005: return P
        r = np.array([*at[i, :2], 0]) / np.hypot(*at[i, :2]); best = max((cut_off(P, F, n, at[i] @ n - LIFT) for n in (N[i], r, np.array([0, 0, 1.]), (r + (0, 0, 1)) / 2 ** .5, (r + (0, 0, 2)) / 5 ** .5)), key=lambda q: size(q) if len(q) > 3 else 0)
        if len(best) > 3 and least * full < size(best) < size(P) - 1e-5: P = best
        else: todo[i] = False

piece = lambda i: f'Fracture_{i:02d}' + ('' if i < 11 else '_Arm' if i < 13 else '_Head')      # the SDK wants a part of the model with the name of every piece
load = lambda f: json.load(open(f, encoding='utf-8-sig'))
def save(f, v): open(f, 'w', encoding='utf-8', newline='\n').write(json.dumps(v, indent=2) + '\n')
def rehash(f, like=None, id_=None):
    m = load(f + '.meta' if os.path.exists(f + '.meta') else like); m['$Value']['AssetID'] = id_ or m['$Value']['AssetID']; m['$Value']['InternalItems'][0]['FileHash'] = base64.b64encode(hashlib.md5(open(f, 'rb').read()).digest()).decode(); save(f + '.meta', m)

def build(role):
    stem = os.path.join(ROOT, role, f'LaserPower{role}'); up = np.r_[0, 0, PIVOT[role], np.zeros(5)]; name = lambda g, i: f'Fracture_{i:02d}{g}'; levels, points = [], {}; seeds = dict(SEEDS[role])
    def part(suffix, i):
        while not os.path.exists(f := stem + suffix + (f'_LOD{i}' if i else '') + '.fbx'): i -= 1
        return {k: a + (up if suffix else 0) for k, a in read(f).items()}
    if seeds['_Head'] is None:      # the collector: three sectors of the dish
        P = np.concatenate([a[:, :, :3].reshape(-1, 3) for a in part('_Optics', 0).values()]); c = P.mean(0); _, V = np.linalg.eigh(np.cov((P - c).T)); seeds['_Head'] = [c + 1.2 * (np.cos(a) * V[:, 1] + np.sin(a) * V[:, 2]) for a in np.radians((20, 140, 260))]
    first = {'': 1, '_Arm': 11, '_Head': 13}
    for lod in range(5):
        cut = {}      # (group, section) -> material -> triangles
        put = lambda g, k, a: len(a) and cut.setdefault(g, {}).setdefault(k, []).append(a)
        if lod == 4:      # far level: the few boxes it always had, each face with the nearest piece
            for g, suffix in (('', ''), ('_Arm', '_Arm')):
                S = np.array(seeds[g]); t = open(stem + '_Fractured_LOD4.fbx').read(); boxes = {}
                for node in t.split('Geometry: ')[1:]:
                    if (('_Arm' in node.split('"')[1]) == (g == '_Arm')): v = lambda k: np.array(re.search(k + r': \*\d+ \{ a: ([^}]*) \}', node)[1].split(','), float); boxes.setdefault(re.search(r'"Material::(\w+)"', t)[1], []).append(np.concatenate([v('Vertices').reshape(-1, 3) * GAME, v('Normals').reshape(-1, 3) * GAME, v('UV').reshape(-1, 2)], 1).reshape(-1, 3, 8))
                for k, a in boxes.items():
                    a = np.concatenate(a); near = ((a[:, :, :3].mean(1)[:, None] - S[None]) ** 2).sum(2).argmin(1)
                    for i in np.unique(near): put(name(g, first[g] + i), k, a[near == i])
        else:
            for g, suffix in (('', ''), ('_Arm', '_Yoke'), ('_Head', '_Optics')):
                S = np.array(seeds[g], float); m = part(suffix, lod); near = lambda P: ((P[:, None] - S[None]) ** 2).sum(2).argmin(1); loose = loose_parts(m); box = {}
                for k, a in m.items():
                    for i, t in zip(loose[k], a[:, :, :3]): b = box.setdefault(i, [t.min(0), t.max(0)]); b[0] = np.minimum(b[0], t.min(0)); b[1] = np.maximum(b[1], t.max(0))
                section = {}
                if g == '':
                    for s, q in split_base(m, FLOOR[role]):
                        for k, a in q.items(): section.setdefault(k, []).append((s, a))
                else: section = {k: [(g, a)] for k, a in m.items()}
                whole = {i: int(near(((b[0] + b[1]) / 2)[None])[0]) for i, b in box.items() if (b[1] - b[0]).max() < SMALL}
                for k, list_ in section.items():
                    lookup = {t.tobytes(): i for t, i in zip(m[k], loose[k])}
                    for s, a in list_:
                        ids = np.array([whole.get(lookup[t.tobytes()], -1) for t in a])
                        if lod == 3: ids = np.where(ids < 0, near(a[:, :, :3].mean(1)), ids)
                        for i in range(len(S)):
                            put(name(s, first[g] + i), k, a[ids == i]); rest = a[ids < 0]
                            for j in range(len(S)):
                                if j != i and len(rest): d = S[j] - S[i]; L = np.linalg.norm(d); rest = clip(rest, d / L, (S[i] + S[j]) @ d / 2 / L, .13 if lod == 0 else 0)
                            put(name(s, first[g] + i), k, rest)
                if lod in STEP:
                    solid = np.concatenate([a[:, :, :3] for k, a in m.items() if k not in ('AtlasDecal_Stickers02', 'LaserPowerLetters')])
                    for i in range(len(S)):
                        for j in range(i + 1, len(S)):
                            w = wall(S, i, j, solid, STEP[lod][g])
                            if len(w): put(name(g, first[g] + i), WALL, w); put(name(g, first[g] + j), WALL, other(w))
        nodes, lo, hi = [], *np.array(SCREEN[role])
        for g in sorted(cut):
            q = {k: np.concatenate(v) for k, v in cut[g].items()}; q = {k: a[area3(a[:, :, :3]) > 5e-9] for k, a in q.items()}
            if lod == 0: points.setdefault(int(g[9:11]), []).extend(a[:, :, :3].reshape(-1, 3) for a in q.values())
            panel = {k: ((a[:, :, :3] >= lo - 1e-3) & (a[:, :, :3] <= hi + 1e-3)).all((1, 2)) for k, a in q.items()}; nodes.append((g, None, g, {k: a[~panel[k]] for k, a in q.items()}))
            if any(p.any() for p in panel.values()): nodes.append((g + '_T', 'TerminalRight' if lod < 2 else None, g, {k: a[panel[k]] for k, a in q.items()})); screen = int(g[9:11]) if lod == 0 else screen
        f = stem + '_Fractured' + (f'_LOD{lod}' if lod else '') + '.fbx'; text, mats, tris = fbx(nodes); open(f, 'w', newline='\n').write(text); rehash(f); levels.append(mats)
        parts = len({(n[2], k) for n in nodes for k, a in n[3].items() if len(a)}); print(f'{role} LOD{lod}: {tris} triangles, {len({n[2][:11] for n in nodes})} pieces, {parts} mesh parts, {len(mats)} materials, broken faces {sum(len(n[3].get(WALL, ())) for n in nodes)}')
    # one convex shape per piece
    skin = surface(role)
    data, acc, view, node, col = b'', [], [], [], []; volume = {}
    count_ = first['_Head'] + len(seeds['_Head'])
    solid = [shape(np.unique(np.round(np.concatenate(points[i]), 3), axis=0), 12 if i < 11 else 60 // (count_ - 11)) for i in range(1, count_)]      # the block may have 180 corners
    with Pool(5) as pool: solid[:10] = map(shape, pool.starmap(duck, [(P, skin) for P in solid[:10]], 1))
    for i, P in enumerate(solid, 1):
        V = P * GAME; idx = np.array(fan(hull(P))).ravel(); volume[i] = size(P)
        for b, count, t, extra, target in ((V.astype('<f4').tobytes(), len(V), 'VEC3', {'componentType': 5126, 'max': V.max(0).tolist(), 'min': V.min(0).tolist()}, 34962), (idx.astype('<u2').tobytes() + b'\0' * (-2 * len(idx) % 4), len(idx), 'SCALAR', {'componentType': 5123}, 34963)):
            view.append({'buffer': 0, 'byteLength': count * (12 if t == 'VEC3' else 2), 'byteOffset': len(data), 'target': target}); acc.append({'bufferView': len(view) - 1, 'count': count, 'type': t, **extra}); data += b
        col.append({'collisionSystems': ['System_0'], 'collideWithSystems': ['System_0'], 'convex': {'mesh': i - 1}}); node.append({'name': piece(i), 'mesh': i - 1, 'extensions': {'MSFT_rigid_bodies': {'rigidBody': {'inverseMass': 1}, 'collider': i - 1, 'physicsMaterial': 0}}})
    f = stem + '_Fractured_collision'; open(f + '.bin', 'wb').write(data)
    save(f + '.gltf', {'asset': {'version': '2.0'}, 'extensionsUsed': ['MSFT_collision_primitives', 'MSFT_rigid_bodies'], 'extensions': {'MSFT_collision_primitives': {'colliders': col}, 'MSFT_rigid_bodies': {'physicsMaterials': [{'staticFriction': .5, 'dynamicFriction': .5, 'restitution': 0}]}}, 'scene': 0, 'scenes': [{'nodes': list(range(len(node)))}], 'nodes': node,
        'meshes': [{'name': n['name'], 'primitives': [{'attributes': {'POSITION': 2 * i}, 'indices': 2 * i + 1}]} for i, n in enumerate(node)], 'accessors': acc, 'bufferViews': view, 'buffers': [{'byteLength': len(data), 'uri': os.path.basename(f) + '.bin'}]})
    rehash(f + '.gltf'); rehash(f + '.bin', f + '.gltf.meta', str(uuid.uuid5(uuid.UUID('3f0f9c7e-0f6b-4a55-9a0e-6f2a7d1c5b84'), f'LaserPower{role}_Fractured_collision.bin')))
    w = {i: v * (2 if i >= CRITICAL else 1) for i, v in volume.items()}; print(role, 'share of the strength, %:', {i: round(float(100 * v / sum(w.values())), 1) for i, v in w.items()}, 'corners', sum(a['count'] for a in acc[::2]), 'console on piece', screen)
    # model and definitions
    m = load(stem + '_Fractured.model'); v = m['$Value']; v['MaterialAssignments'] = [x for x in v['MaterialAssignments'] if x['MaterialName'] != WALL] + [{'MaterialName': WALL, 'MaterialReference': broken}]
    for a, mats in zip(v['GeometryAssets'], levels): a['UsedMaterials'] = mats
    groups = sorted({g for g in all_groups(stem)}); v['CollisionShapesAsset']['GroupsByFracture'] = [{'FractureId': piece(i), 'ModelGroups': [g for g in groups if g[9:11] == f'{i:02d}']} for i in range(1, count_)]; save(stem + '_Fractured.model', m); rehash(stem + '_Fractured.model')
    f = stem + '_BreakableBlockDefinition.partialdef'; m = load(f); m['$Value']['Manipulator']['CriticalFractures']['Added'] = [{'Id': piece(i)} for i in range(CRITICAL, count_)]; save(f, m)
    f = stem + '_BlockModelDefinition.partialdef'; m = load(f)
    for c in m['$Value']['Manipulator']['Dummies']['Changed']:
        if c['Value'].get('SupportingFracture'): c['Value']['SupportingFracture'] = {'Id': f'Fracture_{screen if c["Value"]["Name"] == "TerminalRight" else 9:02d}'}
    open(f, 'w', encoding='utf-8', newline='\n').write(json.dumps(m, indent=2))
def all_groups(stem):
    for i in range(5): yield from re.findall(r'P: "GROUP", "KString", "", "U", "(\w+)"', open(stem + '_Fractured' + (f'_LOD{i}' if i else '') + '.fbx').read())

if __name__ == '__main__':
    from se2_asset import SDK_ASSETS
    native = load(os.path.join(SDK_ASSETS, 'Blocks', 'GatlingTurret', '600', 'Models', 'Fractured', 'GatlingTurret600_Fractured.model'))
    broken = next(x['MaterialReference'] for x in native['$Value']['MaterialAssignments'] if x['MaterialName'] == WALL)
    for role in sys.argv[1:] or ('TX', 'RX'): build(role)
