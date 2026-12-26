# Pictures and animation frames of the README, rendered from the exported game files with their final textures.
#   blender -b --factory-startup --python-exit-code 1 --python media.py -- JOB [--assets DIR] [--out DIR] [--test]
# JOB: evo (both blocks of one version, swinging), stills, link and blocked (plates for beam.mjs).
# --assets: Assets folder of the version (default: the working copy). --test: three frames only. frames.py joins the frames, make.sh runs everything.
# World: metres, z up. TX centre at the origin, RX 6 m to the right (link, blocked: 11 m along -y).
import bpy, json, math, os, sys
import numpy as np
from mathutils import Matrix, Vector
A = sys.argv[sys.argv.index('--') + 1:]; JOB = A[0]; opt = lambda k, d=None: A[A.index(k) + 1] if k in A else d; TEST = '--test' in A
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.abspath(os.path.join(HERE, '..', '..')); ASSETS = os.path.abspath(opt('--assets', os.path.join(ROOT, 'mod', 'LaserPowerEndpoints', 'Assets')))
OUT = os.path.abspath(opt('--out', os.path.join(ROOT, 'bin', 'media', JOB))); os.makedirs(OUT, exist_ok=True)
RENDER = os.path.expanduser('~/.claude/skills/se2-asset-design/scripts/render_asset.py'); code = open(RENDER, encoding='utf-8').read(); cut = "for n in [v for v in opt('--views'"; assert code.count(cut) == 1; code = code[:code.index(cut)]
BEAM = JOB in ('link', 'blocked'); GAP = 11.0; X = 0 if BEAM else 6.0; Y = -GAP if BEAM else 0
def model(r, n=''): return os.path.join(ASSETS, r, f'LaserPower{r}{n}.model')
sys.argv = ['x', '--', '--color', '0,0,.85', '--assets', ASSETS]; first = True; files = []
for r, x, y, z0 in (('TX', 0, 0, 0), ('RX', X, Y, -1.25)):
    names = ['', '_Yoke', '_Optics']
    for n in names:
        f = model(r, n)
        if not os.path.exists(f): continue
        files.append((r, n)); sys.argv += ['--model', f] if first else ['--part', f'{f}@{x},{y},{(z0 if n in ("", "_Fractured") else 2.70)}']; first = False
G = {'__name__': '__main__', '__file__': RENDER}; exec(compile(code, RENDER, 'exec'), G); sc, cam, RIG, parts, objs, material = (G[k] for k in ('sc', 'cam', 'RIG', 'parts', 'objs', 'material'))
sc.cycles.samples = int(opt('--samples', 48)); sc.cycles.transparent_max_bounces = sc.cycles.max_bounces = 256; IDS = G['IDS']

# one record per mesh object: block, model, group (name of the broken piece)
info, i = [], 0
for (r, n), a in zip(files, parts):
    for g in a.lods[0]: ex = str(g['props'].get('extra', '')); info.append(dict(names=[g['mats'][q] for q in sorted({min(int(v), len(g['mats']) - 1) for v in np.unique(g['M'])})], o=objs[i], r=r, n=n, g=ex.split('"GROUP", "KString", "", "U", "')[1].split('"')[0] if '"GROUP"' in ex else '', a=a)); i += 1
assert i == len(objs)
class Ref:      # a material by its id, for swaps the game makes by code or by construction step
    mat = {}
    @staticmethod
    def of(guid): a = info[0]['a']; name = 'swap-' + guid; a.mat[name] = guid; return material(a, name)
