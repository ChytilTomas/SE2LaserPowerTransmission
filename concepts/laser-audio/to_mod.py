"""python to_mod.py : the user's choice (2026-12-24) from wav/ into the mod's audio/ folder. One common gain keeps the balance heard on the page; only peaks are softened."""
import os, wave
import numpy as np
from look import load
H = os.path.dirname(os.path.abspath(__file__)); OUT = os.path.join(H, '..', '..', 'audio'); GAIN = 10 ** (7 / 20)
PICK = {f'{e.upper()}_Aim_{b}': f'{e}-aim_A_{a}' for e in ('tx', 'rx') for a, b in (('start', 'Start'), ('run', 'Loop'), ('lock', 'Stop'))}
PICK |= {'TX_Start': 'tx-charge_C', 'TX_Loop': 'tx-loop_C', 'TX_Stop': 'tx-end_C', 'TX_Blocked': 'blocked_C', 'RX_Start': 'rx-start_C', 'RX_Loop': 'rx-loop_C', 'RX_Stop': 'rx-end_C'}
os.makedirs(OUT, exist_ok=True)
for name, src in PICK.items():
    x = load(os.path.join(H, 'wav', src + '.wav')) * GAIN; a = np.abs(x); y = np.where(a > .6, np.sign(x) * (.6 + .35 * np.tanh((a - .6) / .35)), x); e = np.convolve(y * y, np.ones(240) / 240, 'same')
    with wave.open(os.path.join(OUT, name + '.wav'), 'wb') as w: w.setnchannels(1); w.setsampwidth(2); w.setframerate(48000); w.writeframes(np.round(y * 32767).astype('<i2').tobytes())
    print(f'{name:14} {src:16} {len(y) / 48000:6.3f} s  peak {20 * np.log10(np.abs(y).max()):5.1f} dB  softened {100 * (a > .6).mean():.3f} %  loudest at {e.argmax() / 48000:.3f} s')
