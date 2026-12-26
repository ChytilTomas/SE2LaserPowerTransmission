"""Candidates for the TX and RX sounds: three real kinds of machinery per block (machines.py holds the mechanics). No recordings, nothing from the game.
  python concepts/laser-audio/make_sounds.py [A B C]      -> wav/<slot>_<A|B|C>.wav (48 kHz, mono, 16 bit) and wav/sounds.json with the measured levels
A robot cell: servo motors, planetary gears, fibre-laser rack with fans and a chiller pump.  B observatory: big gears on a slewing ring, disc brake, transformer and blower.
C power station: hydraulics and valves, high-voltage switchgear, capacitor bank.
One set is one machine: start, loop and end use the same parts, only their speed and load change. Timing follows the beam: ignition at 2.40 s, a normal stop takes .12 s, an obstruction cuts at once."""
import json, os, sys, wave
from concurrent.futures import ProcessPoolExecutor
import numpy as np
from machines import *
IGN = 2.40; OUT = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'wav'); S = {}
def out(k, x, level=None, fade=.05, loop=False, gain=None):
    x = rumble_off(x); x = x - x.mean()
    if not loop: n = int(fade * SR); x = x.copy(); x[-n:] *= np.linspace(1, 0, n) ** 2; x[:96] *= np.linspace(0, 1, 96)
    c = np.r_[0, np.cumsum(x * x)]; n = int(.3 * SR); gain = gain or 10 ** (level / 20) / np.sqrt((c[n:] - c[:-n]).max() / n); x = x * gain; S[k] = np.where(np.abs(x) > .6, np.sign(x) * (.6 + .32 * np.tanh((np.abs(x) - .6) / .32)), x); return gain

# ================================================================ the machines at work: (level, name, part, follows speed or load)
CAB, PIPE, HOUSE = steel('cab', 110, 4200, .06, 150, -4), steel('pipes', 90, 2600, .10, 90, -4), steel('house', 140, 4800, .055, 150, -3)
RUN = {
 'tx-A': [(.60, 'fan1', flow(11, 420, .9, 1.5, 2.2, .8, .18, CAB, (23, 9, .10)), 'v'), (.34, 'fan2', flow(12, 900, 1, 1.6, 2.4, .8, .20, None, (27.6, 7, .12)), 'v'), (.34, 'pump1', gear(13, 48.2, 6, PIPE, 1.6, .30, .25, .05), 'v'), (.26, 'bear1', flow(14, 2300, 1.2, 1.6, 2, .5, .25, HOUSE), 'v'),
          (.20, 'cool1', flow(15, 620, 1.3, 1.8, 2, .5, .45, PIPE), 'v'), (.17, 'core1', core(16, (.8, .5, .35, .16, .10, .12, .05), 100, .5, CAB), 'l'), (.012, 'inv1', inverter(17, 7900, 0.9), 'l')],
 'tx-B': [(.40, 'core2', core(21, (1, .55, .22, .20, .10, .10, .05, .05, .03, .02), 100, .7, FRAME), 'l'), (.50, 'blow2', gear(22, 24.6, 4, FRAME, 3.2, .20, .35, .03), 'v'), (.42, 'air2', flow(23, 330, .8, 1.4, 2.2, .7, .22, FRAME, (24.6, 4, .30)), 'v'), (.22, 'gear2', gear(24, 24.6, 31, HOUSE, .5, .45, .45, .05, wobble=.0065), 'v'),
          (.20, 'cool2', flow(25, 480, 1.2, 1.8, 2, .5, .45, PIPE), 'v'), (.12, 'bear2', flow(26, 1700, 1.2, 1.5, 2, .5, .3, HOUSE), 'v')],
 'tx-C': [(.44, 'core3', core(31, (1, .7, .25, .28, .10, .14, .06, .07, .04, .03), 100, .8, CAB), 'l'), (.26, 'fizz3', corona(32, 900), 'l'), (.40, 'pump3', gear(33, 24.4, 9, PIPE, 1.2, .28, .25, .05), 'v'), (.36, 'cool3', flow(34, 700, 1.1, 1.6, 2, .5, .42, PIPE), 'v'), (.30, 'fan3', flow(35, 300, .8, 1.4, 2.2, .8, .2, CAB, (16.3, 8, .16)), 'v')],
 'rx-A': [(.62, 'fan4', flow(41, 340, .9, 1.6, 2.2, .8, .18, CAB, (18.4, 7, .10)), 'v'), (.32, 'pump4', gear(42, 47.6, 5, PIPE, 2.0, .28, .25, .05), 'v'), (.32, 'cool4', flow(43, 520, 1.2, 1.8, 2, .5, .5, PIPE), 'v'), (.20, 'core4', core(44, (.9, .45, .25, .14, .06, .07), 100, .4, CAB), 'l'), (.007, 'inv4', inverter(45, 6100, .8), 'l')],
 'rx-B': [(.36, 'core5', core(51, (1, .5, .15, .13, .06, .05, .03), 100, .6, FRAME), 'l'), (.50, 'air5', flow(52, 230, .8, 1.5, 2.2, .7, .25, FRAME, (12.3, 6, .22)), 'v'), (.36, 'cool5', flow(53, 420, 1.2, 1.8, 2, .5, .5, PIPE), 'v'), (.26, 'pump5', gear(54, 24.5, 6, PIPE, 3, .3, .3, .05), 'v')],
 'rx-C': [(.60, 'cool6', flow(61, 560, 1.1, 1.6, 2, .5, .5, PIPE), 'v'), (.38, 'pump6', gear(62, 16.2, 9, PIPE, 1.8, .3, .3, .06), 'v'), (.40, 'core6', core(63, (.9, .7, .2, .3, .08, .12), 100, .5, CAB), 'l'), (.13, 'tick6', ticks(64, 5, steel('panel', 420, 5200, .06, 110, -2)), 'l'), (.07, 'fizz6', corona(65, 260), 'l')]}