# Lamps glow by a constant in their texture preset, which render_asset.py does not show: plain light of the same colour instead (LaserPowerCyanLens, EmissiveGreen, LaserPowerAmber).
LAMP = dict(cyan=(27, 211, 248), green=(40, 255, 70), amber=(255, 170, 0)); OFF, LENS = 'd2648963-ef2b-442d-af7b-ee3d79dad677', '417793f6-0053-418a-a615-374fc2b698af'
def glow(c):
    m = bpy.data.materials.get('lamp-' + c)
    if m: return m
    m = bpy.data.materials.new('lamp-' + c); nt = m.node_tree; nt.nodes.clear(); o, e = nt.nodes.new('ShaderNodeOutputMaterial'), nt.nodes.new('ShaderNodeEmission'); e.inputs[0].default_value = (*[(v / 255) ** 2.2 for v in LAMP[c]], 1); e.inputs[1].default_value = 1.6 if BEAM else 7; nt.links.new(e.outputs[0], o.inputs[0]); return m
is_ = lambda m, g: m and m.name.split('.')[0] == g
lamps = [(d['o'], j) for d in info for j, m in enumerate(d['o'].data.materials) if is_(m, OFF)]; print('LAMPS', len(lamps))
for d in info:      # the lens of the older transmitters is a lamp too
    for j, m in enumerate(d['o'].data.materials):
        if is_(m, LENS): d['o'].data.materials[j] = glow('cyan')
def light(c):
    for o, j in lamps: o.data.materials[j] = glow(c)
# every block turns about its own axis
hub = {}
for r, x, y in (('TX', 0, 0), ('RX', X, Y)): e = bpy.data.objects.new(r, None); e.location = (x, y, 0); sc.collection.objects.link(e); hub[r] = e
bpy.context.view_layer.update()
for d in info: d['M'] = d['o'].matrix_world.copy()
def place(d, W): d['o'].matrix_world = W @ d['M']
def about(p, R): p = Vector(p); return Matrix.Translation(p) @ R.to_4x4() @ Matrix.Translation(-p)
def spin(r, deg): p = hub[r].location; return about(p, Matrix.Rotation(math.radians(deg), 4, 'Z'))
def aim(pos, look, lens=None, fov=None, light_az=None):
    p, t = Vector(pos), Vector(look); cam.location = p; cam.rotation_euler = (t - p).to_track_quat('-Z', 'Y').to_euler(); cam.data.type = 'PERSP'; cam.data.clip_start = .02; cam.data.clip_end = 500
    if fov: cam.data.sensor_fit = 'VERTICAL'; cam.data.angle = math.radians(fov)
    if lens: cam.data.lens = lens
    d = p - t; RIG.rotation_euler = (0, 0, math.atan2(d.x, -d.y) + .19)
