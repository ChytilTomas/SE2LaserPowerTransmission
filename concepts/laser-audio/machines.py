"""Machine sounds from mechanics instead of notes. A sound is made of forces (gear teeth, rollers, pump vanes, contacts, brake pads, pressure surges) that act on steel bodies
with many damped natural frequencies, plus turbulent air and water. Shaft speeds are curves over time, so a run-up sweeps through the fixed resonances like a real drive.
Loops: every shaft makes whole turns within the loop and all filters are circular, so there is no seam. numpy only, fixed seeds, no recordings."""
import zlib
import numpy as np
SR, TAU, D = 48000, 2 * np.pi, 15.0
rng = lambda *s: np.random.default_rng(zlib.crc32(repr(s).encode()))
T = lambda d: np.arange(int(round(d * SR))) / SR
sm = lambda x, a, b: (lambda u: u * u * (3 - 2 * u))(np.clip((x - a) / (b - a), 0, 1))
whole = lambda f, d=D: max(1, round(f * d)) / d
rms = lambda x: float(np.sqrt(np.mean(x * x)) + 1e-12)

def fast(n):
    """Next length that the FFT handles quickly."""
    while True:
        m = n
        for p in (2, 3, 5):
            while m % p == 0: m //= p
        if m == 1: return n
        n += 1
def conv(x, h, loop=False):
    if loop: n = len(x); h = np.pad(h, (0, -len(h) % n)).reshape(-1, n).sum(0); return np.fft.irfft(np.fft.rfft(x) * np.fft.rfft(h), n)
    n = fast(len(x) + len(h)); return np.fft.irfft(np.fft.rfft(x, n) * np.fft.rfft(h, n), n)[:len(x)]