MOVE = {      # aiming: motor, gear stages, pinion on the slewing ring, rollers
 'tx-A': [(.30, 'mot1', gear(71, 50, 21, HOUSE, .32, .45, .45, .05, wobble=.0065), 'v'), (.36, 'st1', gear(72, 9.75, 35, HOUSE, .7, .45, .4, .06, wobble=.0065), 'v'), (.30, 'ring1', gear(73, 1.25, 16, FRAME, 1.6, .4, .2, .06), 'v'), (.40, 'roll1', flow(74, 1500, 1, 1.4, 1.6, .6, .28, HOUSE, (2.5, 8, .25)), 'v'), (.020, 'pwm1', inverter(75, 8000, 25), 'v'), (.22, 'slot1', gear(76, 50, 6, HOUSE, 1.2, .1, .1, .02), 'v')],
 'tx-B': [(.26, 'mot2', gear(81, 24.5, 17, HOUSE, .8, .45, .45, .05, wobble=.0065), 'v'), (.44, 'st2', gear(82, 6.25, 23, FRAME, 1.5, .45, .4, .05, wobble=.0065), 'v'), (.58, 'ring2', gear(83, 1, 17, FRAME, 2.6, .4, .25, .06), 'v'), (.46, 'roll2', flow(84, 260, .9, 1.3, 1.6, .6, .35, FRAME, (1.5, 10, .30)), 'v'), (.16, 'groan2', groan(85, 34, FRAME), 'v')],
 'tx-C': [(.48, 'hyd3', gear(91, 24.75, 9, PIPE, 1.1, .30, .25, .04), 'v'), (.52, 'oil3', flow(92, 1300, 1, 1.2, 1.6, .5, .25, PIPE), 'v'), (.28, 'jet3', flow(93, 3600, 1.2, 1.5, 1.6, .4, .25), 'v'), (.34, 'ring3', gear(94, 1, 15, FRAME, 2.2, .45, .2, .07), 'v'), (.32, 'roll3', flow(95, 220, .9, 1.3, 1.6, .6, .35, FRAME), 'v')],
 'rx-A': [(.22, 'mot4', gear(101, 33.25, 19, HOUSE, .5, .45, .45, .05, wobble=.0065), 'v'), (.38, 'st4', gear(102, 6.5, 33, FRAME, 1.0, .45, .4, .06, wobble=.0065), 'v'), (.36, 'ring4', gear(103, .75, 16, FRAME, 2.6, .4, .2, .06), 'v'), (.52, 'roll4', flow(104, 700, .9, 1.4, 1.6, .6, .3, FRAME, (1.25, 8, .25)), 'v'), (.012, 'pwm4', inverter(105, 6000, 16), 'v')],
 'rx-B': [(.24, 'mot5', gear(111, 16.25, 17, FRAME, 1.4, .45, .45, .05, wobble=.0065), 'v'), (.42, 'st5', gear(112, 4, 21, FRAME, 2.2, .34, .35, .05), 'v'), (.62, 'ring5', gear(113, .75, 14, steel('dish', 48, 1900, .05, 170, -4.5), 4, .4, .25, .07), 'v'), (.50, 'roll5', flow(114, 150, .9, 1.3, 1.6, .6, .4, FRAME, (1, 9, .30)), 'v'), (.30, 'groan5', groan(115, 24, steel('dish', 48, 1900, .05, 170, -4.5), 4), 'v')],
 'rx-C': [(.44, 'hyd6', gear(121, 16.25, 9, PIPE, 1.8, .3, .25, .04), 'v'), (.60, 'oil6', flow(122, 800, 1, 1.2, 1.6, .5, .28, PIPE), 'v'), (.20, 'jet6', flow(123, 2800, 1.2, 1.5, 1.6, .4, .3), 'v'), (.30, 'groan6', groan(124, 18, steel('dish', 48, 1900, .05, 170, -4.5), 5), 'v'), (.38, 'roll6', flow(125, 170, .9, 1.3, 1.6, .6, .4, FRAME), 'v')]}
