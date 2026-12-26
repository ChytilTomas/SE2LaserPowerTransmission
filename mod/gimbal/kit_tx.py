# Frame of the TX gimbal model: names, frozen pivots and envelopes, shape helpers. Executed by tx_gimbal.py after it has set NAME. Builds on the SE2-Asset-Design kit.
# Author space: metres, z up, block centre at the origin. Groups: base (static), ring1 = yoke (azimuth, about z), ring2 = optics (elevation, about x).
# Yoke and optics are built about the elevation pivot (0, 0, 2.70) and shifted OFF metres along x while authoring.
# The file name starts with "kit" so that the kit's reports name the line in tx_gimbal.py, not a line in here.
import os, sys, math
SIZE, ATLASES, ATLAS_RES, SMOOTH = (5.0, 5.0, 5.0), 1, 2048, 12      # SMOOTH: bends over 12 degrees stay sharp, so broad armour facets shade flat
FLIPS = {'ring1': [(1, -1, 1)]}      # the C-arm is symmetric front to back only
LIT_TOL = dict(base=.08, ring1=.23, ring2=.23)      # .23: two of the nine test rays may differ, STEP in the kit keeps edges clean. copies share texels only where they are about equally open: at .45 the shadow of the service pods was printed on the open armour shells
PIVOT, LENS_A = (0, 0, 2.70), 1.964           # Game/OpticalTracking.cs: Tx pivot and CentreOffset, both frozen
STATUS, LENS, SCREEN = 'EmissiveOff', 'LaserPowerCyanLens', 'Terminal'      # game material names: the plugin swaps EmissiveOff for the status colour
CYAN = (70, 214, 255)
EMISSIVE = {STATUS: (CYAN, 10), LENS: (globals().get('BEAM_RGB', CYAN), 14), SCREEN: ((60, 150, 220), 4)}
TILE_SMOOTH = .978                            # tiled plates keep their chamfers crisp, only facets under 12 degrees blend
DRIFT = False                                 # even paint and metal: the slow drift of the bake stepped where plates share texels
SCRATCH = 'none'                              # no hairlines: on repainted armour they read as light flecks
TILE_MATS = {}                                # no plate is cut into a baked rim and a tiled middle: whole parts are tiled
DECAL = 'AtlasDecal_Stickers02'      # the game's own sign atlas, referenced by the export, never copied
_x = dict(lens=((.030, .070, .170), 1, .07, 0, False), ceram=((.52, .47, .40), 0, .30, 0, False), niob=((.50, .52, .56), 1, .16, 0, False),
          paintdk=((.085, .089, .098), 0, .42, 1, True), yellow=((.62, .36, .02), 0, .45, 0, True), rubber=((.016, .016, .018), 0, .55, 0, False), gold=((.70, .47, .16), 1, .22, 0, False))
_x.update(globals().get('EXTRA_MATS', {})); EXTRA_MATS = _x
# Lettering, vents and screws are small baked patches on native plates: their ground takes the mean values of the plate's material (PAINT in mod/far_models.py, or the game's).
EXTRA_MATS = {**globals().get('EXTRA_MATS', {}), 'paint': ((.30, .30, .30), 0, .44, 1.0, True), 'paintdk': ((.089, .089, .089), 0, .44, 1.0, True), 'gun': ((.040, .040, .040), .545, .44, 0, True)}
KIT = os.path.expanduser('~/.claude/skills/se2-asset-design/assets/kit')
exec(compile(open(KIT + '/kit.py', encoding='utf-8').read(), 'kit.py', 'exec'))

TONE.update(paint=0, paintdk=0, gun=0)      # no tint per part: baked patches lie on tiled plates and must have their exact colour
_part, _louvre, _groove = part, louvre, groove_rect
def louvre(p, c, N, U, w, h, n, *a, **k):
    """The kit's vent; the opening gets a baked face of its own, so the plate around it can take a tiling material."""
    _louvre(p, c, N, U, w, h, n, *a, **k); low_quad(c, N, U, w, h, 2)
