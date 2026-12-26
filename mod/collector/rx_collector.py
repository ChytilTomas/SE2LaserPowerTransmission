# Wireless Power Receiver, "Orbital Collector": a wide, shallow dish of 60 gold segments hangs in one slender C that mirrors the C-arm of the TX.
# This file is the source of the game model; export_rx.py turns its bake into the RX assets.
#   bash mod/collector/run.sh [-- --bake [--cageonly | --uvonly | --tally | --conn]]
import os
NAME = 'LaserPowerRX'; FLIPS = {'ring1': [(1, -1, 1)]}
exec(compile(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'kit_rx.py'), encoding='utf-8').read(), 'kit_rx.py', 'exec'))
LIT_TOL.update(ring1=.12, ring2=.12)      # after kit_tx.py: mirrored halves share texels only where they are shaded alike, as the drive and the cables stand on one side only
D = lambda r: -.03 + .125 * r * r      # dish surface, focal length 2 m: .52 m deep at 4.1 m across

# ================================================================ optics
ot(plate(D, .44, 2.04, .05, 8, -.030), 'dark', seg=72, bh=0, tile='PaintedMetalDarker')
for r0, r1, n in ((.475, .945, 12), (.965, 1.475, 24), (1.495, 1.998, 24)): ringsegs(plate(D, r0, r1, .024, 3), n, .014, 'gold', a0=7.5, bh=.003)
for r, n in ((.955, 12), (1.485, 24)):
    for i in range(n): t = 360 / n * i + 7.5; part(cyl(op(0, D(r), 0) + rdir(t) * r, F, .017, -.03, .008, 8), 'steel', bl=0, bh=.002)
# rim: dark carrier, twelve painted shoes, bolted seam clamps, status arcs
ot(band(.36, .55, 2.02, 2.105), 'gun', seg=72, bh=.004)
ot([(.43, 2.004), (.43, 2.034), (.545, 2.034), (.545, 2.018), (.49, 2.004)], 'steel', seg=72, bh=.003)
ringsegs([(.37, 2.08), (.37, 2.115), (.405, 2.145), (.535, 2.145), (.57, 2.115), (.57, 2.045), (.535, 2.045), (.535, 2.08)], 12, .05, 'paint', bl=.003, bh=.006, a0=15)
for i in range(12):
    t = 30 * i + 15; d = rdir(t); part(bm_box(op(0, .475, 0) + d * 2.09, (.034, .085, .16), F.cross(d), d), 'gun', bl=0, bh=.004); cap(op(0, .555, 0) + d * 2.09, F, .011, .008)