WET = {'A': (.13, .5), 'B': (.18, .9), 'C': (.17, .8)}
ramp = lambda t, a, b: 1 - np.exp(-3.2 * np.clip((t - a) / (b - a), 0, 8))      # run-up of a motor against its load
coast = lambda t, a, tau: np.where(t < a, 1, np.maximum(0, (1.06 * np.exp(-np.maximum(0, t - a) / tau) - .06)))      # run-down: drag, then dry friction

def block(e, v):
    """All working sounds of one block (tx, rx) in one set."""
    k, wet = f'{e}-{v}', WET[v]; tx = e == 'tx'; R = RUN[k]; go = 'tx-charge' if tx else 'rx-start'; P = lambda x, loop=False: place(x, k, *wet, loop)
    one = np.ones(int(D * SR)); y = P(mix(R, one, one, True), True); G = out(f'{e}-loop_{v}', y, {'A': -24, 'B': -22, 'C': -22.5}[v] - (0 if tx else 2.5), loop=True)      # start, end and blocked share this gain: the machine runs on at the same loudness, only its impacts stand out
    put = lambda x, y, at, k=1.0: globals()['put'](x, y, at, k * hard)
    # switch-on: contactor, motors run up, the load comes with the light at 2.40 s
    hard = {'A': 2.1, 'B': 1.8, 'C': 1.7}[v]; t = T(3.2); s = ramp(t, .10, {'A': 1.7, 'B': 2.3, 'C': 2.0}[v]) * (t > .10); light = (t >= IGN) * (1 + .5 * np.exp(-np.maximum(0, t - IGN) / .12)); load = light + (t < IGN) * (.55 * sm(t, .15, 2.3) if tx else .10 * sm(t, .3, 1.5)); x = mix(R, s, load); g = 1 if tx else .8
    if v == 'A':
        put(x, contactor((k, 1), .6), .06, 1.1 * g); put(x, contactor((k, 2), .25, .4), .74, .45 * g); put(x, surge((k, 3), 1, 85), .30, .35 * g)
        if tx: put(x, contactor((k, 4), .35, .5), 2.27, .9); put(x, clamp((k, 5), .35, .6), 2.31, 1.3); put(x, discharge((k, 6), .8, .7), IGN, 4.2)      # shutter opens, the diode banks take the current
        else: put(x, contactor((k, 4), .9), IGN - .016, 2.6); put(x, surge((k, 5), .7, 70), IGN + .10, .5)
    if v == 'B':
        put(x, contactor((k, 1), 1.6, .9), .05, 1.8 * g); put(x, clamp((k, 2), .8), .52, .8 * g); put(x, surge((k, 3), 1, 55), .80, .6 * g); put(x, contactor((k, 4), 2.2, .8), IGN - .02, (3.6 if tx else 3.2) * g)
        if tx: put(x, discharge((k, 6), .8, 1.6), IGN, 3.8); put(x, contactor((k, 7), .8, .5), 1.62, .7)
        else: put(x, surge((k, 6), .8, 48), IGN + .03, 1.2)
    if v == 'C':
        put(x, contactor((k, 1), 1.2, .8), .05, 1.5 * g); put(x, hiss((k, 2), 1.0, .22, 3000), .34, .7 * g); put(x, surge((k, 3), 1, 62), .36, .6 * g)
        if tx: put(x, contactor((k, 4), .7, .6), 1.15, .8); put(x, contactor((k, 5), .7, .6), 1.80, .9); put(x, discharge((k, 6), .8, 2.2), IGN, 5.5); put(x, hiss((k, 7), .8, .10, 4200), IGN + .02, .8)
        else: put(x, contactor((k, 5), 1.8, .8), IGN - .018, 3.0); put(x, hiss((k, 7), .8, .12, 2600), IGN + .05, .6)
    out(f'{go}_{v}', P(x), gain=G)
    # normal end: the load drops, contactor opens, pump and fans run down, the water settles
    d = 3.0; t = T(d); q = {'A': .55, 'B': .85, 'C': .70}[v]; x = mix(R, coast(t, .06, q), np.where(t < .02, 1, np.exp(-np.maximum(0, t - .02) / .035))); z = {'A': .55, 'B': 1.7, 'C': 1.2}[v]
    put(x, contactor((k, 8), z, .8, True), .02, {'A': 1.4, 'B': 2.4, 'C': 2.0}[v] * g); put(x, surge((k, 9), 1, 75 if v == 'A' else 52), .42, .7 * g)
    if v == 'A' and tx: put(x, clamp((k, 10), .35, .6), .10, 1.0)
    if v == 'B': put(x, clamp((k, 10), .9), 1.75, .8 * g)
    if v == 'C': put(x, hiss((k, 10), 1.6, .34, 2400), .30, .9 * g)
    out(f'{e}-end_{v}', P(x), fade=.25, gain=G)
    if not tx: return
    # beam blocked: the safety chain opens at once and the machine is left to run down
    d = 2.2; t = T(d); x = mix(R, coast(t, .01, q * .7), np.where(t < .006, 1, np.exp(-np.maximum(0, t - .006) / .006)))
    if v == 'A': put(x, contactor((k, 11), 1.0, .8, True), 0, 3.0); put(x, clamp((k, 12), .5, .9), .012, 3.4); put(x, contactor((k, 13), .3, .4, True), .30, .7)
    if v == 'B': put(x, contactor((k, 11), 3.2, 1.0, True), 0, 5.0); put(x, clamp((k, 12), 1.6, 1.2), .015, 4.0); put(x, surge((k, 13), 1, 48), .22, 1.4)
    if v == 'C': put(x, contactor((k, 11), 1.8, 1.0, True), 0, 3.6); put(x, discharge((k, 12), .8, 1.4), .020, 4.6); put(x, hiss((k, 13), 1.5, .28, 3400), .10, 1.5)
    out(f'blocked_{v}', P(x), fade=.25, gain=G)

