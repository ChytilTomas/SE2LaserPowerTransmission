# python frames.py : joins the frames in bin/media into the pictures and animated WebP files of docs/images.
import glob, os, subprocess, sys
from PIL import Image, ImageDraw, ImageFont
R = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..')); M = os.path.join(R, 'bin', 'media'); D = os.path.join(R, 'docs', 'images'); os.makedirs(D, exist_ok=True)
font = lambda n, b=False: ImageFont.truetype('C:/Windows/Fonts/segoeui%s.ttf' % ('b' if b else ''), n)
def load(job, size): return [Image.open(f).convert('RGB').resize(size, Image.LANCZOS) for f in sorted(glob.glob(os.path.join(M, job, '[0-9]*.png')))]
def save(name, frames, fps, q=78):
    f = os.path.join(D, name); T = os.path.join(M, '_join'); os.makedirs(T, exist_ok=True); [os.remove(p) for p in glob.glob(os.path.join(T, '*.png'))]
    for i, im in enumerate(frames): im.save(os.path.join(T, f'{i:04d}.png'), compress_level=1)
    subprocess.run(['ffmpeg', '-v', 'error', '-y', '-framerate', str(fps), '-i', os.path.join(T, '%04d.png'), '-c:v', 'libwebp_anim', '-lossless', '0', '-q:v', str(q), '-compression_level', '5', '-loop', '0', f], check=True); print(name, len(frames), 'frames', round(len(frames) / fps, 1), 's', os.path.getsize(f) // 1024, 'KB')
def label(im, text, sub='', bar=None):
    src, w, h = im, im.width, im.height + 66; im = Image.new('RGB', (w, h), (20, 22, 26)); im.paste(src, (0, 0)); d = ImageDraw.Draw(im); d.text((24, h - 60), text, font=font(20, True), fill=(235, 240, 245)); d.text((24, h - 32), sub, font=font(15), fill=(165, 176, 188))      # caption strip under the picture
    if bar:      # which version of how many
        i, n = bar
        for k in range(n): d.rounded_rectangle((w - 24 - (n - k) * 34, h - 48, w - 30 - (n - k - 1) * 34, h - 44), 2, fill=(95, 224, 255) if k <= i else (70, 78, 88))
    return im
def cross(a, b, k): return Image.blend(a, b, k)
jobs = sys.argv[1:] or ['evolution', 'link', 'blocked', 'stills']; S = (900, 562)
if 'evolution' in jobs:
    V = [('evo1', 'v1.0.0-rc1', '7 December 2026: first real models, the heads turn toward the partner'), ('evo2', 'v1.0.0', '10 December: panels, consoles, antennas, status lights'), ('evo3', 'v1.1.0', 'Now: round head and gold dish in a curved arm on a slim pedestal')]
    F = [[label(im, t, s, (i, 3)) for im in load(d, S)] for i, (d, t, s) in enumerate(V)]; out, X = [], 5
    for i, f in enumerate(F): g = F[(i + 1) % 3]; out += f[X:-X] + [cross(f[-X + k], g[k], (k + 1) / (X + 1)) for k in range(X)] 
    save('evolution.webp', out, 12, 80)
    for i, (d, _, _) in enumerate(V): Image.open(sorted(glob.glob(os.path.join(M, d, '[0-9]*.png')))[8]).convert('RGB').resize((640, 400), Image.LANCZOS).save(os.path.join(D, f'evolution-{i + 1}.png'), optimize=True)
if 'link' in jobs: save('link.webp', load('link-frames', (1120, 630)), 20, 80)
if 'blocked' in jobs:
    f = load('blocked-frames', (960, 540)); save('blocked.webp', f[:-6] + [cross(f[-6 + k], f[0], (k + 1) / 7) for k in range(6)], 20, 80)
if 'stills' in jobs:
    for n, w in (('pair', 1400), ('tx-3q', 1000), ('rx-3q', 1000), ('tx-lens', 1000), ('rx-dish', 1000)):
        im = Image.open(os.path.join(M, 'stills', n + '.png')).convert('RGB'); im.resize((w, round(im.height * w / im.width)), Image.LANCZOS).save(os.path.join(D, 'tx-rx-pair.png' if n == 'pair' else n + '.png'), optimize=True)