def wander(n, seed, rate=1.0, steps=None):
    """Slow aimless drift, unit size, periodic over its length."""
    d = n / SR; k = max(2, int(rate * 4 * d)); m = steps or min(n, 16 * k); k = np.arange(1, min(k, m // 2 - 1) + 1); r = rng(seed, 'w'); z = np.zeros(m // 2 + 1, complex)
    z[k] = r.rayleigh(size=len(k)) * np.exp(1j * r.uniform(0, TAU, len(k))) / (1 + (k / (rate * d)) ** 1.5); x = np.fft.irfft(z, m); x /= rms(x)
    return x if m == n or steps else np.interp(np.arange(n) * m / n, np.arange(m + 1), np.r_[x, x[0]])

# ================================================================ steel
def steel(seed, lo, hi, eta=.03, n=160, tilt=-3.0, d=None):
    """Impulse response of a welded structure: n modes with loss factor eta; tilt in dB per octave above lo. A real frame has dozens of modes per octave, so it knocks and does not chime."""
    r = rng(seed, 'body'); u = np.sort((np.arange(n) + r.uniform(0, 1, n)) / n); f = lo * (hi / lo) ** u; tau = 1 / (np.pi * f * eta * r.uniform(.7, 1.5, n)); d = d or min(1.0, 6 * tau.max()); t = T(d); h = np.zeros(len(t))
    for q, k, a in zip(f, tau, r.normal(size=n) * (f / lo) ** (tilt / 6.02)): m = min(len(t), int(7 * k * SR) + 8); h[:m] += a * np.sin(TAU * q * t[:m]) * np.exp(-t[:m] / k)
    return h / np.sqrt((h * h).sum())
def rumble_off(x, hz=32):
    """Removes what no loudspeaker plays: the static push of the forces and swings below 30 Hz."""
    n = len(x); m = fast(n); z = np.fft.rfft(x, m); f = np.fft.rfftfreq(m, 1 / SR); return np.fft.irfft(z * (f / hz) ** 4 / (1 + (f / hz) ** 4), m)[:n]
def blow(ms):
    """Contact force of one impact: half a sine of the given duration. Hard small parts are short and bright, heavy ones long and dull."""
    n = max(2, int(ms * SR / 1000)); p = np.sin(np.pi * (np.arange(n) + .5) / n) ** 1.5; return p / np.sqrt((p * p).sum())
def forces(n, at, amp, loop=False):
    """Impulses at fractional sample positions."""
    x = np.zeros(n + 1); i = np.floor(at).astype(int); f = at - i
    if loop: i %= n; np.add.at(x, i, amp * (1 - f)); np.add.at(x, (i + 1) % n, amp * f)
    else: ok = (i >= 0) & (i < n); np.add.at(x, i[ok], (amp * (1 - f))[ok]); np.add.at(x, i[ok] + 1, (amp * f)[ok])
    return x[:n]

# ================================================================ running parts: fn(speed curve 0..1, loop) -> signal
def gear(seed, shaft, teeth, body, ms=.4, spread=.25, ecc=.3, jitter=.03, power=1.4, wobble=.005):
    """A shaft with teeth (or vanes, slots, rollers, blades). Each tooth has its own error that returns every turn; eccentricity makes the load swell once per turn; the load makes the speed
    wobble, as on every real drive, so a gear growls instead of whistling."""
    shaft = whole(shaft)
    def fn(s, loop):
        n = len(s); q = wander(n, (seed, 'load'), 5) + .7 * wander(n, (seed, 'twist'), 28); p = np.cumsum(np.maximum(s, 1e-6) * np.maximum(1 + wobble * (q - q.mean()), .1)) * shaft * teeth / SR; p *= round(p[-1]) / p[-1] if loop else 1; m = round(shaft * teeth * n / SR) if loop else int(p[-1]); r = rng(seed, 'gear')
        if m < 1: return np.zeros(n)
        k = np.arange(m); err = 1 + spread * r.normal(size=teeth); at = np.interp(k + .5, p, np.arange(n)); v = np.interp(at, np.arange(n), s); step = SR / np.maximum(shaft * teeth * v, 1e-3)
        a = v ** power * err[k % teeth] * (1 + ecc * np.cos(TAU * k / teeth + seed)) * (1 + .5 * spread * r.normal(size=m)); return conv(conv(forces(n, at + np.clip(jitter * step * r.normal(size=m), -400, 400), a, loop), blow(ms), loop), body, loop)
    return fn
def flow(seed, peak, rise=1.0, fall=1.5, power=2.0, shift=.8, gust=.30, body=None, pulse=None):
    """Turbulence: air, water or rolling friction. The broad hump around `peak` Hz climbs with the speed; every band drifts by itself. pulse = (turns/s, blades, depth) lets it beat."""
    def fn(s, loop):
        n, N, H = len(s), 2048, 512; r = rng(seed, 'flow'); x = r.normal(size=n); pad = np.r_[x[-N:], x, x[:N]] if loop else np.r_[np.zeros(N), x, np.zeros(N)]; w = np.hanning(N + 1)[:-1]
        F = np.lib.stride_tricks.sliding_window_view(pad, N)[::H]; c = np.arange(len(F)) * H + N // 2 - N; v = np.maximum(np.interp(c % n if loop else c, np.arange(n), s), 1e-4)[:, None]; f = np.maximum(np.fft.rfftfreq(N, 1 / SR), 20)[None]; q = f / (peak * v ** shift)
        g = v ** power * q ** rise / (1 + q ** 2) ** ((rise + fall) / 2); B = np.array([wander(n, (seed, 'g', i), 2.5, 600) for i in range(9)]); z = np.clip(np.log2(f[0] / 40), 0, 7.99); lo = z.astype(int); j = ((c % n) * 600 // n).astype(int); G = B[lo][:, j].T * (1 - (z - lo)) + B[lo + 1][:, j].T * (z - lo)
        y = np.fft.irfft(np.fft.rfft(F * w, axis=1) * g * np.exp(gust * G), N, axis=1) * w; o = np.zeros(len(pad) + N); nn = np.zeros(len(pad) + N)
        for i in range(len(F)): o[i * H:i * H + N] += y[i]; nn[i * H:i * H + N] += w * w
        o = (o / np.maximum(nn, .1))[N:N + n]
        if pulse: a = np.cumsum(s) / SR * whole(pulse[0]) * pulse[1]; o = o * (1 + pulse[2] * np.cos(TAU * a) + .4 * pulse[2] * np.cos(TAU * a / pulse[1] + 1))
        return conv(o, body, loop) if body is not None else o
    return fn
def core(seed, levels, base=100, buzz=.25, body=None):
    """Transformer or choke under load: steel sheets that pull at twice the mains frequency. The strengths drift, the sheets buzz at the crest of each half wave. s is the load, the pitch stays."""
    def fn(s, loop):
        n = len(s); a = TAU * whole(base) * np.arange(n) / SR; r = rng(seed, 'core'); x = sum(q * np.sin((i + 1) * a + r.uniform(0, TAU)) * (1 + .22 * wander(n, (seed, i), .7)) for i, q in enumerate(levels)); x /= rms(x)
        y = noise(n, (seed, 'z'), 500, 5000) * np.abs(np.sin(a / 2 + .4)) ** 9; y = conv(y, body, loop) if body is not None else y; return (x + buzz * y / rms(y) * (1 + .3 * wander(n, (seed, 'y'), 1.5))) * s ** 1.5
    return fn
def noise(n, seed, lo, hi):
    f = np.fft.rfftfreq(n, 1 / SR); r = rng(seed, 'n'); g = 1 / np.sqrt((1 + (lo / np.maximum(f, .1)) ** 4) * (1 + (f / hi) ** 4)); x = np.fft.irfft(g * (r.normal(size=len(f)) + 1j * r.normal(size=len(f))), n); return x / rms(x)
def inverter(seed, fc, fe):
    """Switching noise of a drive or power supply: a smeared band around the carrier with side bands of the output current, not a pure whistle."""
    fe = whole(fe)
    def fn(s, loop):
        n = len(s); a = np.cumsum(s) / SR * fe * TAU; j = np.cumsum(wander(n, (seed, 'j'), 400)) / SR; j -= np.linspace(0, j[-1], n); return sum(q * np.sin(TAU * whole(fc * m) * np.arange(n) / SR + m * (420 * TAU * j + b * np.sin(2 * a))) for m, q, b in ((1, 1, 1.4), (2, .15, 2.2))) * s ** .7
    return fn
def corona(seed, rate=500):
    """Discharges at high-voltage edges: thousands of tiny sparks around each voltage crest."""
    def fn(s, loop):
        n = len(s); r = rng(seed, 'c'); m = r.poisson(rate * n / SR); half = SR / 100; at = (r.integers(0, n // int(half), m) + .5 + .13 * r.normal(size=m)) * half; a = np.minimum(r.pareto(2.2, m) + .3, 3.5) * r.choice((-1, 1), m) * np.interp(at % n, np.arange(n), s) ** 2
        return conv(conv(forces(n, at % n, a, True), np.array([1, -.6, -.4]), True), steel(('air', seed), 2500, 11000, .35, 60, 0), True)
    return fn
def ticks(seed, rate, body, ms=.12):
    """Sheet metal that warms up and slips a hair's breadth in its mounts."""
    def fn(s, loop):
        n = len(s); r = rng(seed, 't'); m = r.poisson(rate * n / SR); at = np.sort(r.uniform(0, n, m)); a = np.minimum(r.pareto(2.5, m) + .3, 2.2) * np.interp(at, np.arange(n), s); two = np.r_[at, at + r.uniform(200, 1500, m)]; return conv(conv(forces(n, two % n, np.r_[a, .4 * a], True), blow(ms), True), body, True)
    return fn
def groan(seed, rate, body, ms=2.5):
    """Stick and slip of a heavy bearing: irregular small jerks."""
    def fn(s, loop):
        n = len(s); r = rng(seed, 'sl'); m = int(rate * n / SR * 1.0); g = r.gamma(5, 1, m); at = np.cumsum(g) / g.sum() * n; a = r.uniform(.4, 1, m) * (.6 + .4 * np.clip(wander(n, (seed, 'a'), 1.2), -1.2, 1.5))[np.minimum(at.astype(int), n - 1)] * np.interp(at, np.arange(n), s); return conv(conv(forces(n, at % n, a, True), blow(ms), True), body, True)
    return fn

_ref = {}
def mix(parts, s, load=None, loop=False):
    """parts: (level, name, fn, follows): each part has unit size at full speed, whatever the length. follows 'v' speed, 'l' load."""
    out = np.zeros(len(s))
    for level, name, fn, by in parts:
        if name not in _ref: _ref[name] = rms(rumble_off(fn(np.ones(int(5 * SR)), True)))
        out += level * rumble_off(fn(s if by == 'v' or load is None else load, loop)) / _ref[name]
    return out

# ================================================================ single events
def hit(d, body, blows):
    """blows: (time s, strength, duration ms)."""
    x = np.zeros(int(d * SR))
    for ms in {b[2] for b in blows}: x += conv(forces(len(x), np.array([b[0] * SR for b in blows if b[2] == ms]), np.array([b[1] for b in blows if b[2] == ms], float)), blow(ms))
    return conv(x, body)
def chatter(seed, at, gap, k, a=.5, keep=.62, ms=.25):
    """Loose parts that bounce: gaps and strength shrink from blow to blow."""
    r = rng(seed, 'ch'); o = []
    for _ in range(k): o.append((at, a * r.uniform(.6, 1.2), ms)); at += gap * r.uniform(.8, 1.2); gap *= keep ** .5; a *= keep
    return o
SHEET, FRAME, MASS, SMALL = steel('sheet', 170, 5200, .045, 170, -3), steel('frame', 75, 3200, .05, 190, -4.5), steel('mass', 34, 420, .16, 60, -5), steel('small', 700, 9000, .05, 90, -1.5)
peak1 = lambda x: x / np.abs(x).max()
def contactor(seed, size=1.0, d=.7, opening=False):
    """Switchgear: the magnet pulls the armature home in some 12 ms, the contacts bounce, the cabinet answers. Opening has one blow less and more spring."""
    r = rng(seed, 'k'); g = .0045 * size ** .5; w = .22 * size ** .7; b = [(.004, .22, w * .6), (.004 + .011 * size ** .5, 1, w)] + chatter(seed, .004 + .011 * size ** .5 + g, g, 5, .5, .5, w * .7)
    if opening: b = [(.003, .7, w), (.003 + .008 * size ** .5, .8, w * 1.3)] + chatter(seed, .02 * size ** .5, .006, 4, .3, .55, w)
    x = peak1(hit(d, SHEET, b)) + .45 * peak1(hit(d, SMALL, b)) + .55 * min(1.6, size) * peak1(hit(d, MASS, [(q, a, 3.0 * size ** .5) for q, a, _ in b[:2]])); return peak1(x)
def clamp(seed, size=1.0, d=1.1):
    """Brake or bolt that closes: linkage, pads on steel, the mass behind it settles, loose parts follow."""
    r = rng(seed, 'b'); k = size ** .5; b = [(.01, .12, .3), (.024 * k, .3, .5), (.050 * k, 1, .9 * k), (.050 * k + .017 * k, .38, 1.0 * k)] + chatter(seed, .085 * k, .021 * k, 5, .16, .6, .35)
    return peak1(peak1(hit(d, FRAME, b)) + .8 * peak1(hit(d, MASS, [(q, a, 5 * k) for q, a, _ in b[1:4]])) + .10 * peak1(hit(d, SMALL, b)))
def hiss(seed, d, length, hz=2600, rise=.004):
    """Air or gas that leaves a valve; the jet gets slower and duller as the pressure falls."""
    t = T(d); p = np.exp(-t / length) * np.minimum(1, t / rise); return peak1(flow((seed, 'h'), hz, 1.2, 1.3, 1.6, .55, .22)(p, False))
def discharge(seed, d=1.0, size=1.0):
    """A capacitor bank lets go: a pressure wave of a fraction of a millisecond, bus bars that jump apart, a short tail of sparks."""
    t = T(d); a, b = .00018 * size, .0035 * size; w = lambda q: (1 - t / q) * np.exp(-t / q); n = noise(len(t), (seed, 'd'), 700, 9000) * np.exp(-t / .016); return peak1(peak1(conv(w(a), steel(('air2', seed), 500, 12000, .5, 80, -2))) + .9 * peak1(conv(w(b), MASS)) + .35 * peak1(hit(d, FRAME, [(0, 1, .7), (.006, .4, .7)])) + .22 * peak1(n))
def surge(seed, d=1.0, hz=60):
    """Water hammer: the column of coolant stops against a valve and swings in the pipe."""
    t = T(d); return peak1(hit(d, steel(('pipe', seed), hz, hz * 9, .14, 26, -5), [(0, 1, 5), (.052, .45, 6), (.108, .2, 7)]) + .02 * flow((seed, 's'), 500)(np.exp(-t / .16), False))
def place(x, seed, wet=.16, length=.7, loop=False):
    """Hull and deck around the block: some early reflections, a short dull tail."""
    r = rng(seed, 'p'); h = np.zeros(int(length * 1.2 * SR)); t = np.arange(len(h)) / SR
    for q in np.sort(r.uniform(.004, .055, 14)): h[int(q * SR)] += r.choice((-1, 1)) * r.uniform(.5, 1) * np.exp(-q / .03)
    h = h * 1.0 + .06 * r.normal(size=len(h)) * np.exp(-6.9 * t / length) * sm(t, .01, .05); h = conv(h, np.exp(-T(.004) / .00011)); h /= np.sqrt((h * h).sum()); return x + wet * conv(x, h, loop)
def put(x, y, at, k=1.0): i = int(round(at * SR)); n = min(len(y), len(x) - i); x[i:i + n] += k * y[:n]; return x
