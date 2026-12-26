"""python look.py [names]: spectrogram sheet of wav/ (look.png) and a test for tones: how far single lines stand above their surroundings from 250 Hz up, and how much of the energy they hold."""
import glob, os, sys, wave
import numpy as np
from PIL import Image, ImageDraw
H = os.path.dirname(os.path.abspath(__file__)); SLOTS = ['tx-aim', 'tx-charge', 'tx-loop', 'tx-end', 'blocked', 'rx-aim', 'rx-start', 'rx-loop', 'rx-end']
def load(f):
    with wave.open(f) as w: return np.frombuffer(w.readframes(w.getnframes()), '<i2') / 32768
def lines(x):
    n = 16384; x = np.pad(x, (0, max(0, n - len(x)))); F = np.abs(np.fft.rfft(np.lib.stride_tricks.sliding_window_view(x, n)[::n // 4] * np.hanning(n), axis=1)) ** 2; P = F.mean(0); f = np.fft.rfftfreq(n, 1 / 48000); lo = 250; w = 40; M = np.array([np.median(P[max(0, i - w):i + w]) for i in range(len(P))]) * 1.44; r = 10 * np.log10(P / M + 1e-12); ok = (f > lo) & (f < 14000)
    aw = (f ** 2 / (f ** 2 + 650 ** 2)) ** 2 + 1e-9; loud = P * aw > 1e-3 * (P * aw).max(); hot = ok & loud & (r > 9); i = np.where(ok & loud, r, -99).argmax(); return round(float(r[i]), 1), int(f[i]), round(float(100 * (P * aw)[hot].sum() / (P * aw).sum()), 1)
def picture(x, w, h):
    n = 2048; x = np.pad(x, (0, n)); hop = max(1, (len(x) - n) // w); S = np.abs(np.fft.rfft(np.lib.stride_tricks.sliding_window_view(x, n)[::hop][:w] * np.hanning(n), axis=1)); e = np.geomspace(40, 16000, h + 1) * n / 48000; o = np.zeros((h, S.shape[0]))
    for i in range(h): a, b = int(e[i]), max(int(e[i]) + 1, int(np.ceil(e[i + 1]))); o[h - 1 - i] = S[:, a:b].max(1)
    d = np.clip((20 * np.log10(o + 1e-9) + 50) / 80, 0, 1); return Image.fromarray(np.uint8(np.stack([255 * d ** .8, 255 * d ** 1.6, 255 * (.25 * d + .6 * d ** 4)], -1)))
if __name__ == '__main__':
    W, h = 420, 190; I = Image.new('RGB', (3 * W, len(SLOTS) * h)); G = ImageDraw.Draw(I); print('name           strongest line (dB over surroundings, Hz), share of energy in lines %')
    for j, s in enumerate(SLOTS):
        for i, v in enumerate('ABC'):
            x = load(os.path.join(H, 'wav', f'{s}_{v}.wav')); I.paste(picture(x, W - 4, h - 4), (i * W, j * h)); G.text((i * W + 6, j * h + 4), f'{s} {v}  {len(x) / 48000:.1f} s', fill=(255, 255, 255)); print(f'{s}_{v}'.ljust(14), *lines(x))
    I.save(os.path.join(H, 'look.png'))
