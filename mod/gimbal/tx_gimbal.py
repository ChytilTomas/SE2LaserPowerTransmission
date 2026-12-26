# Wireless Power Transmitter, "Orbital Gimbal". A 2.2 m optical sphere hangs in one crescent-shaped C-arm that rides in a roller carriage, like a hospital C-arm. The C opens
# to the top right, so nothing crosses the beam plane at any elevation. This file is the source of the game model; export_tx.py turns its bake into the TX assets.
#   blender -b --factory-startup --python-exit-code 1 --python mod/gimbal/tx_gimbal.py [-- --bake [--cageonly | --uvonly | --tally]]
import os
NAME = 'LaserPowerTX'
exec(compile(open(os.path.join(os.path.dirname(os.path.abspath(__file__)), 'kit_tx.py'), encoding='utf-8').read(), 'kit_tx.py', 'exec'))
S2 = (-1, 1)
polar3 = lambda p, t: F * math.cos(D2R(p)) + (X * math.cos(D2R(t)) + Z * math.sin(D2R(t))) * math.sin(D2R(p))

# ================================================================ optics: sphere, objective, heat exchanger
ot([(1.055 * math.cos(D2R(p)), 1.055 * math.sin(D2R(p))) for p in range(0, 181, 9)], 'gun', seg=48, bh=0, tile='PaintedMetalDarker')
for i in range(6):      # armour gores, front and rear hemisphere, staggered by half a plate
    ball(1.045, 1.105, 41, 74, 60 * i + .9, 60 * i + 59.1, 'paint', bl=.003, bh=.007)
    ball(1.045, 1.105, 106, 151, 60 * i + 30.9, 60 * i + 89.1, 'paint', bl=.003, bh=.007)
    for p, t in ((45.5, 5), (45.5, 55), (69.5, 3.6), (69.5, 56.4)): d = polar3(p, 60 * i + t); bolt(OO + d * 1.105, d, .012)
    for p, t in ((110.5, 33.6), (110.5, 86.4), (142.5, 38), (142.5, 82)): d = polar3(p, 60 * i + t); bolt(OO + d * 1.105, d, .012)
# equator: ground bearing band in the trunnion plane, with the status ring let into it
for a in S2: ot(band(*sorted((a * .195, a * .265)), 1.0, 1.098), 'steel', seg=60, bh=.004)
ot(band(-.19, .19, 1.0, 1.068), 'dark', seg=60, bh=0, tile='PaintedMetalDarker')
for t0 in (22, 112, 202, 292): glow(band(-.012, .012, 1.060, 1.075), STATUS, OO, F, t0, t0 + 46, 60)
for i in range(24):
    t = 15 * i + 7.5
    if min(abs((t - q + 180) % 360 - 180) for q in (0, 180)) > 24:
        d = polar3(90, t)
        for a in S2: part(bm_box(OO + d * 1.072 + F * a * .105, (.10, .085, .022), F.cross(d), F), 'gun', bl=0, bh=.004); cap(OO + d * 1.083 + F * a * .105, d, .012, .010)
for s in S2: trunnion(s, 1.02)
# two round service hatches
for p, t in ((55, 90), (128, 60)):
    d = polar3(p, t); part(cyl(OO + d * 1.10, d, .185, -.03, .016, 32), 'gun', bl=.003, bh=.004); part(cyl(OO + d * 1.10, d, .155, .0, .026, 32), 'paint', bl=.003, bh=.005); ringbolts(OO + d * 1.126, d, .125, 6, .009, proud=False); part(cyl(OO + d * 1.126, d, .035, -.01, .012, 6), 'steel', bl=0, bh=.003)
