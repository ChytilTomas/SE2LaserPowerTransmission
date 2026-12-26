"""Shared by mod/gimbal/export_tx.py and mod/collector/export_rx.py: distance models, sign plates, and the split of the fractured model into construction and moving groups.

- LOD3 and the last LOD take one small material of the block: every flat face has its own 4 x 4 texel cell with the median colour of the surface it stands for.
- Their normals (and those of LOD2) are smooth, so curved parts do not break up into dark facets.
- The fractured model keeps its two pieces. Within each piece the meshes are grouped (SUFFIX), so that construction can add them in steps and the plugin can hide the
  parked arm and head of a damaged block while it draws the aiming ones."""
import json, os
import numpy as np
from PIL import Image
Image.MAX_IMAGE_PIXELS = None
DECAL, DECAL_ID = 'AtlasDecal_Stickers02', 'c3e749ff-35ff-469c-b7ae-84a5a5d829b3'      # native signs, referenced by id
SUFFIX = ('', '_Pod', '_Cover', '_Arm', '_Head')      # core and floor, service pods, plinth armour, yoke, optics
LAMPS = ('EmissiveOff', 'LaserPowerCyanLens', 'Terminal'); CELL, RES = 4, 256
KIT = os.path.expanduser('~/.claude/skills/se2-asset-design/assets/textures')
tri = lambda a: np.array(a, float).reshape(-1, 3, 8)

# ---------------------------------------------------------------- shapes of the last level, at most 32 triangles each
def hull(loops, inside=None, cap0=False, cap1=False):
    """Triangles between loops of equally many points, facing away from the middle of each stretch."""
    out = []
    def add(P, c):
        P = np.array(P, float); n = np.cross(P[1] - P[0], P[2] - P[0]); L = np.linalg.norm(n)
        if L < 1e-3: return
        if n @ (P.mean(0) - c) < 0: P, n = P[::-1], -n
        out.append(np.concatenate([P, np.tile(n / L, (3, 1)), np.zeros((3, 2))], 1))
    for a, b in zip(loops, loops[1:]):
        c = (np.mean(a, 0) + np.mean(b, 0)) / 2
        for i in range(len(a)): j = (i + 1) % len(a); add((a[i], a[j], b[j]), c); add((a[i], b[j], b[i]), c)
    for on, a, b in ((cap0, loops[0], loops[1]), (cap1, loops[-1], loops[-2])):
        if on:
            for i in range(1, len(a) - 1): add((a[0], a[i], a[i + 1]), np.mean(b, 0))
    return out
def ring(n, rx, ry, z, a0=0): return [(rx * np.cos(a0 + 2 * np.pi * i / n), ry * np.sin(a0 + 2 * np.pi * i / n), z) for i in range(n)]
def bow(ts, r0, r1, half):
    """C-shaped arm round the y axis: a flat back and one inner edge; every argument is a list with one value per station."""
    L = []
    for t, a, b, w in zip(ts, r0, r1, half): c, s = np.cos(np.radians(t)), np.sin(np.radians(t)); L.append([(b * c, -w, b * s), (b * c, w, b * s), (a * c, 0, a * s)])
    return hull(L)

# ---------------------------------------------------------------- normals and colours
def flats(a):
    """Lists of triangles that lie in one plane and share an edge: a flat face takes one colour, or its triangles show as a zigzag."""
    P = np.round(a[:, :, :3], 3); n = np.cross(P[:, 1] - P[:, 0], P[:, 2] - P[:, 0]); n /= np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-12); g = list(range(len(a))); at = {}
    def root(i):
        while g[i] != i: i = g[i]
        return i
    for i, t in enumerate(P):
        for k in range(3):
            for j in at.setdefault(frozenset((tuple(t[k]), tuple(t[k - 1]))), []):
                if n[i] @ n[j] > .99: g[root(j)] = root(i)
            at[frozenset((tuple(t[k]), tuple(t[k - 1])))].append(i)
    out = {}
    for i in range(len(a)): out.setdefault(root(i), []).append(i)
    return list(out.values())
def smooth(a, limit=50):
    """Corner normals averaged over the faces round a point that lie within limit degrees of each other."""
    P = a[:, :, :3]; n = np.cross(P[:, 1] - P[:, 0], P[:, 2] - P[:, 0]); L = np.linalg.norm(n, axis=1, keepdims=True); u = n / np.maximum(L, 1e-12); at = {}
    for i, q in enumerate(np.round(P, 3)):
        for p in q: at.setdefault(tuple(p), []).append(i)
    c = np.cos(np.radians(limit))
    for i, q in enumerate(np.round(P, 3)):
        for k, p in enumerate(q): f = np.array(at[tuple(p)]); f = f[u[f] @ u[i] > c]; v = n[f].sum(0); w = np.linalg.norm(v); a[i, k, 3:6] = v / w if w > 1e-12 else u[i]
    return a
