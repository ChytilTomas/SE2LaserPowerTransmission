# Frame of the RX model: frozen numbers of the released receiver, base pieces, envelope check. Executed by rx_collector.py after NAME is set.
# Uses the shape helpers and materials of the approved TX (mod/gimbal/kit_tx.py, read only) so that both blocks speak the same language.
# Author space: metres, z up, centre of the 5 x 5 x 2.5 m cell at the origin. base = static, ring1 = yoke (azimuth), ring2 = optics (elevation about x), both built about the pivot.
# The optics look along -y at elevation 0. The game's rest pose (74.5 degrees) and forward sign are applied by export_rx.py, not here.
import os
_src = open(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'gimbal', 'kit_tx.py'), encoding='utf-8').read()
for _a, _b in (('(5.0, 5.0, 5.0), 1, 2048, 12', '(5.0, 5.0, 2.5), 1, 2048, 12'),
               ("FLIPS = {'ring1': [(1, -1, 1)]}", "FLIPS = globals().get('FLIPS', {})"),
               ('(0, 0, 2.70), 1.964', '(0, 0, 3.95), .058'),                                             # Game/OpticalTracking.cs: Rx pivot and CentreOffset
               ('Vector((2.14, 0, -1.805)); poly', 'Vector((1.91, 0, -.805)); poly'),                     # keeps the TerminalRight dummy at (2.208, .125, .66)
               ('[[2.17, -.236, -1.80], [2.47, .236, -1.35]]', '[[1.94, -.236, -.80], [2.24, .236, -.35]]'),
               ("'inside TxSweep' if not bad", "'see SWEEP' if not bad")):
    assert _src.count(_a) == 1, _a; _src = _src.replace(_a, _b)
POLISHED = {'gold', 'goldk'}      # no grain on the collector
EXTRA_MATS = dict(absorb=((.016, .015, .016), 0, .72, 0, False), gold=((.90, .56, .17), 1, .23, 0, False), goldk=((.60, .36, .11), 1, .34, 0, False))
exec(compile(_src, 'kit_tx.py', 'exec'))
TONE.update(gold=.10); TXSWEEP = [(-9, 9, 9, -9, 9)]; S2 = (-1, 1); IMPACT = LENS_A; COL = {'base': [], 'ring1': [], 'ring2': []}
polar3 = lambda p, t: F * math.cos(D2R(p)) + (X * math.cos(D2R(t)) + Z * math.sin(D2R(t))) * math.sin(D2R(p))
rdir = lambda t: X * math.cos(D2R(t)) + Z * math.sin(D2R(t))
def plate(f, r0, r1, t, n=4, off=0):
    """Closed (axial, radius) profile of a dish shell with front surface f(r) + off and thickness t."""
    R = [r0 + (r1 - r0) * i / n for i in range(n + 1)]; return [(f(r) + off, r) for r in R] + [(f(r) + off - t, r) for r in reversed(R)]
def ringsegs(prof, n, gap, mat, seg=72, a0=0, **k):
    """n equal pieces of a lathe about the optical axis, gap in metres at the middle radius."""
    rm = sum(r for _, r in prof) / len(prof); g = math.degrees(gap / rm) / 2
    for i in range(n): ot(prof, mat, a0=a0 + 360 / n * i + g, a1=a0 + 360 / n * (i + 1) - g, seg=max(seg, n * 2), **k)
def rib(poly, t, w, mat='gun', **k): k.setdefault('bl', 0); k.setdefault('bh', .004); return part(bm_prism(poly, F, rdir(t), -w / 2, w / 2, OO), mat, **k)      # radial rib, poly = (axial, radius)
def J(s, p, m, **k): return turn(p, m, YO, X * s, ref=Y, **k)      # about the elevation axis, yoke side
def T_(s, p, m, **k): return turn(p, m, OO, X * s, ref=Y, **k)     # the same, optics side
def absorber(r=.34):
    """Central target. Its face is the frozen impact point: .058 m in front of the pivot, square to the beam, nothing in front of it."""
    ot([(IMPACT - .06, 0), (IMPACT - .06, r)] + [(IMPACT - (.012 if i % 2 else 0), r - .02 - i * (r - .10) / 8) for i in range(9)] + [(IMPACT, 0)], 'absorb', seg=48, bh=0)
    ot([(IMPACT - .06, r - .005), (IMPACT - .06, r + .05), (IMPACT + .03, r + .05), (IMPACT + .04, r + .04), (IMPACT + .04, r + .012), (IMPACT + .01, r - .005)], 'chrome', seg=48, bh=.002)
    ringbolts(op(0, IMPACT + .04, 0), F, r + .027, 12, .006)