# objective: collar, ribbed barrel, painted hood, ground bezel
ot([(.80, .50), (.80, .70), (.845, .70), (.90, .665), (.95, .655), (.95, .50)], 'steel', seg=52, bh=.005); ringbolts(op(0, .885, 0), F, .635, 20, .012)
ot([(.90, .30), (.90, .575), (2.04, .575), (2.04, .46), (1.60, .46), (1.60, .30)], 'gun', seg=48)
for k in range(7): a = 1.00 + .065 * k; ot(band(a - .014, a + .014, .56, .625), 'gun', seg=48, bh=.003)
for i in range(4): ot([(1.485, .55), (1.485, .63), (1.52, .655), (2.02, .655), (2.05, .635), (2.05, .55)], 'paintdk', a0=90 * i + 46.2, a1=90 * i + 133.8, seg=52, bl=.003, bh=.006); [bolt(OO + polar3(90, 90 * i + q) * .655 + F * a, polar3(90, 90 * i + q), .010) for q in (52, 128) for a in (1.57, 1.97)]
for t in (0, 180): sticker('laser', .13, drum(OO, t, .655, 1.77), rows=4, lift=.002)
ot(band(2.062, 2.092, .50, .628), 'dark', seg=52, bh=.002, tile='PaintedMetalDarker')
for i in range(4): glow(band(2.070, 2.084, .620, .633), STATUS, OO, F, 90 * i + 70, 90 * i + 110, 52)
ot([(2.10, .50), (2.10, .64), (2.12, .66), (2.235, .66), (2.275, .625), (2.275, .56), (2.23, .53), (2.23, .50)], 'paint', seg=56, bl=.004, bh=.007)
ot([(2.21, .455), (2.21, .572), (2.285, .572), (2.297, .560), (2.297, .515), (2.262, .492), (2.262, .455)], 'steel', seg=56, bh=.004); ringbolts(op(0, 2.297, 0), F, .531, 18, .008)
# optical train: baffles, front element, coated field lens, emitter
ot([(1.80, .26), (1.80, .56), (2.215, .56), (2.215, .488), (2.18, .488), (2.18, .470), (2.05, .470), (2.05, .445), (1.93, .445), (1.93, .26)], 'dark', seg=52, bh=.002)
emit(bm_lathe(dome(2.125, .468, .060) + dome(2.108, .468, .060)[::-1], F, OO, 44, ref=X), GLASS, 'ring2')
ot([(2.135, .440), (2.135, .485), (2.165, .485), (2.172, .478), (2.172, .456), (2.155, .440)], 'chrome', seg=52, bh=.002)
ot([(1.90, .171)] + [(1.945 + .050 * (1 - ((r - .285) / .135) ** 2), r) for r in (.171, .19, .24, .285, .33, .38, .406)] + [(1.90, .406)], 'lens', seg=48, bh=0)      # ends 1 mm inside its two rings
ot([(1.90, .405), (1.90, .452), (1.985, .452), (1.990, .446), (1.990, .425), (1.965, .405)], 'brushed', seg=48, bh=.002)
ot([(1.88, .100), (1.88, .172), (1.985, .172), (1.995, .162), (1.995, .142), (1.955, .100)], 'chrome', seg=36, bh=.002)
glow(dome(1.940, .105, .024, 3) + [(1.92, .105), (1.92, 0)], LENS, OO, F, seg=24)
# boresight tracker on the barrel
tb = op(0, 0, .775); turn([(1.02, 0), (1.02, .075), (1.10, .095), (1.72, .095), (1.735, .085), (1.735, .070), (1.70, .064), (1.70, 0)], 'paint', tb, F, seg=24, bl=.003, bh=.005)
turn([(1.69, 0), (1.69, .066), (1.705, .055), (1.718, .025), (1.722, 0)], 'lens', tb, F, seg=20, bh=0)
for a in (1.16, 1.60): part(bm_prism([(-.10, .60), (.10, .60), (.06, .72), (-.06, .72)], X, Z, a - .035, a + .035, OO), 'gun', bl=.003, bh=.005)
# rear: ring-fin heat exchanger, quick-disconnect plate; everything stays inside radius 1.33, because above 57 degrees the tail swings through the C
ot([(-1.21, 0), (-1.21, .34), (-.95, .34), (-.95, 0)], 'gun', seg=40)
ot([(-1.03, .30), (-1.03, .60), (-1.00, .62), (-.86, .62), (-.86, .30)], 'steel', seg=48, bh=.005)
for k in range(4): a = -1.062 - .040 * k; ot(band(a - .009, a + .009, .32, .55 - .014 * k), 'gun', seg=44, bh=.002)
ot([(-1.25, 0), (-1.25, .36), (-1.232, .38), (-1.205, .38), (-1.205, 0)], 'paint', seg=44, bl=.004, bh=.006); ringbolts(op(0, -1.25, 0), -F, .325, 12, .011)
for t in (90, 210, 330): c = op(.17 * math.cos(D2R(t)), -1.245, .17 * math.sin(D2R(t))); turn([(0, 0), (0, .068), (.030, .068), (.030, .048), (.055, .048), (.055, 0)], 'steel', c, Y, seg=20, bh=.003); part(cyl(c, Y, .030, .05, .066, 16), 'dark', bl=0, bh=0)
text('OPTICAL HEAD', op(0, -1.25, -.005), Y, -X, .036); sticker('hot', .10, flat(op(0, -1.25, -.20), Y, -X))