for i in range(4): glow(band(.458, .483, 2.140, 2.151), STATUS, OO, F, 90 * i + 34, 90 * i + 56, 72)
for t in (29, 149): sticker('laser', .11, drum(OO, t, 2.145, .470), rows=2, lift=.002)
# back: twelve painted gores between ribs, carrier ring, six braces, finned converter
ringsegs(plate(D, .99, 1.95, .035, 4, -.13), 12, .07, 'paint', bl=.003, bh=.006, a0=0)
for i in range(12): rib([(D(.60) - .07, .60), (D(1.3) - .07, 1.3), (D(2.05) - .06, 2.05), (D(2.05) - .13, 2.05), (D(1.3) - .22, 1.3), (-.26, .60)], 30 * i, .045)
ot([(-.30, 1.17), (-.30, 1.37), (-.27, 1.40), (-.02, 1.40), (-.02, 1.17)], 'paintdk', seg=60, bl=.004, bh=.008)
ot([(-.325, 1.21), (-.325, 1.33), (-.29, 1.33), (-.29, 1.21)], 'steel', seg=60, bh=.004); ringbolts(op(0, -.325, 0), -F, 1.27, 24, .013, a0=0)      # the two hoses pass between them
for i in range(6): t = 60 * i + 30; part(bm_prism(rrect(.12, .16, .03), F, F.cross(rdir(t)), .55, 1.20, op(0, -.20, 0)), 'gun', bl=.003, bh=.005)
ot([(-.60, 0), (-.60, .60), (-.04, .60), (-.04, 0)], 'gun', seg=48)
for k in range(6): a = -.16 - .062 * k; ot(band(a - .010, a + .010, .56, .74 - .012 * k), 'gun', seg=48, bh=.002)
ot([(-.70, 0), (-.70, .44), (-.675, .47), (-.59, .56), (-.56, .56), (-.56, 0)], 'paint', seg=48, bl=.004, bh=.007); ringbolts(op(0, -.70, 0), -F, .40, 12, .012)
ot([(-.75, 0), (-.75, .19), (-.735, .205), (-.69, .205), (-.69, 0)], 'steel', seg=36, bh=.003); text('CONVERTER', op(0, -.70, .29), -F, -X, .055); sticker('hot', .115, flat(op(0, -.70, -.315), -F, -X))
for i in range(3): glow(band(.694, .712, .235, .249), STATUS, OO, -F, 120 * i + 15, 120 * i + 105, 40)
# core: gold throat, absorber
ot([(-.06, .36), (.02, .395), (.055, .455), (.055, .475), (-.06, .475)], 'goldk', seg=48, bh=.002); absorber(.34)
glow(band(.030, .064, .478, .4705), STATUS, OO, F, seg=48)
# trunnion beams behind the dish, on the elevation axis
for s in S2:
    q = lambda x, ca, wa, wh, r: [op(s * x, ca + u, v) for u, v in rsq(wa, wh, r, 5)]      # 5 per corner: facets under 12 mm get edge wear, eight printed stripes
    part(loft([q(1.34, -.15, .125, .30, .05), q(1.66, -.07, .15, .25, .07), q(1.99, -.01, .16, .155, .12)]), 'paintdk', bl=.004, bh=.008)
    for v in S2: bolt(op(s * 1.55, -.235, v * .14), -F, .014)
    T_(s, [(1.97, 0), (1.97, .205), (2.13, .205), (2.145, .19), (2.145, 0)], 'steel', seg=36, bh=.004); T_(s, [(2.13, 0), (2.13, .13), (2.46, .13), (2.46, 0)], 'chrome', seg=24, bh=.003)
    conduit([op(s * .55, -.40, -.18), op(s * .80, -.46, -.20), op(s * 1.12, -.42, -.18), op(s * 1.42, -.26, -.15)], .028, n=5, seg=8)

# ================================================================ yoke: turntable, saddle, slender C from the light left bearing round to the free horn on the right
turntable()
TA, TB, R0 = -188, 54, 2.30
bump = lambda t: smooth(t, -190, -112) * (1 - smooth(t, -68, 50))
thick = lambda t: .135 + .195 * bump(t); half = lambda t: .125 + .125 * bump(t); Ro = lambda t: R0 + thick(t)
arcbar(lambda t: (R0 + .03, Ro(t) - .03, half(t) - .045), TA + .4, TB - .4, 'gun', bh=.004, step=5)
arcbar(lambda t: (R0, R0 + .036, half(t) - .015), TA, TB, 'steel', bh=.004, step=5)
for a, b in ((TA, -172), (-171.4, -146), (-145.4, -117), (-63, -34.6), (-34, -9), (-8.4, 20), (20.6, TB)): arcbar(lambda t: (Ro(t) - .045, Ro(t), half(t)), a, b, 'paint', bl=.004, bh=.008, step=5)
arcbar(lambda t: (Ro(t) - .045, Ro(t) - .012, half(t) - .012), -117.4, -62.6, 'steel', bh=.004, step=5)
for t in (-168, -161, -154, -138, -131, -124, -56, -49, -42, -27, -20, 27, 34, 41, 48): arcbar(lambda q: (R0 + .034, Ro(q) - .034, half(q) - .022), t - .5, t + .5, 'gun', step=2, bh=.003)
for s in S2:
    for a, b in ((-158, -146), (-37, -25), (28, 46)): arcglow(R0 + .058, R0 + .072, a, b, s * (half((a + b) / 2) - .046), .006)