# ---------------------------------------------------------------- base pieces, z in the block frame (-1.25 mounting face, +1.25 top of the cell)
GORE = [(-1.16, 2.33), (-1.02, 2.31), (-.94, 2.22), (-.86, 2.05), (-.80, 1.80), (-.76, 1.50)]
def gore_r(z): return lerpt(GORE, z)
def plinth(n=8, mat='paint'):
    bt([(-1.25, 0), (-1.25, 2.42), (-1.17, 2.42), (-1.15, 2.40), (-1.15, 0)], 'gun', seg=72, bh=.005)
    bt([(z - .012, r - .045) for z, r in GORE] + [(-.772, .6), (-1.16, .6)], 'dark', seg=64 if n == 8 else 72, bh=0, tile='PaintedMetalDarker')      # a vertex under every seam
    w = 360 / n
    for i in range(n):
        bt(GORE + [(z, r - .06) for z, r in reversed(GORE)], mat, a0=w * i - w / 2 + 1.1, a1=w * i + w / 2 - 1.1, seg=72, bl=.004, bh=.008)
        for q in (-w * .41, w * .41): t = D2R(w * i + q); d = Vector((math.cos(t), math.sin(t), 0)); cap(d * 2.366 - Z * 1.15, Z, .024, .020); bolt(d * 2.12 - Z * .885, (d * .45 + Z * .89).normalized(), .013)
    for i in range(4): glow(band(-1.092, -1.067, 2.312, 2.328), STATUS, (0, 0, 0), Z, 90 * i + 38, 90 * i + 52, 72)
    for t in (33.11, 213.11): sticker('power', .23, slope(t, 1.925, -.83, .24), cols=2, lift=.002)      # beside a cable gland, bent on a facet edge
    COL['base'] += [dict(kind='cylinder', r=2.42, z=(-1.25, -1.0)), dict(kind='cylinder', r=2.16, z=(-1.0, -.80))]
def pod(s, top=-.02, x0=1.0, wy=.50):
    """Service pod grown out of the plinth; +x is the wall of the terminal console."""
    sc_ = lambda x, wy, z0, z1, r: [(s * x, y, (z0 + z1) / 2 + z) for y, z in rsq(wy, (z1 - z0) / 2, r, 8)]
    p = part(loft([sc_(x0, wy, -.84, top, .16), sc_(1.74, wy, -.90, top, .16), sc_(1.91, wy - .06, -.90, top - .06, .14)]), 'paint', bl=.004, bh=.008)
    part(bm_prism(rrect(.46, 1.24 * wy, .08), X, Y, top - .015, top + .025, (s * 1.44, 0, 0)), 'gun', bl=.004, bh=.006); hexgrid((s * 1.44, 0, top + .025), Z, Y, wy, .34, 2, 2, .013)
    for y in S2: louvre(p, (s * 1.45, y * wy, -.42), Y * y, X, .38, .30, 6, .028)
    for y in S2: conduit([(s * 1.20, y * (wy - .02), top - .16), (s * 1.17, y * (wy + .12), top - .22), (s * 1.14, y * (wy + .24), -.42), (s * 1.15, y * (wy + .30), -.70)], .030, n=5, seg=8)
    if s < 0: groove_rect(p, (-1.91, 0, -.49), -X, Y, .58, .52, .008, .006); bolts4((-1.91, 0, -.49), -X, Y, .70, .62, .03, .011); text('LINK POWER', (-1.91, 0, -.37), -X, -Y, .06); bar((-1.91, 0, -.57), -X, Y, .30, .024); sticker('voltage', .165, flat((-1.91, 0, -.675), -X, -Y)); antenna((-1.28, 0, top + .025), .60)
    else: bar((1.91, 0, -.20), X, Y, .24, .018); console()