# ================================================================ yoke: turntable, pedestal, roller carriage, crescent C-arm
yt([(-3.265, .60), (-3.265, .84), (-3.23, .87), (-3.19, .87), (-3.19, .60)], 'steel', bh=.004)
yt([(-3.20, .55), (-3.20, .80), (-3.02, .80), (-3.02, .55)], 'gun', seg=48)
for i in range(4): glow(band(-3.125, -3.100, .795, .806), STATUS, YO, Z, 90 * i + 25, 90 * i + 65, 48)
yt([(-3.03, .50), (-3.03, .98), (-3.00, 1.02), (-2.94, 1.02), (-2.90, .99), (-2.74, .74), (-2.60, .62), (-2.60, .50)], 'paintdk', seg=56, bl=.004, bh=.008)
for i in range(16): t = TAU * (i + .5) / 16; d = Vector((math.cos(t), math.sin(t), 0)); bolt(YO + d * 1.02 - Z * 2.97, d, .012)
yt(band(-2.62, -2.565, .40, .655), 'steel', seg=48, bh=.005)
sec = lambda z, wx, wy, r: [yk(x, y, z) for x, y in rsq(wx, wy, r, 8)]
part(loft([sec(-2.58, .56, .50, .30), sec(-2.44, .50, .42, .24), sec(-2.28, .52, .37, .16), sec(-2.10, .66, .35, .10), sec(-2.02, .78, .35, .08)]), 'gun', bl=.004, bh=.008)
TA, TB = -232, 9                                    # the C runs from the upper left (128 deg) down and round to the right-hand bearing
R0 = 1.47
thick = lambda t: .175 + .225 * smooth(t, -236, -128) * (1 - smooth(t, -96, 12)) + .03 * smooth(t, -60, 10)
half = lambda t: .185 + .105 * smooth(t, -232, -150) - .06 * smooth(t, -70, 5)
Ro = lambda t: R0 + thick(t)
arcbar(lambda t: (R0 + .035, Ro(t) - .035, half(t) - .055), TA + .6, TB - .6, 'gun', bh=.004)
arcbar(lambda t: (R0, R0 + .045, half(t) - .02), TA, TB, "steel", bh=.005)       # ground inner track
cuts = [-232, -204, -196.5, -163.5, -128, -90, -52, -17, -14, 9]
for a, b in ((-232, -200.6), (-200, -161), (-160.4, -128), (-52, -19.6), (-19, 9)): arcbar(lambda t: (Ro(t) - .050, Ro(t), half(t)), a, b, 'paint', bl=.004, bh=.008)
arcbar(lambda t: (Ro(t) - .050, Ro(t) - .012, half(t) - .012), -128.6, -51.4, 'steel', bh=.004)     # running track inside the carriage
for t in [-157, -149, -141, -133]:      # web stiffeners
    arcbar(lambda q: (R0 + .04, Ro(q) - .04, half(q) - .026), t - .9, t + .9, 'gun', step=2, bh=.003)
for s in S2:
    for a, b in ((-225, -205), (-44, -24)): arcglow(R0 + .070, R0 + .084, a, b, s * (half((a + b) / 2) - .056), .006)
