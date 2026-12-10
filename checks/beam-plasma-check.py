"""Mirror of LaserBeam.DrawPlasma piece cutting, flow phase and fade (Game/LaserBeam.cs). Run: python checks/beam-plasma-check.py"""
import math, random

STEPS = [3, 9, 25, 60, 140, 300, 650, 1400, 3000]
BANDS = [(0, 1.00, 17, .55, 1.8), (0, .55, 9.5, .85, 1.4), (-.52, .30, 7.3, 1.0, .85), (.47, .28, 11.1, 1.15, .8),
         (-.21, .22, 5.7, 1.35, .75), (.24, .24, 13.3, .9, .85), (-.74, .24, 8.6, .7, .8), (.71, .22, 6.4, 1.25, .8)]


def cuts(length, uc, h, rng, lo, hi):
    if h >= rng:
        return []
    reach = math.sqrt(rng * rng - h * h)
    out = []
    def cut(u):
        u = min(max(u, lo), hi)
        if not out or u > out[-1] + 1e-3:
            out.append(u)
    for i in range(len(STEPS), -2, -1):
        cut(uc - (reach if i == len(STEPS) else 0 if i < 0 else min(STEPS[i], reach)))
    for i in range(len(STEPS) + 1):
        cut(uc + (reach if i == len(STEPS) else min(STEPS[i], reach)))
    return out


def fade(u, uc, h, rng):
    x = min(max((rng - math.sqrt(h * h + (u - uc) ** 2)) / (.35 * rng), 0), 1)
    return x * x * (3 - 2 * x)


def wave(x, duty):  # UI3DPixel.hlsl ShadeDashed
    return min(max(1 - min(max(abs((x % 1) - .5) * 2, 0), 1) / duty, 0), 1)


def pattern(u, t, wl, speed, ref):  # texcoord x at u, as DrawPlasma builds it
    phase = (ref - speed * t) / wl
    phase -= math.floor(phase)
    return (u - ref) / wl + phase


random.seed(7)
n = 0
for _ in range(20000):
    length = random.choice([5, 50, 800, 50000]) * random.random() + 1
    rng = random.choice([20, 400, 5000])
    uc = random.uniform(-100, length + 100); h = random.uniform(0, rng * 1.2)
    ucl = min(max(uc, 0), length)
    lo, hi = sorted((random.uniform(0, length), random.uniform(0, length)))
    c = cuts(length, ucl, h, rng, lo, hi)
    assert len(c) <= 2 * len(STEPS) + 3
    assert all(b > a for a, b in zip(c, c[1:])), c
    assert all(lo - 1e-9 <= u <= hi + 1e-9 for u in c)
    if c:
        ref = math.floor(c[0])
        assert all(abs((u - ref) / 5.7) < 2 * rng / 5.7 + 2 for u in c)  # texcoord stays small (float precision)
        for u in c:
            f = fade(u, ucl, h, rng)
            assert 0 <= f <= 1
    n += 1

# Flow: the wave pattern moves toward RX (+u) at the band speed, and is independent of the reference point.
for wl, sp in [(17, 7.7), (5.7, 18.9)]:
    t, dt, u = 12.3, .01, 37.0
    v0 = pattern(u, t, wl, sp, 30.0) % 1
    v1 = pattern(u + sp * dt, t + dt, wl, sp, 30.0) % 1
    v2 = pattern(u, t, wl, sp, 31.0) % 1
    assert abs(v0 - v1) < 1e-9 and abs(v0 - v2) < 1e-9

# Transverse: bands stay inside the plasma width (+-1) and the broad bodies never fully vanish (soft swell).
assert all(abs(c0) + w <= 1 + 1e-9 for c0, w, *_ in BANDS)
assert min(wave(x / 100, 1.8) for x in range(100)) > .4 and min(wave(x / 100, 1.4) for x in range(100)) > .25
# Fade: 1 near the camera, 0 at the range.
assert fade(0, 0, 0, 400) == 1 and fade(400, 0, 0, 400) == 0
print(f"PASS beam plasma: {n} random cases, flow direction, transverse bounds, fade")