def polar(t, az, el, dist): a, e = math.radians(az), math.radians(el); return Vector(t) + Vector((math.sin(a) * math.cos(e), -math.cos(a) * math.cos(e), math.sin(e))) * dist
def shoot(name, w, h): sc.render.resolution_x, sc.render.resolution_y = w, h; sc.render.filepath = os.path.join(OUT, name + '.png'); bpy.ops.render.render(write_still=True); print('FRAME', name, flush=True)
def frames(n): return [0, n // 2, n - 1] if TEST else range(n)
ease = lambda x: (lambda q: q * q * (3 - 2 * q))(min(1., max(0., x)))
MIDDLE = (X / 2, 0, .95); EL, DIST = 19, 27; TURN = dict(TX=30, RX=152)      # RX is shown from the side its dish opens to

if JOB == 'evo':      # the same swing for every version, so that the crossfade in frames.py fits
    light('cyan'); aim(polar(MIDDLE, 0, EL, 28), MIDDLE, 72)
    for k in frames(30):
        q = -64 + 72 * k / 29
        for d in info: place(d, spin(d['r'], -q - 28 + (180 if d['r'] == 'RX' else 0)))
        shoot(f'{k:03d}', 960, 600)
if JOB == 'stills':
    light('cyan')
    aim(polar(MIDDLE, 0, EL, DIST), MIDDLE, 72); [place(d, spin(d['r'], TURN[d['r']])) for d in info]; sc.cycles.samples = 128; shoot('pair', 1600, 1000)
    def one(r, name, az, el, look, dist, lens, w, h):
        for d in info: d['o'].hide_render = d['r'] != r; place(d, Matrix())
        t = Vector(look) + hub[r].location; aim(polar(t, az, el, dist), t, lens); shoot(name, w, h)
    one('TX', 'tx-3q', -30, 14, (0, 0, .75), 21, 85, 1000, 1240); one('RX', 'rx-3q', 148, 20, (0, 0, .85), 22, 85, 1000, 1240)
    if not TEST: one('TX', 'tx-lens', -34, 8, (0, -.9, 2.7), 7.5, 70, 1200, 800); one('RX', 'rx-dish', 155, 34, (0, 0, 2.9), 12.5, 70, 1200, 800)
if BEAM:      # light plates in the format of concepts/laser-vfx (its engine.js draws the beam over them): sunlit picture, one per endpoint light, depth
    import OpenImageIO as oiio
    W_, H_ = 1280, 720; Vw = dict(pos=[14.6, -6.6, 3.9], look=[0, -5.35, .95], fov=41, gap=GAP); json.dump(Vw, open(os.path.join(OUT, 'view.json'), 'w'))
    for o in RIG.children: bpy.data.objects.remove(o)
    sc.render.film_transparent = True; sc.view_layers[0].use_pass_z = True; s = sc.render.image_settings; s.media_type = 'MULTI_LAYER_IMAGE'; s.file_format = 'OPEN_EXR_MULTILAYER'; s.color_depth = '32'; sc.render.resolution_x, sc.render.resolution_y = W_, H_
    w = bpy.data.worlds.new('W2'); sc.world = w; w.use_nodes = True; BG = w.node_tree.nodes['Background']; BG.inputs[0].default_value = (.35, .5, .7, 1)
    sun = bpy.data.objects.new('Sun', bpy.data.lights.new('Sun', 'SUN')); sun.data.angle = .009; sun.rotation_euler = Vector((-.62, .35, -.62)).to_track_quat('-Z', 'Y').to_euler(); sc.collection.objects.link(sun)
    def plain(name, c, ro, me): m = bpy.data.materials.new(name); m.use_nodes = True; b = m.node_tree.nodes['Principled BSDF']; b.inputs['Base Color'].default_value = (*c, 1); b.inputs['Roughness'].default_value = ro; b.inputs['Metallic'].default_value = me; return m
    deck = plain('Deck', (.05, .055, .062), .55, .2)
    for y in (0, -GAP): me = bpy.data.meshes.new('Deck'); me.from_pydata([(-3.75, y - 3.75, -2.501), (3.75, y - 3.75, -2.501), (3.75, y + 3.75, -2.501), (-3.75, y + 3.75, -2.501)], [], [(0, 1, 2, 3)]); me.materials.append(deck); sc.collection.objects.link(bpy.data.objects.new('Deck', me))
    bpy.ops.mesh.primitive_cube_add(size=2.494); wall = bpy.context.object; k = wall.modifiers.new('b', 'BEVEL'); k.width = .05; k.segments = 3; wall.data.materials.append(plain('Armour', (.20, .21, .22), .5, 0)); wall.hide_render = True
    L = {}
    for n, y, c in (('tx', -2.024, (.55, .9, 1)), ('rx', -(GAP - .118), (.12, .65, 1))): l = bpy.data.lights.new(n, 'POINT'); l.color = c; l.shadow_soft_size = .03; l.use_shadow = False; o = bpy.data.objects.new(n, l); o.location = (0, y, 2.70); o.visible_camera = o.visible_glossy = False; sc.collection.objects.link(o); L[n] = l
    aim(Vw['pos'], Vw['look'], fov=Vw['fov']); clear = bpy.data.materials.new('clear'); nt = clear.node_tree; nt.nodes.clear(); o_ = nt.nodes.new('ShaderNodeOutputMaterial'); t_ = nt.nodes.new('ShaderNodeBsdfTransparent'); nt.links.new(t_.outputs[0], o_.inputs[0])
    glass = [(d['o'], j, m) for d in info for j, m in enumerate(d['o'].data.materials) if m and any(n.type == 'BSDF_TRANSPARENT' for n in m.node_tree.nodes)]
    def exr():
        p = os.path.join(OUT, '_tmp.exr'); sc.render.filepath = p; bpy.ops.render.render(write_still=True); f = oiio.ImageInput.open(p); names, part, i = [], [], 0
        while f.seek_subimage(i, 0): sp = f.spec(); names += [f'{sp.getattribute("name") or ""}.{n}' for n in sp.channelnames]; part.append(np.asarray(f.read_image(i, 0, 0, sp.nchannels, 'float')).reshape(H_, W_, -1)); i += 1
        f.close(); os.remove(p); px = np.concatenate(part, -1); find = lambda t: next(i for i, n in enumerate(names) if t(n)); return px[..., [find(lambda n: 'Combined' in n and n.endswith('.' + k)) for k in 'RGBA']], px[..., find(lambda n: 'Depth' in n)]
    def save(name, px): im = bpy.data.images.new(name, W_, H_, alpha=False); im.colorspace_settings.name = 'Non-Color'; q = np.ones((H_, W_, 4), np.float32); q[..., :3] = px[::-1]; im.pixels.foreach_set(q.ravel()); im.filepath_raw = os.path.join(OUT, name + '.png'); im.file_format = 'PNG'; im.save(); bpy.data.images.remove(im); print('PLATE', name, flush=True)
    def plate(name, kinds):
        a = None
        for kind in kinds:
            sun.data.energy = 3.0 if kind == 'base' else 0; BG.inputs[1].default_value = .10 if kind == 'base' else 0
            for n, l in L.items(): l.energy = 260 if n == kind else 0
            rgb, _ = exr(); save(f'{name}_{kind}', np.clip(rgb[..., :3] * (4 if kind == 'base' else 3) / 6, 0, 1) ** (1 / 2.2)); a = rgb[..., 3] if kind == 'base' else a
        for o, j, m in glass: o.data.materials[j] = clear
        s_, sc.cycles.samples = sc.cycles.samples, 1; z = exr()[1]; sc.cycles.samples = s_
        for o, j, m in glass: o.data.materials[j] = m
        q = np.round(np.where((z > .5) & (z < 1e4) & (a > .5), .5 / np.maximum(z, .5), 0) * 65535); save(f'{name}_z', np.stack([q // 256 / 255, q % 256 / 255, a], -1))
    R0 = {'TX': 72, 'RX': -66}      # where the parked heads look, away from the partner
    def pose(q):      # q 0 parked .. 1 on target; both heads turn at 30 degrees per second, as in the game
        T = 2.5 * q * 30
        for d in info:
            r, n = d['r'], d['n']; p = hub[r].location + Vector((0, 0, 2.70)); B = spin(r, R0[r]); yaw = R0[r] - math.copysign(min(abs(R0[r]), T), R0[r]); tilt = min(74.53, T) if r == 'RX' else 0
            place(d, B if n == '' else spin(r, yaw) @ (about(p, Matrix.Rotation(math.radians(-tilt), 4, 'X')) if n == '_Optics' else Matrix()))
    if JOB == 'link':
        light('cyan')
        for k in frames(51): pose(k / 50); plate(f'turn{k:03d}', ['base'])
        pose(1); plate('ready', ['base', 'tx', 'rx']); light('green'); plate('on', ['base', 'tx', 'rx'])
    else:
        pose(1); wall.hide_render = False; light('green'); N = 16
        for k in frames(N): wall.location = (0, -6.2, 8.6 - 6.6 * k / (N - 1)); plate(f'fall{k:03d}', ['base', 'tx', 'rx'])
        light('amber'); plate('stop', ['base', 'tx', 'rx'])