part(bm_box(YO + rdir(TB) * (R0 + thick(TB) / 2), (.045, 2 * half(TB) + .03, thick(TB) + .03), Vector((-math.sin(D2R(TB)), 0, math.cos(D2R(TB)))), Y), 'gun', bl=.004, bh=.007)
part(bm_box(YO + rdir(TA) * (R0 + thick(TA) / 2), (.045, 2 * half(TA) + .03, thick(TA) + .03), Vector((-math.sin(D2R(TA)), 0, math.cos(D2R(TA)))), Y), 'gun', bl=.004, bh=.007)
# saddle: cheeks and rollers hold the C low on the turntable
for s in S2:
    P_ = [(2.255 * math.cos(D2R(t)), 2.255 * math.sin(D2R(t))) for t in range(-113, -66, 5)] + [(1.02, -2.32), (.98, -2.50), (.70, -2.84), (-.70, -2.84), (-.98, -2.50), (-1.02, -2.32)]
    part(bm_prism(P_, X, Z, *sorted((-s * .275, -s * .335)), YO), 'paintdk', bl=.005, bh=.009)
    for t in (-109, -97, -83, -71):
        for r, rr in ((2.36, .040), (Ro(t) + .030, .050)):
            c = YO + rdir(t) * r; part(cyl(c + Y * s * .335, Y * s, rr + .020, 0, .022, 18), 'steel', bl=0, bh=.004); part(cyl(c + Y * s * .355, Y * s, rr * .62, 0, .016, 6), 'gun', bl=0, bh=.003)
    text('C-ARM CARRIAGE', YO + Vector((0, s * .335, -2.50)), Y * s, -X * s if s > 0 else X, .055, 'marklt'); bar(YO + Vector((0, s * .335, -2.755)), Y * s, X, .30, .020); sticker('moving', .115, flat(YO + Vector((0, s * .335, -2.362)), Y * s, -X * s))
for t in (-109, -97, -83, -71): part(cyl(YO + rdir(t) * (Ro(t) + .030), Y, .048, -.29, .29, 14), 'chrome', bl=0, bh=0)
part(bm_box(yk(0, 0, -2.84), (1.36, .58, .20)), 'gun', bl=.004, bh=.007)
part(bm_prism(rrect(.50, .26, .06), X, Z, -.60, -.33, yk(0, 0, -2.72)), 'gun', bl=.004, bh=.007); finpack(yk(0, .60, -2.72), X, Z, Y, .42, .20, .05, 9, .012)
for s in S2: conduit([yk(s * .55, .50, -2.93), yk(s * .72, .56, -2.74), yk(s * 1.02, .44, -2.50), yk(s * 1.30, .24, -2.24), yk(s * 1.42, .16, -2.12)], .028, n=5, seg=8, bands=(.4, .75))
# bearings: large driven one on the right, light one on the left
J(1, [(2.215, .15), (2.215, .36), (2.245, .39), (2.545, .39), (2.575, .36), (2.575, .15)], 'paint', seg=48, bl=.004, bh=.008)
J(1, [(2.565, 0), (2.565, .325), (2.605, .325), (2.615, .315), (2.615, 0)], 'gun', seg=44, bh=.004); ringbolts(yk(2.615, 0, 0), X, .285, 16, .012)
J(1, [(2.61, .16), (2.61, .245), (2.645, .245), (2.655, .235), (2.655, .16)], 'steel', seg=40, bh=.003); J(1, [(2.61, 0), (2.61, .165), (2.70, .165), (2.72, .145), (2.72, 0)], 'paint', seg=32, bl=.004, bh=.006); ringbolts(yk(2.72, 0, 0), X, .115, 6, .011); J(1, [(2.715, 0), (2.715, .055), (2.74, .045), (2.74, 0)], 'chrome', seg=20, bh=.003)
for i in range(3): glow(band(2.642, 2.659, .192, .206), STATUS, YO, X, 120 * i + 15, 120 * i + 105, 40, Y)
J(-1, [(2.215, .15), (2.215, .27), (2.24, .295), (2.45, .295), (2.475, .27), (2.475, .15)], 'paint', seg=40, bl=.004, bh=.007)
J(-1, [(2.47, 0), (2.47, .235), (2.505, .235), (2.52, .22), (2.52, 0)], 'gun', seg=36, bh=.004); ringbolts(yk(-2.52, 0, 0), -X, .195, 10, .011)
J(-1, [(2.515, 0), (2.515, .13), (2.565, .13), (2.58, .115), (2.58, 0)], 'chrome', seg=28, bh=.004); glow(band(2.508, 2.5225, .148, .160), STATUS, YO, -X, 0, 360, 32, Y)