def groove_rect(p, c, N, U, w, h, width=.010, depth=.006):
    """The kit's panel line, likewise on four baked strips."""
    _groove(p, c, N, U, w, h, width, depth); c, N, U = Vector(c), Vector(N), Vector(U); V = N.cross(U); e = width + .004
    for a in (-1, 1): low_quad(c + V * a * h / 2, N, U, w + e, e); low_quad(c + U * a * w / 2, N, U, e, h - e)
_part = part
TILE_SCALE = {'PaintedMetalDarker': .4, 'LaserPowerPaint': .4, 'LaserPowerPaintDark': .4, 'PaintedMetalGrey': .4, 'PaintedMetalYellow': .4, 'BrushedMetal': .8, 'Chrome': .8, 'Rubber': .8}      # repeats per metre; .4 = 1638 px/m as on native blocks
# Every part takes the game's own material for its class. Baked: what the game has no material for (gold, coated lens, absorber) and patches with detail.
NATIVE = dict(paint='LaserPowerPaint', paintdk='LaserPowerPaintDark', gun='PaintedMetalGrey', steel='BrushedMetal', brushed='BrushedMetal', chrome='Chrome', dark='Rubber', rubber='Rubber', yellow='PaintedMetalYellow')
def part(bm, mat='paint', grp=None, tile=None, **k):
    """The kit's part(), with the rotating group read from where the piece stands. tile: a tiling material instead of atlas texels, for bodies seen only through gaps."""
    if grp in (None, 'base'):
        bm.verts.ensure_lookup_table(); grp = group_of(bm.verts[0].co)
    tile = tile or NATIVE.get(mat)
    if tile == 'own': tile = None      # carries baked detail: louvres, panel lines, lettering
    p = _part(bm, mat, grp, **k)
    if tile and BAKE:
        me = LOWS[-1].data; me.materials[0] = low_material(tile); uv = me.uv_layers.new(name='UVMap').data
        for f in me.polygons:
            a = max(range(3), key=lambda i: abs(f.normal[i])); i, j = ((1, 2), (0, 2), (0, 1))[a]
            for l in f.loop_indices: c = me.vertices[me.loops[l].vertex_index].co; uv[l].uv = (c[i] * TILE_SCALE[tile], c[j] * TILE_SCALE[tile])
    return p
YO, OO = Vector((OFF['ring1'], 0, 0)), Vector((OFF['ring2'], 0, 0))
F = -Y                                         # optical axis
def yk(x, y, z): return YO + Vector((x, y, z))
def op(x, a, h): return OO + Vector((x, -a, h))      # a = distance along the optical axis from the pivot
def segs(r, err=.0028, lo=12): return max(lo, 4 * math.ceil(math.pi / math.acos(1 - err / max(r, .02)) / 4))
def turn(prof, mat, C=(0, 0, 0), A=Z, seg=None, a0=0, a1=360, ref=X, **k):
    """Lathe part from a closed (axial, radius) profile, angles in degrees."""
    n = seg or segs(max(r for _, r in prof)); full = a1 - a0 >= 360
    k.setdefault('bl', 0); k.setdefault('bh', .004)
    return part(bm_lathe(prof, A, C, n if full else max(2, round(n * (a1 - a0) / 360)), D2R(a0), D2R(a1) if not full else D2R(a0) + TAU, ref), mat, **k)
def ot(prof, mat, **k): return turn(prof, mat, OO, F, **k)       # about the optical axis; angle 0 = +x, 90 = up
def yt(prof, mat, **k): return turn(prof, mat, YO, Z, **k)       # about the azimuth axis, z relative to the pivot
def bt(prof, mat, **k): return turn(prof, mat, (0, 0, 0), Z, **k)
def band(t0, t1, r0, r1): return [(t0, r0), (t1, r0), (t1, r1), (t0, r1)]
def glow(prof, mat, C, A, a0=0, a1=360, seg=None, ref=X):
    n = seg or segs(max(r for _, r in prof), .005); full = a1 - a0 >= 360
    return emit(bm_lathe(prof, A, C, n if full else max(2, round(n * (a1 - a0) / 360)), D2R(a0), D2R(a1) if not full else D2R(a0) + TAU, ref), mat, group_of(Vector(C)))