def aim(e, v):
    """Aiming: brake opens and the drive runs up (start), 4 s loop, drive runs down and the brake closes (lock). The preview is joined from these three, as the game would do it."""
    k, wet = f'{e}-{v}', WET[v]; tx = e == 'tx'; R = MOVE[k]; X, d = .15, 4.0; up, dn = (.32, .36) if tx else (.45, .50); z = {'A': .5, 'B': 1.5, 'C': 1.1}[v] * (1 if tx else 1.7); n = lambda q: int(q * SR); P = lambda x, loop=False: place(x, k + 'm', *wet, loop)
    loop = rumble_off(P(mix(R, np.ones(n(d)), None, True), True))
    t = T(up + .55); s = sm(t, .07, .07 + up) ** .8; a = mix(R, s); put(a, contactor((k, 21), .25 if v == 'A' else .7, .5), .0, .7); put(a, clamp((k, 22), z * .5, .5)[::1], .03, .8 if v != 'A' else .6)
    if v == 'C': put(a, hiss((k, 23), .6, .07, 3800), .05, .9)
    t = T(dn + 1.5); s = 1 - sm(t, X, X + dn); b = mix(R, s) * np.where(t < X + dn, 1, np.exp(-np.maximum(0, t - X - dn) / .03)); put(b, clamp((k, 24), z, 1.1), X + dn - .05, {'A': 2.4, 'B': 3.4, 'C': 3.0}[v])
    if v == 'A': put(b, contactor((k, 25), .22, .4, True), X + dn + .17, .5)
    if v == 'B': put(b, clamp((k, 25), z * .5, .9), X + dn + .30, 1.0)
    if v == 'C': put(b, hiss((k, 25), 1.2, .20 if tx else .32, 3000), X + dn + .10, 1.3)
    a, b = rumble_off(P(a)), rumble_off(P(b)); g = 10 ** (({'A': -22, 'B': -20, 'C': -20.5}[v] + (0 if tx else -.5)) / 20) / rms(loop); lim = lambda y: np.where(np.abs(y) > .6, np.sign(y) * (.6 + .32 * np.tanh((np.abs(y) - .6) / .32)), y)
    a[:96] *= np.linspace(0, 1, 96); b[-n(.3):] *= np.linspace(1, 0, n(.3)) ** 2; parts = {'start': lim(a * g), 'run': lim(loop * g), 'lock': lim(b * g)}; S.update({f'{e}-aim_{v}_{q}': y for q, y in parts.items()})
    a, run, b = parts.values(); m = n(X); stop = n(3.35) - n(X + dn); L = np.zeros(stop + len(b)); fi, fo = np.sin(np.linspace(0, np.pi / 2, m)), np.cos(np.linspace(0, np.pi / 2, m))      # equal power joints
    a = a.copy(); a[-m:] *= fo; L[:len(a)] += a; i = len(a) - m; y = np.resize(run, stop + m - i).copy(); y[:m] *= fi; y[-m:] *= fo; L[i:stop + m] += y; b = b.copy(); b[:m] *= fi; L[stop:] += b; S[f'{e}-aim_{v}'] = L