def crown(r=1.06, z=.45):
    """Fixed half of the azimuth bearing, .02 m under the turntable as on the TX."""
    bt([(z - .01, r - .44), (z - .01, r), (z + .04, r - .02), (z + .10, r - .02), (z + .10, r - .44)], 'gun', seg=56, bl=.003, bh=.005); ringbolts((0, 0, z + .10), Z, r - .075, 24, .013)
    bt([(z + .09, .60), (z + .09, r - .16), (z + .20, r - .16), (z + .215, r - .175), (z + .215, .60)], 'steel', seg=56, bh=.004)
def turntable(top=-2.92, r=1.0):
    yt([(-3.265, .60), (-3.265, .84), (-3.23, .87), (-3.19, .87), (-3.19, .60)], 'steel', bh=.004)
    yt([(-3.20, .55), (-3.20, .80), (-3.05, .80), (-3.05, .55)], 'gun', seg=48)
    for i in range(4): glow(band(-3.135, -3.110, .795, .806), STATUS, YO, Z, 90 * i + 25, 90 * i + 65, 48)
    yt([(-3.06, .40), (-3.06, r - .03), (-3.03, r), (top - .04, r), (top, r - .05), (top, .40)], 'paintdk', seg=56, bl=.004, bh=.008)
    yt([(top - .10, 0), (top - .10, .44), (top - .018, .44), (top - .018, 0)], 'gun', seg=40, bh=.004)
    for i in range(16): t = TAU * (i + .5) / 16; d = Vector((math.cos(t), math.sin(t), 0)); bolt(YO + d * r - Z * (3.045 - (top + 3.0) / 2), d, .012)
    COL['ring1'].append(dict(kind='cylinder', r=r, z=(-3.265, top)))
def zcyl(g, r, z0, z1): COL[g].append(dict(kind='cylinder', r=r, z=(z0, z1)))
def fcyl(r, a0, a1): COL['ring2'].append(dict(kind='cylinder', r=r, z=(-a1, -a0), axis='y'))      # about the optical axis
def xcyl(g, r, x0, x1): COL[g].append(dict(kind='cylinder', r=r, z=(x0, x1), axis='x'))
def box(g, lo, hi, turn=0, axis='y', at=(0, 0, 0)): COL[g].append(dict(kind='box', lo=lo, hi=hi, turn=turn, axis=axis, at=at))      # turned by degrees about axis through at
def sector(t0, t1, r0, r1, hy):
    """Collider for one stretch of an arm bent round the pivot in the x-z plane."""
    m, w = (t0 + t1) / 2, 2 * r1 * math.sin(D2R((t1 - t0) / 2)); box('ring1', (r0, -hy, -w / 2), (r1, hy, w / 2), -m)

# ---------------------------------------------------------------- frozen swept envelope of the released RX (radius about the azimuth axis, height above the pivot), measured on its exported meshes
def allowed(h): return 2.91 if h <= .5 else math.sqrt(max(0, 2.605 ** 2 - h * h))
def done():
    import json
    bad = {}
    for o in LOWS + EMITS:
        if o['grp'] == 'base': continue
        for v in o.data.vertices:
            p = v.co - (OO if o['grp'] == 'ring2' else YO)
            e = p.length - 2.605 if o['grp'] == 'ring2' else math.hypot(p.x, p.y) - allowed(p.z)      # the optics turn about both axes: a sphere
            if o['grp'] == 'ring2' and math.hypot(p.y, p.z) < .5: e = math.hypot(p.x, p.y) - 2.91
            if e > 1e-3: bad[o['site']] = max(bad.get(o['site'], 0), e)
    print('SWEEP', 'inside the released receiver' if not bad else {f'line {k}': f'{v * 1000:.0f} mm out' for k, v in bad.items()})
    json.dump(COL, open(os.path.join(OUT, 'colliders.json'), 'w'), indent=1); print('COLLIDERS', {k: len(v) for k, v in COL.items()}); finish([])