def bar(c, N, U, length, width, mat=None, frame=True):
    """Status strip: a light bar in a dark bezel."""
    c = Vector(c); N, U, V = fr(N, U); g = group_of(c)
    emit(bm_box(c + N * .004, (length, width, .008), U, V), mat or STATUS, g)
    if frame: part(bm_prism(rrect(length + .05, width + .05, .014), U, V, -.004, .004, c), 'dark', bl=0, bh=.002)
def ringbolts(C, A, r, n, size=.014, a0=.5, proud=True, ref=None):
    A = Vector(A).normalized(); u = Vector(ref) if ref else perp(A); v = A.cross(u)
    for i in range(n):
        t = (i + a0) * TAU / n; p = Vector(C) + (u * math.cos(t) + v * math.sin(t)) * r
        cap(p, A, size, size * .8) if proud else bolt(p, A, size)
def finpack(c, U, V, N, w, length, h, n, t=.010, mat='gun', sink=.012):
    for i in range(n): part(bm_box(Vector(c) + Vector(U) * (-w / 2 + (i + .5) * w / n) + Vector(N) * (h - sink) / 2, (t, length, h + sink), U, V), mat, bl=0, bh=.0015)
def conduit(pts, r, mat='rubber', n=6, seg=10, ends=True, bands=()):
    """Cable through points with bolted glands at both ends and yellow marker sleeves."""
    Q = bez(pts, n); rod(Q, r, mat, seg)
    if ends:
        for a, b in ((Q[0], Q[1]), (Q[-1], Q[-2])):
            d = (b - a).normalized(); part(cyl(a, d, r * 1.6, -.015, .05, 12), 'steel', bl=0, bh=.003)
    for f in bands:
        i = max(1, min(len(Q) - 2, round(f * (len(Q) - 1)))); d = (Q[i + 1] - Q[i - 1]).normalized(); part(cyl(Q[i], d, r * 1.22, -.03, .03, 12), 'steel', bl=0, bh=.003)
def offset(P, d):
    """Closed convex outline moved inwards by d."""
    n, o = len(P), []
    s = 1 if sum(P[i][0] * P[(i + 1) % n][1] - P[(i + 1) % n][0] * P[i][1] for i in range(n)) > 0 else -1
    for i in range(n):
        a, b, c = P[i - 1], P[i], P[(i + 1) % n]; tx, ty = c[0] - a[0], c[1] - a[1]; L = math.hypot(tx, ty) or 1
        o.append((b[0] - ty / L * d * s, b[1] + tx / L * d * s))
    return o
def shell(outline, stations, place, i0, i1, t, mat='paint', shift=None, **k):
    """Armour plate of thickness t cut out of a lofted hull: outline(s) -> closed point list, points i0..i1 at the given stations; shift(j) skews the seam."""
    S = []
    for s in stations:
        P = outline(s); Q = offset(P, t); n = len(P); I = [i % n for i in range(i0, i1 + 1)]; m = len(I)
        w = [shift(j / (m - 1)) if shift else 0 for j in range(m)]
        S.append([place(*P[i], s + w[j]) for j, i in enumerate(I)] + [place(*Q[I[j]], s + w[j]) for j in reversed(range(m))])
    k.setdefault('bl', .004); k.setdefault('bh', .007)
    return part(loft(S), mat, **k)
def hull(outline, stations, place, mat, **k):
    k.setdefault('bl', 0); k.setdefault('bh', .004)
    return part(loft([[place(*p, s) for p in outline(s)] for s in stations]), mat, **k)
def lerpt(T, s):
    """Smooth interpolation in a table [(s, value)]."""
    if s <= T[0][0]: return T[0][1]
    for (a, x), (b, y) in zip(T, T[1:]):
        if s <= b: u = (s - a) / (b - a); return x + (y - x) * u
    return T[-1][1]