# Paint: the game's relief, roughness, occlusion and colour mask by id, under the even, metal-free base colour of the released blocks. The game adds the player's
# brightness to that of the texture, so with its own darker, half metallic paint (128) a new block in the default grey looked about a third as bright as the released one.
PAINT = {'LaserPowerPaint': 149, 'LaserPowerPaintDark': 85}
CONSTANT = {**{k: ((v,) * 3, 0, 112, 248, 255) for k, v in PAINT.items()}, 'PaintedMetalDarker': ((41, 42, 45), 0, 130, 255, 0), 'PaintedMetalColorable': ((128, 128, 128), 139, 112, 248, 255), 'PaintedMetalGrey': ((57, 57, 57), 139, 112, 248, 0), 'PaintedMetalYellow': ((203, 147, 6), 139, 112, 248, 0),
    'MetalDull': ((189, 184, 178), 255, 107, 250, 0), 'BrushedMetal': ((235, 235, 235), 255, 69, 255, 0), 'Chrome': ((225, 225, 225), 255, 35, 255, 0), 'Rubber': ((3, 3, 3), 0, 126, 178, 0)}      # albedo, metal, roughness, occlusion, colour mask of materials that are not baked
def constant(name):
    if name not in CONSTANT:
        g = lambda k: np.asarray(Image.open(os.path.join(KIT, f'{name}_{k}.png')).convert('RGB')).reshape(-1, 3).mean(0); CONSTANT[name] = (tuple(g('albedo')), 0 if name == 'KitPaint' else 255, g('roughness')[0], 255, 255 if name == 'KitPaint' else 0)
    return CONSTANT[name]
class Palette:
    def __init__(s, bake, name): s.bake, s.name, s.cells, s.tex, s.rng = bake, name, [], {}, np.random.default_rng(0)
    def source(s, high, n=9000):
        """Points spread over a detailed group with the look of the surface there."""
        P, N, C = [], [], []; use = {k: tri(v) for k, v in high.items() if v and k not in LAMPS + (DECAL,) and 'Glass' not in k}; cr = {k: np.cross(v[:, 1, :3] - v[:, 0, :3], v[:, 2, :3] - v[:, 0, :3]) for k, v in use.items()}
        total = sum(np.linalg.norm(c, axis=1).sum() for c in cr.values())
        for k, q in use.items():
            ar = np.linalg.norm(cr[k], axis=1); m = max(20, int(n * ar.sum() / total)); i = s.rng.choice(len(q), m, p=ar / ar.sum()); h = (q[i] * s.rng.dirichlet((1, 1, 1), m)[:, :, None]).sum(1); P.append(h[:, :3]); N.append(cr[k][i] / ar[i][:, None])
            if os.path.exists(os.path.join(s.bake, 'textures', k + '_albedo.png')):
                if k not in s.tex: s.tex[k] = [np.asarray(Image.open(os.path.join(s.bake, 'textures', f'{k}_{t}.png')).convert('RGB')) for t in ('albedo', 'metal', 'roughness', 'ao', 'colormask')]
                T = s.tex[k]; r = T[0].shape[0]; x, y = np.clip((h[:, 6] * r).astype(int), 0, r - 1), np.clip(((1 - h[:, 7]) * r).astype(int), 0, r - 1); C.append(np.c_[T[0][y, x], T[1][y, x, 0], T[2][y, x, 0], T[3][y, x, 0], T[4][y, x, 0]].astype(float))
            else: c = constant(k); C.append(np.tile(np.r_[c[0], c[1:]], (m, 1)).astype(float))
        return np.concatenate(P), np.concatenate(N), np.concatenate(C)
    def paint(s, a, src, n=20, wide=0):
        """Gives every flat face a cell with the median look of the nearest detailed surface that faces the same way; wide: the mean of that many points around it, for the few triangles of the last level."""
        P, N, C = src
        for f in flats(a):
            q = np.concatenate([s.rng.dirichlet((1, 1, 1), n) @ a[i, :, :3] for i in f]); t = a[max(f, key=lambda i: np.linalg.norm(np.cross(a[i, 1, :3] - a[i, 0, :3], a[i, 2, :3] - a[i, 0, :3])))]
            m = np.cross(t[1, :3] - t[0, :3], t[2, :3] - t[0, :3]); m /= max(np.linalg.norm(m), 1e-12); g = np.flatnonzero(N @ m > (.15 if wide else .5)); g = g if len(g) > 40 else np.arange(len(P))
            if wide:
                o = g[C[g, 5] > 170]; g = o if len(o) > wide / 4 else g      # surfaces open to the light
                j = g[np.argsort(((P[g] - q.mean(0)) ** 2).sum(1))[:wide]]; c = C[j]; m = c[:, 6] > 127; c = c[m == (m.mean() > .25)].mean(0)      # the painted part or the bare one, whichever counts, never a blend
                c[5] = 255; s.cell(a, f, c); continue
            j = g[((P[g][None] - q[:, None]) ** 2).sum(2).argmin(1)]; s.cell(a, f, np.median(C[j], 0))
        return a
    def cell(s, a, i, c): k = len(s.cells); s.cells.append(c); w = RES // CELL; a[i, :, 6:] = ((k % w + .5) * CELL / RES, 1 - (k // w + .5) * CELL / RES)
    def save(s):
        w = RES // CELL; assert len(s.cells) <= w * w, len(s.cells); a = np.resize(np.array(s.cells), (w * w, 7))
        a = np.clip(a.reshape(w, w, 7).repeat(CELL, 0).repeat(CELL, 1) + .5, 0, 255).astype(np.uint8); f = lambda k: os.path.join(s.bake, 'textures', f'{s.name}_{k}.png')
        Image.fromarray(a[:, :, :3]).save(f('albedo')); Image.new('RGB', (RES, RES), (128, 128, 255)).save(f('normal'))
        for i, k in enumerate(('metal', 'roughness', 'ao', 'colormask'), 3): Image.fromarray(a[:, :, i]).save(f(k))