def job(a):
    S.clear(); (aim if a[0] == 'aim' else block)(*a[1:]); return dict(S)
if __name__ == '__main__':
    sets = [a for a in sys.argv[1:] if a in 'ABC'] or list('ABC'); jobs = [(w, e, v) for v in sets for w in ('block', 'aim') for e in ('tx', 'rx')]; os.makedirs(OUT, exist_ok=True); f = os.path.join(OUT, 'sounds.json'); info = json.load(open(f)) if len(sets) < 3 and os.path.exists(f) else {}
    with ProcessPoolExecutor(4) as pool: res = {k: x for r in pool.map(job, jobs) for k, x in r.items()}
    for k, x in sorted(res.items()):
        with wave.open(os.path.join(OUT, k + '.wav'), 'wb') as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(SR); w.writeframes(np.round(np.clip(x, -1, 1) * 32767).astype('<i2').tobytes())
        c = np.r_[0, np.cumsum(x * x)]; n = int(.05 * SR); e = c[n:] - c[:-n]; info[k] = dict(seconds=round(len(x) / SR, 3), peak=round(20 * np.log10(np.abs(x).max()), 1), rms=round(20 * np.log10(rms(x)), 1), loudest=round(float(e.argmax() / SR), 2), dc=round(float(x.mean()), 5))
        if 'loop' in k or k.endswith('_run'): info[k]['seam'] = round(float(abs(x[0] - x[-1]) / np.abs(np.diff(x)).max()), 2)
    json.dump(info, open(f, 'w'), indent=1)
    for k, v in info.items(): print(k.ljust(18), v)
    bad = [k for k, v in info.items() if v['peak'] > -.4 or abs(v['dc']) > .002 or v.get('seam', 0) > 1.05 or ('charge' in k or 'rx-start' in k) and abs(v['loudest'] - IGN) > .12]; print('CHECK', 'all fine' if not bad else bad)