# ================================================================ base: the calm round plinth of the TX, with gold bus bars in the cooling gallery
plinth()
bt(band(-.78, .27, .70, 1.10), 'gun', seg=56)
for k in range(11): z = -.64 + .075 * k; bt(band(z - .012, z + .012, 1.06, 1.24), 'gun', seg=60, bh=.003)
bt([(-.78, 1.05), (-.78, 1.40), (-.75, 1.43), (-.715, 1.43), (-.70, 1.40), (-.70, 1.05)], 'steel', seg=60, bh=.004); ringbolts((0, 0, -.70), Z, 1.35, 24, .014)
for i in range(8):
    t = D2R(45 * i + 22.5); d = Vector((math.cos(t), math.sin(t), 0)); U = Z.cross(d); part(bm_box(d * 1.20 - Z * .235, (.15, .11, .96), d, U), 'paint', bl=.005, bh=.008); bolt(d * 1.275 + Z * .15, d, .013); bolt(d * 1.275 - Z * .60, d, .013)
    for k in S2: part(bm_box(d * 1.205 + U * k * .115 - Z * .235, (.12, .045, .96), d, U), 'gold', bl=0, bh=.004)
bt([(.21, .72), (.21, 1.28), (.25, 1.32), (.34, 1.32), (.42, 1.24), (.46, 1.10), (.46, .72)], 'paintdk', seg=60, bl=.005, bh=.009)
for i in range(4): glow(band(.283, .308, 1.314, 1.326), STATUS, (0, 0, 0), Z, 90 * i + 30, 90 * i + 60, 60)
crown()
for s in S2: pod(s)

# ================================================================ far model
def far_base():
    """LOD3: closed solids that keep the outline of every group; each face takes the colour of the nearest baked surface."""
    dish = [(IMPACT, 0), (IMPACT, .34), (.02, .46), (D(1.2), 1.2), (D(1.98), 1.98), (.57, 2.10), (.38, 2.14), (-.02, 1.42), (-.31, 1.38), (-.31, .62), (-.70, .52), (-.74, 0)]
    arc = lambda r1, hw, t0, t1, n: bm_lathe(band(-hw, hw, R0, r1), -Y, YO, n, D2R(t0), D2R(t1), X)
    return [bm_lathe([(-1.25, 0), (-1.25, 2.42), (-1.02, 2.31), (-.80, 1.80), (-.74, 1.42), (-.70, 1.24), (.20, 1.24), (.30, 1.32), (.46, 1.08), (.665, .90), (.665, 0)], Z, (0, 0, 0), 18)] + \
        [bm_box((s * 1.46, 0, -.44), (.90, .98, .84)) for s in S2] + [bm_box((2.06, 0, -.61), (.26, .56, .34))] + \
        [bm_lathe([(-3.265, 0), (-3.265, .85), (-3.04, 1.0), (-2.92, .97), (-2.92, 0)], Z, YO, 16), bm_box(yk(0, .06, -2.58), (1.80, .74, .62))] + \
        [arc(R0 + .20, .18, TA, -118, 6), arc(R0 + .32, .25, -118, -62, 5), arc(R0 + .25, .20, -62, 5, 6), arc(R0 + .15, .13, 5, TB, 4)] + \
        [bm_lathe([(2.215, 0), (2.215, .38), (2.60, .38), (2.72, .16), (2.72, 0)], X, YO, 12), bm_lathe([(2.215, 0), (2.215, .29), (2.50, .29), (2.575, .13), (2.575, 0)], -X, YO, 10)] + \
        [bm_lathe(dish, F, OO, 18)] + [bm_box(op(s * 1.82, -.06, 0), (.92, .28, .42)) for s in S2]

# ================================================================ colliders
zcyl('base', 1.32, -.82, .46); zcyl('base', 1.04, .40, .665); box('base', (-1.91, -.50, -.88), (1.91, .50, 0)); box('base', (1.90, -.305, -.88), (2.22, .305, -.38))
box('ring1', (-.98, -.36, -2.92), (.98, .48, -2.27)); [sector(a, b, r0, r, h) for a, b, r0, r, h in ((-189, -153, 2.23, 2.52, .29), (-153, -110, 2.23, 2.52, .24), (-70, -20, 2.23, 2.50, .24), (-9.5, 9.5, 2.22, 2.72, .39), (10, 54, 2.23, 2.41, .16))]
fcyl(2.15, .12, .43); fcyl(1.42, -.30, .15); fcyl(.70, -.72, -.27); xcyl('ring2', .21, -2.14, 2.14)
done()