def distance_models(D, bake, name, last):
    """LOD3 and last level of every group in the block's far material; last = {group: triangles} from hull() and bow(). Sign plates: LOD0, lifted a little on LOD1, then gone."""
    plates = {m: D.pop(k, None) or json.load(open(os.path.join(bake, f'{name}-{k}.json'))) for m, k in ((DECAL, 'signs'), ('LaserPowerLetters', 'letters'))}      # untouched by the bake's packing
    far = name + 'Far'; pal = Palette(bake, far); L = D['lods']; D['last'] = {}
    for g in ('base', 'ring1', 'ring2'):
        src = pal.source(L[0][g]); keep = {k: v for k, v in L[3][g].items() if k in LAMPS and v}; body = np.concatenate([tri(v) for k, v in L[3][g].items() if v and k not in LAMPS + (DECAL,)])
        L[3][g] = {far: pal.paint(smooth(body), src).ravel().tolist(), **keep}; a = np.array(last[g], float); assert len(a) <= 32, (g, len(a)); D['last'][g] = {far: pal.paint(smooth(a), src, wide=700).ravel().tolist()}
        for i in (1, 2): L[i][g].pop(DECAL, None)
        names = [k for k, v in L[2][g].items() if v and k not in LAMPS]; parts = [tri(L[2][g][k]) for k in names]; a = smooth(np.concatenate(parts), 35)      # LOD2: curved parts lose their facets, plate edges stay
        for k, q in zip(names, np.split(a, np.cumsum([len(q) for q in parts])[:-1])): L[2][g][k] = q.ravel().tolist()
        L[0][g].pop(DECAL, None)
        for m, signs in plates.items():
            if signs.get(g): L[0][g][m] = signs[g]; q = tri(L[0][g][m]); q[:, :, :3] += q[:, :, 3:6] * .003; L[1][g][m] = q.ravel().tolist()
    B = D['block']; B['far'] = far; v = np.array(D['last']['base'][far]).reshape(-1, 8); B['paint_uv'] = v[np.argmax(np.abs(v[:, 3:5]).sum(1)), 6:].tolist(); pal.save(); print('distance colours', len(pal.cells))

# ---------------------------------------------------------------- fractured model
def loose_parts(m):
    """Number of the connected part of every triangle, per material."""
    ids, par = {}, []
    def root(i):
        while par[i] != i: par[i] = par[par[i]]; i = par[i]
        return i
    first = {}
    for k, a in m.items():
        f = []
        for t in np.round(a[:, :, :3], 3):
            q = []
            for p in map(tuple, t):
                if p not in ids: ids[p] = len(par); par.append(len(par))
                q.append(ids[p])
            for x in q[1:]: par[root(x)] = root(q[0])
            f.append(q[0])
        first[k] = f
    return {k: np.array([root(i) for i in f], int) for k, f in first.items()}