def console(cheek='paint', body='gun'):
    """Terminal access, frozen: same place, size and 35 degree screen as the released TX, so the TerminalRight dummy (2.438, .125, 1.66) stays valid. Needs a wall at x = 2.14."""
    o = Vector((2.14, 0, -1.805)); poly = [(-.02, -.06), (.20, -.06), (.30, .04), (.04, .41), (-.02, .41)]
    part(bm_prism(poly, X, Z, -.275, .275, o), body, bl=.004, bh=.008)
    for s in (-1, 1): part(bm_prism([(-.02, -.075), (.208, -.075), (.315, .036), (.048, .425), (-.02, .425)], X, Z, *sorted((s * .270, s * .305)), o), cheek, bl=.004, bh=.007)
    a, b = o + Vector((.30, 0, .04)), o + Vector((.04, 0, .41)); Hh = (b - a).normalized(); N = Y.cross(Hh).normalized(); c = (a + b) / 2 + Hh * .035
    part(bm_box(c + N * .006, (.46, .32, .024), Y, Hh), 'steel', bl=.003, bh=.005); part(bm_box(c + N * .012, (.42, .28, .018), Y, Hh), 'dark', bl=0, bh=.002)
    h = Vector((.20, .13)); S = c + N * .0225; bm = bmesh.new(); bm.faces.new([bm.verts.new(S + Y * u * h.x + Hh * v * h.y) for u, v in ((-1, -1), (1, -1), (1, 1), (-1, 1))]); emit(bm, SCREEN)
    TERMINAL_BOX.append([[2.17, -.236, -1.80], [2.47, .236, -1.35]])      # screen, bezel and keys: the part the player's cursor highlights
    for i in range(4): part(bm_box((a + b) / 2 - Hh * .175 + Y * (-.12 + i * .08) + N * .004, (.04, .02, .014), Y, Hh), 'yellow' if i == 3 else 'steel', bl=0, bh=.002)
# Native warning signs: outer edges on the 2048 px atlas (left, top, right, bottom)
SIGNS = dict(voltage=(256, 747, 563, 962), laser=(1615, 518, 1850, 726), moving=(1846, 779, 2008, 924), power=(315, 1477, 731, 1574), hot=(967, 517, 1205, 723))
SIGN_TRIS = {}      # the exporter takes the plates from <NAME>-signs.json: the bake packs every mesh into the baked atlas and would move their texture coordinates
def sticker(sign, w, at, rows=1, cols=1, lift=.0015):
    """Sign plate of width w: at(u, v) -> point and outward normal of the surface, u to the reader's right and v up, in metres from the middle of the sign.
    rows and cols bend it over a curved part; Triangles are cut to their shape: their neighbours on the atlas reach into the corners of the rectangle."""
    half = TRI if sign in ('laser', 'hot') else lambda f: 1; x0, y0, x1, y1 = SIGNS[sign]; h = w * (y1 - y0) / (x1 - x0); bm = bmesh.new(); uvl = bm.loops.layers.uv.new('UVMap'); G = []
    for i in range(rows + 1):
        f = i / rows; G.append([])
        for j in range(cols + 1):
            q = (j / cols - .5) * half(f); p, n = at(q * w, (f - .5) * h); n = Vector(n).normalized(); G[-1].append((bm.verts.new(Vector(p) + n * lift), n, ((x0 + (q + .5) * (x1 - x0)) / 2048, 1 - (y1 - f * (y1 - y0)) / 2048)))
    for a, b in zip(G, G[1:]):
        for j in range(cols):
            c = [a[j], a[j + 1], b[j + 1], b[j]]; face = bm.faces.new([v for v, _, _ in c])
            for l, (_, _, uv) in zip(face.loops, c): l[uvl].uv = uv
    bm.verts.ensure_lookup_table(); g = group_of(bm.verts[0].co); T = SIGN_TRIS.setdefault(g, [])
    for a, b in zip(G, G[1:]):
        for j in range(cols):
            for v, n, uv in (a[j], a[j + 1], b[j + 1], a[j], b[j + 1], b[j]): T += [round(x, 5) for x in (v.co.x - OFF[g], v.co.y, v.co.z, *n, *uv)]
    import json; json.dump(SIGN_TRIS, open(os.path.join(OUT, NAME + '-signs.json'), 'w'))
    if half is TRI and '--bake' in sys.argv: bm.free(); return      # the bake would print the plate's shadow into the paint, wider than the triangle one sees
    ob = emit(bm, DECAL, g); ob['boost'] = 1; return ob      # boost: kit_check.py knows it lies above its part on purpose
