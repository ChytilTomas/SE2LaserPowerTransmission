# python build.py : wav/ + the project's present sounds + beam A's preview -> laser-sounds.html (one file, opens with a double click). FLAC, because MP3 pads the loops.
import base64, glob, json, os, re, subprocess, sys
import numpy as np, wave
H = os.path.dirname(os.path.abspath(__file__)); V = os.path.join(H, '..', 'laser-vfx'); G = os.path.join(H, 'today'); sys.path.insert(0, V); import bundle
b64 = lambda b, m: f'data:{m};base64,' + base64.b64encode(b).decode()
def flac(f): return b64(subprocess.run(['ffmpeg', '-v', 'error', '-i', f, '-ar', '48000', '-ac', '1', '-sample_fmt', 's16', '-compression_level', '12', '-f', 'flac', '-'], check=True, capture_output=True).stdout, 'audio/flac')
def loud(f):      # loudest .3 s, as in make_sounds.py
    with wave.open(f) as w: x = np.frombuffer(w.readframes(w.getnframes()), '<i2').reshape(-1, w.getnchannels())[:, 0] / 32768; n = int(.3 * w.getframerate())
    return float(np.sqrt(max((x[i:i + n] ** 2).mean() for i in range(0, max(1, len(x) - n), n // 6))))
S, K = {}, {}
for f in glob.glob(os.path.join(H, 'wav', '*_[ABC].wav')): k = os.path.basename(f)[:-4]; S[k] = flac(f); K[k] = 1
find = lambda p: next(iter(glob.glob(os.path.join(G, p))))
for slot, p in {'tx-charge': 'TX_V4*PowerUp.wav', 'tx-loop': 'TX_V4*Loop15s.wav', 'tx-end': 'TX_V4*PowerDown.wav', 'rx-start': 'RX_V4*PowerUp.wav', 'rx-loop': 'RX_V4*Loop15s.wav', 'rx-end': 'RX_V4*PowerDown.wav', 'blocked': 'Collision_BlockedCutoff.wav'}.items():
    f = find(p); S[slot + '_0'] = flac(f); K[slot + '_0'] = round(loud(os.path.join(H, 'wav', slot + '_A.wav')) / loud(f), 3)      # same loudness as option A, so that the ear judges the sound and not the volume
P = {}
for n in ('txclose', 'rxclose', 'side'):
    for f in glob.glob(os.path.join(V, 'web', n + '_*')): P.setdefault(n, {})[os.path.basename(f).rsplit('.', 1)[0].split('_')[1]] = b64(open(f, 'rb').read(), 'image/png' if f.endswith('png') else 'image/webp')
h = open(os.path.join(H, 'page.html'), encoding='utf-8').read()
for k, v in dict(JS=bundle.bundle(), PLATES=json.dumps(P), SOUND=json.dumps(S), GAIN=json.dumps(K)).items(): assert '{{' + k + '}}' in h; h = h.replace('{{' + k + '}}', v)
o = os.path.join(H, 'laser-sounds.html'); open(o, 'w', encoding='utf-8', newline='\n').write(h); print(o, os.path.getsize(o) // 1024, 'KB', len(S), 'sounds', K)