part(bm_box(YO + (X * math.cos(D2R(TA)) + Z * math.sin(D2R(TA))) * (R0 + thick(TA) / 2) , (.045, .27, thick(TA) + .03), Vector((-math.sin(D2R(TA)), 0, math.cos(D2R(TA)))), Y), 'gun', bl=.004, bh=.007)
# carriage: cheek plates and eight rollers grip the C-arm; toothed azimuth-style rack on its back
for s in S2:
    pol = lambda r, a0, a1, n: [(r * math.cos(D2R(a0 + (a1 - a0) * i / n)), r * math.sin(D2R(a0 + (a1 - a0) * i / n))) for i in range(n + 1)]
    cheek = part(bm_prism(pol(1.435, -131, -49, 12) + pol(1.98, -52, -62, 2) + pol(2.10, -68, -112, 6) + pol(1.98, -118, -128, 2), X, Z, *sorted((-s * .315, -s * .370)), YO), 'paintdk', bl=.005, bh=.009)
    for t in (-123, -102, -78, -57):
        for r, rr in ((1.545, .046), (1.925, .055)):
            c = YO + (X * math.cos(D2R(t)) + Z * math.sin(D2R(t))) * (r if r < 1.7 else Ro(t) + .045)
            part(cyl(c + Y * s * .37, Y * s, rr + .022, 0, .022, 20), 'steel', bl=0, bh=.004); part(cyl(c + Y * s * .39, Y * s, rr * .62, 0, .016, 6), 'gun', bl=0, bh=.003)
    p = [YO + (X * math.cos(D2R(t)) + Z * math.sin(D2R(t))) * 1.735 + Y * s * .375 for t in (-110, -90, -70)]
    text('C-ARM CARRIAGE', p[1] + Z * .02 - Y * s * .005, Y * s, -X * s if s > 0 else X, .055, 'marklt'); bar(p[1] - Z * .215, Y * s, X, .30, .020); sticker('moving', .115, flat(YO + Vector((0, s * .370, -1.832)), Y * s, -X * s))
for t in (-123, -102, -78, -57): part(cyl(YO + (X * math.cos(D2R(t)) + Z * math.sin(D2R(t))) * (Ro(t) + .045), Y, .052, -.33, .33, 14), 'chrome', bl=0, bh=0)
part(bm_box(yk(0, 0, -2.0), (1.30, .64, .12)), 'gun', bl=.004, bh=.007)
# drive on the back of the pedestal
part(bm_prism(rrect(.56, .40, .07), X, Z, -.68, -.40, yk(0, 0, -2.20)), 'gun', bl=.004, bh=.007); finpack(yk(0, .68, -2.20), X, Z, Y, .46, .30, .055, 9, .012)
for x in S2: conduit([yk(x * .30, .52, -2.98), yk(x * .40, .66, -2.78), yk(x * .60, .60, -2.45), yk(x * .92, .50, -2.12), yk(x * 1.26, .38, -1.70), yk(x * 1.235, .20, -1.37)], .030, n=5, seg=8, bands=(.35, .7))
# bearings: large driven one on the left, light outrigger on the right
def J(s, p, m, **k): return turn(p, m, YO, X * s, ref=Y, **k)
J(-1, [(1.40, .16), (1.40, .47), (1.43, .50), (1.75, .50), (1.78, .47), (1.78, .16)], 'paint', seg=48, bl=.004, bh=.008)
J(-1, [(1.77, 0), (1.77, .435), (1.815, .435), (1.825, .425), (1.825, 0)], 'gun', seg=48, bh=.004); ringbolts(yk(-1.825, 0, 0), -X, .385, 16, .014)
J(-1, [(1.82, .20), (1.82, .33), (1.865, .33), (1.875, .32), (1.875, .20)], 'steel', seg=44, bh=.003, tile='own'); J(-1, [(1.82, 0), (1.82, .215), (1.935, .215), (1.955, .195), (1.955, 0)], 'paint', seg=36, bl=.004, bh=.007); ringbolts(yk(-1.955, 0, 0), -X, .155, 6, .012); J(-1, [(1.95, 0), (1.95, .07), (1.975, .06), (1.975, 0)], 'chrome', seg=24, bh=.003)
for i in range(3): glow(band(1.862, 1.879, .258, .272), STATUS, YO, -X, 120 * i + 15, 120 * i + 105, 44, Y)
for i in range(60): t = TAU * i / 60; d = Y * math.cos(t) + Z * math.sin(t); extra(bm_box(yk(-1.8755, 0, 0) + d * .305, (.0015, .034 if i % 5 == 0 else .018, .004), X, d), 'mark', 0)
J(1, [(1.40, .16), (1.40, .33), (1.425, .355), (1.67, .355), (1.695, .33), (1.695, .16)], 'paint', seg=44, bl=.004, bh=.007)
J(1, [(1.69, 0), (1.69, .285), (1.73, .285), (1.745, .27), (1.745, 0)], 'gun', seg=40, bh=.004); ringbolts(yk(1.745, 0, 0), X, .235, 10, .012)
J(1, [(1.74, 0), (1.74, .165), (1.80, .165), (1.815, .15), (1.815, 0)], 'chrome', seg=32, bh=.004); glow(band(1.733, 1.7475, .182, .194), STATUS, YO, X, 0, 360, 36, Y)