def cap(c, N, r, h, mat='steel'):
    """The kit's proud hex screw on a flat washer: inside a thick one the bake rays of the head's foot started in solid metal and found nothing."""
    extra(cyl(c, N, r * 1.45, -.002, .0015, 20), 'steel', .0005); extra(cyl(c, N, r, .0015, h, 6), mat, .0015)
LETTERS, _text = {}, text
def text(s, c, N, U, h, mat='mark', align='CENTER'):
    """Lettering as a cut-out plate (mod/labels.py), like the warning signs: goes to <NAME>-letters.json, not into the bake."""
    if not BAKE: return _text(s, c, N, U, h, mat, align)
    import json; sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), '..')); import labels; N, U, V = fr(N, U); c = Vector(c); g = group_of(c); (x0, y0, u0, v0), (x1, y1, u1, v1) = labels.plate(s); T = LETTERS.setdefault(g, [])
    for x, y, a, b in ((x0, y0, u0, v0), (x1, y0, u1, v0), (x1, y1, u1, v1), (x0, y0, u0, v0), (x1, y1, u1, v1), (x0, y1, u0, v1)): p = c + (U * x + V * y) * h + N * .0015; T += [round(q, 5) for q in (p.x - OFF[g], p.y, p.z, *N, a, b)]
    json.dump(LETTERS, open(os.path.join(OUT, NAME + '-letters.json'), 'w'))
def flat(c, N, U):
    c, (N, U, V) = Vector(c), fr(N, U); return lambda u, v: (c + U * u + V * v, N)
def drum(C, t, r, a):
    """Side of a body about the optical axis at angle t: the sign stands upright, its width along the axis."""
    s = 1 if math.cos(D2R(t)) > 0 else -1
    def at(u, v): q = D2R(t) + s * v / r; d = X * math.cos(q) + Z * math.sin(q); return C + F * (a - s * u) + d * r, d
    return at
def slope(t, r, z, dz):
    """Conical plinth at angle t, radius r and height z, rising dz per metre inwards: the sign is read from outside."""
    def at(u, v): q = D2R(t) + u / r; d = X * math.cos(q) + Y * math.sin(q); k = v / math.hypot(1, dz); return d * (r - k) + Z * (z + dz * k), d * dz + Z
    return at
TRI = lambda f: 1.12 - .87 * f      # width of a warning triangle at height f (0 bottom, 1 top), halfway into the gap to its neighbours
def antenna(foot, h=.62):
    f = Vector(foot); part(cyl(f, Z, .055, -.02, .10, 14), 'steel', bl=.002, bh=.004); part(cyl(f, Z, .034, .09, .20, 12), 'dark', bl=0, bh=.003)
    part(cyl(f, Z, .011, .19, h, 8), 'gun', bl=0, bh=0); part(cyl(f, Z, .022, h * .55, h * .55 + .08, 10), 'dark', bl=0, bh=.003); part(cyl(f, Z, .017, h - .01, h + .03, 10), 'yellow', bl=0, bh=.003)
def trunnion(s, x0, x1=1.27, r=.42, x2=1.445):
    """Elevation joint on the optics side; the part beyond |x| = 1.13 stays inside the approved r .5 joint boss."""
    A = X * s
    turn([(x0 - .14, 0), (x0 - .14, r + .05), (x0 + .04, r + .05), (x0 + .09, r), (x1, r), (x1, 0)], 'gun', OO, A, seg=40, ref=Y, bl=.004, bh=.006)
    turn([(x1 - .01, 0), (x1 - .01, r - .05), (x1 + .05, r - .05), (x1 + .065, r - .065), (x1 + .065, 0)], 'steel', OO, A, seg=40, ref=Y, bh=.004)
    ringbolts(OO + A * x1, A, r - .024, 12, .012)
    turn([(x1 + .05, 0), (x1 + .05, .15), (x2, .15), (x2, 0)], 'chrome', OO, A, seg=24, ref=Y, bh=.003)
