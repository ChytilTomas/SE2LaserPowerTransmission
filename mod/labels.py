"""Lettering of both blocks: letters cut out of thin plates with the game's own sticker state, so the plate below them shows through and there is no background to match.

  blender -b --factory-startup --python mod/labels.py      writes labels.json, the letter outlines in Blender's font (only after a change of LABELS)

kit_tx.py places the plates, far_models.py draws the texture."""
import json, os
FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'labels.json'); W, ROW, PAD = 2048, 256, 24
LABELS = {'OPTICAL HEAD': (63, 64, 66), 'LINK POWER': (63, 64, 66), 'CONVERTER': (63, 64, 66), 'C-ARM CARRIAGE': (63, 64, 66)}      # sRGB, readable on the white the blocks start in
def place(s):
    """Row, scale in pixels per letter height, and left bottom corner of a label on the atlas."""
    T = json.load(open(FILE))[s]; xs, ys = T[0::2], T[1::2]; k = min((W - 2 * PAD) / (max(xs) - min(xs)), (ROW - 2 * PAD) / (max(ys) - min(ys))); return list(LABELS).index(s), k, min(xs), min(ys), max(xs), max(ys), T
def plate(s):
    """Corners of the plate in letter heights and on the atlas: ((x0, y0, u0, v0), (x1, y1, u1, v1))."""
    i, k, x0, y0, x1, y1, _ = place(s); e = PAD * .75; H = ROW * len(LABELS); top = i * ROW + PAD
    return (x0 - e / k, y0 - e / k, (PAD - e) / W, 1 - (top + (y1 - y0) * k + e) / H), (x1 + e / k, y1 + e / k, (PAD + (x1 - x0) * k + e) / W, 1 - (top - e) / H)
def draw():
    """Colour and opacity. The game cuts at .5, so the opacity is a ramp over the outline: it stays a clean line when enlarged."""
    from PIL import Image, ImageDraw, ImageFilter
    n = 4; H = ROW * len(LABELS); c, a = Image.new('RGB', (W, H)), Image.new('L', (W * n, H * n)); d = ImageDraw.Draw(a)
    for s, rgb in LABELS.items():
        i, k, x0, y0, x1, y1, T = place(s); top = i * ROW + PAD; c.paste(rgb, (0, i * ROW, W, (i + 1) * ROW))
        P = [((PAD + (x - x0) * k) * n, (top + (y1 - y) * k) * n) for x, y in zip(T[0::2], T[1::2])]
        for t in range(0, len(P), 3): d.polygon(P[t:t + 3], fill=255)
    return c, a.filter(ImageFilter.GaussianBlur(2 * n)).resize((W, H), Image.BOX)
if __name__ == '__main__':
    import bpy
    out = {}
    for s in LABELS:
        cu = bpy.data.curves.new('t', 'FONT'); cu.body = s; cu.size = 1; cu.align_x = cu.align_y = 'CENTER'; cu.resolution_u = 6; ob = bpy.data.objects.new('t', cu); bpy.context.scene.collection.objects.link(ob)
        me = bpy.data.meshes.new_from_object(ob.evaluated_get(bpy.context.evaluated_depsgraph_get())); me.calc_loop_triangles(); out[s] = [round(q, 4) for t in me.loop_triangles for v in t.vertices for q in me.vertices[v].co[:2]]
    json.dump(out, open(FILE, 'w')); print('labels', {k: len(v) // 6 for k, v in out.items()})