def split_base(m, floor):
    """Base mesh by construction step. floor: height of the mounting face; the plinth armour starts .1 m above it."""
    part = loose_parts(m); box = {}
    for k, a in m.items():
        for i, t in zip(part[k], a[:, :, :3]): b = box.setdefault(i, [t.min(0), t.max(0)]); b[0] = np.minimum(b[0], t.min(0)); b[1] = np.maximum(b[1], t.max(0))
    def kind(b, mat):
        c = (b[0] + b[1]) / 2; r, h = np.hypot(c[0], c[1]), c[2] - floor
        if r > 1.45 and .09 < h < .52 and mat != 'PaintedMetalDarker': return '_Cover'
        if abs(c[0]) > 1.12 and abs(c[1]) < .95 and h > .5 and (r > 1.42 or h > .85) and not (abs(r - 1.24) < .07 and abs(c[1]) > .4): return '_Pod'
        return ''
    out = {}
    for k, a in m.items():
        s = np.array([kind(box[i], k) for i in part[k]])
        for x in set(s.tolist()): out.setdefault(x, {})[k] = a[s == x]
    return [(x, out[x]) for x in SUFFIX if x in out]
def patch_exporter(code, floor):
    """The skill's block_export.py with the block's own fractured groups and last level; every replaced text is asserted."""
    for old, new in (
        ('MATS = {}\n', f"MATS = {{'{DECAL}': '{DECAL_ID}'}}\n"),
        ("    elif name in B['glass']:", f"    elif name in {PAINT}:\n        from PIL import Image\n        tmp = os.path.join(os.path.dirname(SRC), name + '_albedo.png'); Image.new('RGB', (64, 64), ({PAINT}[name],) * 3).save(tmp); al = png(tmp, NAME, shared(name + '_albedo.png')); os.remove(tmp)\n"
            "        id_ = material(name, shared(name), '28b46a4e-18ee-459f-a3b1-f268e7a20801', {SLOT['cm']: comptex(name, NAME, 'cm', [al] * 3 + [0, 1], shared(name + '_cm')), SLOT['nr']: '{G}44cd4c36-431c-414b-83fa-ee8f9a17d60b', SLOT['add']: '{G}64d074f0-c7be-420c-992b-22ab38751f3c'})\n"
            "    elif name == 'LaserPowerLetters':      # the state of the game's stickers: cut out, one-sided, never painted\n        import labels; ids = []\n"
            "        for k, im in zip(('albedo', 'opacity'), labels.draw()): tmp = os.path.join(os.path.dirname(SRC), f'{name}_{k}.png'); im.save(tmp); ids.append(png(tmp, NAME, shared(f'{name}_{k}.png'))); os.remove(tmp)\n"
            "        id_ = material(name, shared(name), 'e9645a16-2913-4c3a-a4be-b4caba113cd7', {SLOT['cm']: comptex(name, NAME, 'cm', [ids[0]] * 3 + [0, 1], shared(name + '_cm')), SLOT['nr']: comptex(name, NAME, 'nr', [.5, .5, 1, .5], shared(name + '_nr')), SLOT['add']: comptex(name, NAME, 'add', [1, 0, 0, ids[1]], shared(name + '_add'))})\n    elif name in B['glass']:"),
        ('d = density(name);', "d = 1024 if name == B['far'] else density(name);"),
        ('([boxes(spec)] if n > 1 else [])', "([{k: np.array(v, float).reshape(-1, 3, 8) for k, v in D['last'][g].items()}] if n > 1 else [])"),
        ('return {SHELL: np.array(out)}', "a = np.array(out); a[:, :, 6:] = B['paint_uv']; return {B['far']: a}"),
        ('return boxes([((sg * SIZE[0] / 4, 0, 0), (SIZE[0] / 2, SIZE[1], SIZE[2])) for sg in (-1, 1)])', "return [(s, boxes(b)) for s, b in B['impostor']['debris'].items()]"),
        ('return merged(b, *r)\n    return b', f"return split_base(b, {floor}) + [('_Arm', r[0]), ('_Head', r[1])]\n    return split_base(b, {floor})"),
        ("for i, right in enumerate((False, True)): a, b = split_terminal({k: half(v, right) for k, v in m.items()}); g = f'Fracture_0{i + 1}'; out += [(g, None, g, a), (g + '_T', 'TerminalRight' if right else None, g, b)]",
         "for i, right in enumerate((False, True)):\n        for s, q in m: a, b = split_terminal({k: half(v, right) for k, v in q.items()}); g = f'Fracture_0{i + 1}{s}'; out += [(g, None, g, a), (g + '_T', 'TerminalRight' if right else None, g, b)]"),
        ('"ModelGroups": [g]}', '"ModelGroups": [g + s for s in GROUPS]}'),
        ("F2 = ('Fracture_01', 'Fracture_02')", "F2 = ('Fracture_01', 'Fracture_02'); GROUPS = [s for s, _ in debris(0)]")):
        assert code.count(old) == 1, (code.count(old), old); code = code.replace(old, new)
    return code