def dome(a, r, sag, n=6): return [(a + sag * (1 - (k / n) ** 2), r * k / n) for k in range(n + 1)]
def ball(R0, R1, p0, p1, t0, t1, mat, C=None, A=F, ref=X, seg=None, **k):
    """Spherical plate between radii R0 and R1, polar angles p0..p1 from the axis A, sector t0..t1 (degrees)."""
    n = max(2, math.ceil((p1 - p0) / 7.5)); q = [D2R(p0 + (p1 - p0) * i / n) for i in range(n + 1)]
    prof = [(R1 * math.cos(x), R1 * math.sin(x)) for x in q] + [(R0 * math.cos(x), R0 * math.sin(x)) for x in reversed(q)]
    return turn(prof, mat, OO if C is None else C, A, seg=seg or segs(R1), a0=t0, a1=t1, ref=ref, **k)
def arcbar(fn, t0, t1, mat, C=None, U=X, V=Z, step=6, **k):
    """Bar bent round C in the plane U, V: fn(angle) -> inner radius, outer radius, half width, offset across the plane."""
    C = YO if C is None else C; U, V = Vector(U), Vector(V); W = U.cross(V); n = max(2, math.ceil(abs(t1 - t0) / step)); S = []
    for i in range(n + 1):
        t = t0 + (t1 - t0) * i / n; d = U * math.cos(D2R(t)) + V * math.sin(D2R(t)); r0, r1, w, o = (*fn(t), 0)[:4]
        S.append([C + d * r0 + W * (o - w), C + d * r1 + W * (o - w), C + d * r1 + W * (o + w), C + d * r0 + W * (o + w)])
    k.setdefault('bl', 0); k.setdefault('bh', .005)
    return part(loft(S), mat, **k)
def arcglow(r0, r1, t0, t1, off, th, mat=None, C=None, U=X, V=Z):
    C = YO if C is None else C; W = Vector(U).cross(Vector(V)); s = 1 if off > 0 else -1
    return glow(band(*sorted((off, off + s * th)), r0, r1), mat or STATUS, C, W, t0, t1, ref=Vector(U))
def swirl(R0, R1, p0, p1, t0, t1, twist, mat, **k):
    """Spherical petal whose long seams turn by twist degrees between the polar angles p0 and p1 of the optical axis."""
    n, m, S = max(3, math.ceil((p1 - p0) / 7)), max(2, math.ceil((t1 - t0) / 8)), []
    for i in range(n + 1):
        p = D2R(p0 + (p1 - p0) * i / n); q = twist * i / n; w = [D2R(t0 + (t1 - t0) * j / m + q) for j in range(m + 1)]
        at = lambda R, t: OO + F * R * math.cos(p) + (X * math.cos(t) + Z * math.sin(t)) * R * math.sin(p)
        S.append([at(R1, t) for t in w] + [at(R0, t) for t in reversed(w)])
    k.setdefault('bl', .003); k.setdefault('bh', .007); return part(loft(S), mat, **k)
def facet(fn, k, stations, t, m, mat='paint', place=None, **kw):
    """Flat armour plate on side k of a faceted hull. fn(s) -> outline corners; m = seam margin at the corners, t = thickness."""
    S = []
    for s in stations:
        P = fn(s); a, b = Vector(P[k]), Vector(P[(k + 1) % len(P)]); e = (b - a).normalized(); n = Vector((e.y, -e.x)); a, b = a + e * m, b - e * m
        S.append([place(*q, s) for q in (a, b, b - n * t, a - n * t)])
    kw.setdefault('bl', .004); kw.setdefault('bh', .008); return part(loft(S), mat, **kw)
def facet_frame(fn, k, s0, s1, place, u=.5, v=.5):
    """Centre, outward normal, direction along the station axis, width and length of a facet between two stations."""
    P, Q = fn(s0), fn(s1); n = len(P); a, b, c, d = place(*P[k], s0), place(*P[(k + 1) % n], s0), place(*Q[(k + 1) % n], s1), place(*Q[k], s1)
    L = ((c + d) - (a + b)).normalized(); W = (b - a).normalized(); N = L.cross(W).normalized(); C = (a * (1 - u) + b * u) * (1 - v) + (d * (1 - u) + c * u) * v
    mid = (a + b + c + d) / 4
    return C, N, L, W, (b - a).length, ((c + d) - (a + b)).length / 2
