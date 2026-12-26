# python sheet.py OUT COLUMNS WIDTH HEIGHT FILES... : contact sheet, to look at many frames at once.
import sys; from PIL import Image
out, c, w, h = sys.argv[1], *map(int, sys.argv[2:5]); fs = sys.argv[5:]; W = Image.new('RGB', (c * w, -(-len(fs) // c) * h))
for i, f in enumerate(fs): im = Image.open(f).convert('RGB'); im.thumbnail((w, h)); W.paste(im, (i % c * w, i // c * h))
W.save(out)