# ================================================================ base: round, stepped, calm
bt([(-2.5, 0), (-2.5, 2.42), (-2.42, 2.42), (-2.40, 2.40), (-2.40, 0)], 'gun', seg=72, bh=.005)
prof_ = lambda z: lerpt([(-2.41, 2.33), (-2.27, 2.31), (-2.17, 2.23), (-2.06, 2.05), (-1.97, 1.80), (-1.91, 1.52)], z)
zs = [-2.41, -2.27, -2.17, -2.06, -1.97, -1.91]
bt([(z - .012, prof_(z) - .045) for z in zs] + [(-1.922, .6), (-2.41, .6)], 'dark', seg=64, bh=0, tile='PaintedMetalDarker')
for i in range(8):
    a0, a1 = 45 * i - 21.4, 45 * i + 21.4
    if i in (0, 4): a0, a1 = 45 * i - 21.4, 45 * i + 21.4
    bt([(z, prof_(z)) for z in zs] + [(z, prof_(z) - .06) for z in reversed(zs)], 'paint', a0=a0, a1=a1, seg=72, bl=.004, bh=.008)
    for q in (-18.5, 18.5):
        t = D2R(45 * i + q); d = Vector((math.cos(t), math.sin(t), 0)); n = (d * .55 + Z * .83).normalized()
        cap(d * 2.366 - Z * 2.40, Z, .024, .020)
        bolt(d * 2.14 - Z * 2.115, n, .013)