def oct8(hw, hh, c): return [(hw, -hh + c), (hw, hh - c), (hw - c, hh), (-hw + c, hh), (-hw, hh - c), (-hw, -hh + c), (-hw + c, -hh), (hw - c, -hh)]
def smooth(x, a, b): u = max(0, min(1, (x - a) / (b - a))); return u * u * (3 - 2 * u)

# ---------------------------------------------------------------- frozen envelopes and swept clearance, measured on the game mesh
TXSWEEP = [(-2.301, -1.700, 1.365, -1.099, 1.402), (-1.700, -.649, 1.400, -1.120, 1.530), (-.650, .450, 1.400, -1.142, 1.495), (.450, 1.450, 1.163, -1.158, 1.158), (1.450, 2.490, 1.120, -1.120, 1.120)]
def finish(glass=()):
    """Checks the frozen envelopes, turns the bake classes into viewable PBR materials with the same procedural wear the bake would record, and saves."""
    bad = {}
    for o in LOWS + EMITS:
        if o['grp'] != 'ring2': continue
        for v in o.data.vertices:
            x, a, h = v.co.x - OO.x, -v.co.y, v.co.z
            if abs(x) > 1.13 and math.hypot(a, h) <= .5: continue
            e = min((max(abs(x) - w, lo - h, h - hi) for a0, a1, w, lo, hi in TXSWEEP if a0 - 1e-4 <= a <= a1 + 1e-4), default=9)
            if e > 1e-4: bad[o['site']] = max(bad.get(o['site'], 0), e)
    print('ENVELOPE optics', 'inside TxSweep' if not bad else {f'line {k}': f'{v * 1000:.0f} mm out' for k, v in bad.items()})
    if bad and '--force' not in ARGV: sys.exit(5)
    if not BAKE:
        for o in HIGHS:      # the wear mask must not mistake the facets of a curved plate for edges (kit_bake.py marks them itself before a bake)
            me = o.data; bm = bmesh.new(); bm.from_mesh(me); bm.faces.ensure_lookup_table()
            c = [any(len(e.link_faces) == 2 and .012 < e.calc_face_angle(0) < .56 for e in f.edges) for f in bm.faces]; bm.free()
            if any(c): (me.attributes.get('curved') or me.attributes.new('curved', 'FLOAT', 'FACE')).data.foreach_set('value', [float(x) for x in c])
        tint = (1, 1, 1, 1)
        for k in MATS:
            m = HMAT[k]; nt = m.node_tree; s = BAKE_SOCKETS[m.name]; out = next(n for n in nt.nodes if n.type == 'OUTPUT_MATERIAL'); b = nt.nodes.new('ShaderNodeBsdfPrincipled')
            c = nt.nodes.new('ShaderNodeRGB'); c.label = c.name = 'PLAYER_COLOUR'; c.outputs[0].default_value = tint
            mx = nt.nodes.new('ShaderNodeMix'); mx.data_type = 'RGBA'; mx.blend_type = 'MULTIPLY'; nt.links.new(s['mask'], mx.inputs['Factor']); nt.links.new(s['albedo'], mx.inputs[6]); nt.links.new(c.outputs[0], mx.inputs[7])
            nt.links.new(mx.outputs[2], b.inputs['Base Color']); nt.links.new(s['metal'], b.inputs['Metallic']); nt.links.new(s['rough'], b.inputs['Roughness']); nt.links.new(b.outputs[0], out.inputs[0])
            if 'pbr' in m: del m['pbr']
        for n, (c, k) in EMISSIVE.items():
            m = low_material(n); m.use_nodes = True; nt = m.node_tree; nt.nodes.clear(); out = nt.nodes.new('ShaderNodeOutputMaterial'); b = nt.nodes.new('ShaderNodeBsdfPrincipled'); lin = [(v / 255) ** 2.2 for v in c]
            b.inputs['Base Color'].default_value = (.02, .025, .03, 1); b.inputs['Roughness'].default_value = .25; b.inputs['Emission Color'].default_value = (*lin, 1); b.inputs['Emission Strength'].default_value = k; nt.links.new(b.outputs[0], out.inputs[0])
    build(rings={'ring1': dict(axis=(0, 0, 1), pivot=PIVOT), 'ring2': dict(axis=(1, 0, 0), pivot=PIVOT, parent='ring1')}, faces='z', glass=list(glass))