for i in range(4): glow(band(-2.345, -2.320, 2.318, 2.326), STATUS, (0, 0, 0), Z, 90 * i + 38, 90 * i + 52, 72)
for t in (33.11, 213.11): sticker('power', .23, slope(t, 1.925, -2.015, .36), cols=2, lift=.002)      # beside a cable gland, bent on a facet edge
# finned cooling gallery under the slewing ring
bt(band(-1.93, -.98, .70, 1.12), 'gun', seg=56)
for k in range(9): z = -1.80 + .075 * k; bt(band(z - .012, z + .012, 1.08, 1.27), 'gun', seg=60, bh=.003)
bt([(-1.93, 1.05), (-1.93, 1.40), (-1.90, 1.43), (-1.865, 1.43), (-1.85, 1.40), (-1.85, 1.05)], 'steel', seg=60, bh=.004); ringbolts((0, 0, -1.85), Z, 1.35, 24, .014)
for i in range(8): t = D2R(45 * i + 22.5); d = Vector((math.cos(t), math.sin(t), 0)); part(bm_box(d * 1.225 - Z * 1.50, (.16, .11, .76), d, Z.cross(d)), 'paint', bl=.005, bh=.008); bolt(d * 1.305 - Z * 1.20, d, .013); bolt(d * 1.305 - Z * 1.80, d, .013)
bt([(-1.14, .72), (-1.14, 1.30), (-1.10, 1.34), (-.92, 1.34), (-.84, 1.26), (-.80, 1.12), (-.80, .72)], 'paintdk', seg=60, bl=.005, bh=.009)
for i in range(4): glow(band(-1.025, -1.00, 1.334, 1.346), STATUS, (0, 0, 0), Z, 90 * i + 30, 90 * i + 60, 60)
bt([(-.81, .62), (-.81, 1.06), (-.76, 1.04), (-.70, 1.04), (-.70, .62)], 'gun', seg=56, bl=.003, bh=.005); ringbolts((0, 0, -.70), Z, .985, 24, .013)
bt([(-.71, .60), (-.71, .90), (-.60, .90), (-.585, .885), (-.585, .60)], 'steel', seg=56, bh=.004)
# service pods grown out of the plinth; +x carries the terminal
for s in S2:
    A = X * s; sc_ = lambda x, wy, z0, z1, r: [(s * x, y, (z0 + z1) / 2 + z) for y, z in rsq(wy, (z1 - z0) / 2, r, 8)]
    pod = part(loft([sc_(1.20, .50, -2.05, -1.26, .16), sc_(1.95, .50, -2.13, -1.26, .16), sc_(2.14, .44, -2.13, -1.32, .14)]), 'paint', bl=.004, bh=.008)
    part(bm_prism(rrect(.52, .62, .08), X, Y, -1.275, -1.235, (s * 1.62, 0, 0)), 'gun', bl=.004, bh=.006); hexgrid((s * 1.62, 0, -1.235), Z, Y, .50, .40, 2, 2, .013)
    for y in S2: louvre(pod, (s * 1.62, y * .50, -1.66), Y * y, X, .40, .30, 6, .028)
    for y in S2: conduit([(s * 1.36, y * .48, -1.42), (s * 1.33, y * .64, -1.48), (s * 1.305, y * .785, -1.70), (s * 1.31, y * .80, -1.92)], .030, n=5, seg=8)
    if s < 0: groove_rect(pod, (-2.14, 0, -1.72), -X, Y, .58, .56, .008, .006); bolts4((-2.14, 0, -1.72), -X, Y, .70, .66, .03, .011); text('LINK POWER', (-2.14, 0, -1.58), -X, -Y, .06); bar((-2.14, 0, -1.80), -X, Y, .30, .024); sticker('voltage', .175, flat((-2.14, 0, -1.914), -X, -Y))
bar((2.14, 0, -1.355), X, Y, .24, .018)
antenna((-1.44, 0, -1.235), .60)
console()
def far_base():
    """LOD3: closed solids that keep the outline of every group."""
    at = lambda t, r: YO + (X * math.cos(D2R(t)) + Z * math.sin(D2R(t))) * r
    arm = [bm_lathe(band(-half(t), half(t), R0, Ro(t)), -Y, YO, 2, D2R(a), D2R(b), X) for a, b in ((-232, -200), (-200, -164), (-164, -128), (-128, -52), (-52, -18), (-18, 9)) for t in ((a + b) / 2,)]
    return [bm_lathe([(-2.5, 0), (-2.5, 2.42), (-2.27, 2.31), (-1.93, 1.52), (-1.85, 1.25), (-1.10, 1.25), (-.92, 1.34), (-.59, .88), (-.59, 0)], Z, (0, 0, 0), 16)] + \
        [bm_box((s * 1.66, 0, -1.70), (.96, .98, .86)) for s in S2] + [bm_box((2.28, 0, -1.62), (.26, .56, .34))] + \
        [bm_lathe([(-3.265, 0), (-3.265, .85), (-2.95, 1.0), (-2.60, .62), (-2.0, .62), (-2.0, 0)], Z, YO, 14), bm_box(yk(0, .08, -1.75), (1.9, .74, .50))] + arm + \
        [bm_lathe([(1.40, 0), (1.40, .48), (1.95, .42), (1.95, 0)], -X, YO, 10), bm_lathe([(1.40, 0), (1.40, .34), (1.80, .25), (1.80, 0)], X, YO, 10)] + \
        [bm_lathe([(-1.25, 0), (-1.25, .38), (-.86, .60), (-.55, .95), (0, 1.10), (.55, .95), (.80, .69), (2.10, .65), (2.28, .60), (2.28, .47), (1.95, .42), (1.95, 0)], F, OO, 14)] + \
        [bm_lathe([(.9, 0), (.9, .44), (1.42, .40), (1.42, 0)], X * s, OO, 8) for s in S2] + [bm_box(op(0, 1.37, .775), (.18, .70, .18))]
finish([GLASS])
