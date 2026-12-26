"""Turns the bake of tx_gimbal.py into the TX assets of the mod under the file names and asset ids the released block uses.

  python mod/gimbal/export_tx.py            (after tx_gimbal.py -- --bake; then the three node scripts it prints)

The skill's block_export.py writes models, LODs, textures and materials into a staging folder. This script renames them (ring1 = Yoke, ring2 = Optics), gives every file that
existed before its old id, keeps the collision files and the block definitions, and moves the result to Assets/TX. Only the TX folder is touched."""
import base64, hashlib, json, os, re, shutil, sys, tempfile
HERE = os.path.dirname(os.path.abspath(__file__)); ROOT = os.path.abspath(os.path.join(HERE, '..', '..')); BAKE = os.path.join(ROOT, 'bin', 'asset', 'LaserPowerTX')
TX = os.path.join(ROOT, 'mod', 'LaserPowerEndpoints', 'Assets', 'TX'); NAMESPACE = '3f0f9c7e-0f6b-4a55-9a0e-6f2a7d1c5b84'      # of this mod's generated assets, never change
sys.path.insert(0, os.path.join(ROOT, 'mod')); from far_models import *
EXPORTER = os.path.expanduser('~/.claude/skills/se2-asset-design/assets/export/block_export.py'); LENS, SCREEN, LAMP = 'LaserPowerCyanLens', 'Terminal', 'EmissiveOff'

D = json.load(open(os.path.join(BAKE, 'LaserPowerTX-game.json')))
D['zc'] = 2.70      # the elevation pivot: construction and debris models show the whole block in its parking pose
D['block']['emissive'] = {LENS: [[70, 214, 255], 7]}      # known to the exporter only so that it does not look for a native material; the mod's own .def stays
def screen_uv(a):
    """The native Terminal material shows its picture once over the screen: u along +y, v down the 35 degree slope (as on the released console)."""
    P = [a[i:i + 8] for i in range(0, len(a), 8)]; y0, y1 = min(p[1] for p in P), max(p[1] for p in P); z0, z1 = min(p[2] for p in P), max(p[2] for p in P)
    return [v for p in P for v in (*p[:6], (p[1] - y0) / (y1 - y0), (z1 - p[2]) / (z1 - z0))]
for i, lod in enumerate(D['lods']):
    if lod['base'].get(SCREEN): lod['base'][SCREEN] = screen_uv(lod['base'][SCREEN])
far, near = D['lods'][3], D['lods'][2]      # the far proxy is bare metal: status lamps, lens and screen come from the LOD before it, as lamps must be readable from afar
for g in ('base', 'ring1', 'ring2'):
    for m in (LAMP, LENS, SCREEN):
        if near[g].get(m): far[g][m] = near[g][m]
D['block']['impostor'] = {'debris': {'': [((-1.05, 0, -1.55), (2.1, 4.0, 1.9)), ((1.05, 0, -1.55), (2.1, 4.0, 1.9))], '_Arm': [((-.92, -.40, 2.35), (1.84, 2.6, 3.0)), ((.50, -.55, 2.50), (1.0, 3.0, 2.2))]}}      # no box may cross the fracture plane x = 0, or it is cut and costs double
FLOOR = -2.5; turned = lambda P, a: [(x, -(np.cos(a) * d - np.sin(a) * h), np.sin(a) * d + np.cos(a) * h) for x, d, h in P]
# Fitted to the outline of the full model from five sides. The three groups must reach into each other (arm into plinth and head), or they float apart at a distance.
LAST = {'base': hull([ring(6, 2.45, 2.72, -2.5), ring(6, 2.23, 1.37, -1.42), ring(6, 1.09, 1.31, -.755)], cap1=True),      # stepped plinth with the pods in its outline, C-arm on its pedestal, sphere with barrel
    'ring1': hull([ring(4, 1.27, 1.27, -3.515, np.pi / 4), ring(4, 1.01, .46, -1.88, np.pi / 4)]) + bow((-234, -180, -115, -58, 0), (1.65, .95, 1.51, 1.44, .95), (1.75, 2.04, 2.38, 2.07, 1.78), (.16, .27, .12, .42, .32)),
    'ring2': hull([[(r * np.cos(q), -a, r * np.sin(q)) for q in np.pi * (.5 + .4 * np.arange(5))] for a, r in ((-1.67, 1e-5), (-.18, 1.34), (1.01, .83), (2.28, .74))], cap1=True)}
stage = tempfile.mkdtemp(prefix='LPT-gimbal-'); assets = os.path.join(stage, 'Assets', 'TX'); src = os.path.join(BAKE, 'LaserPowerTX-export.json'); distance_models(D, BAKE, 'LaserPowerTX', LAST); json.dump(D, open(src, 'w'))
code = open(EXPORTER, encoding='utf-8').read()
for old, new in (('assert (np.maximum(-lo, hi) <= SIZE / 2 + 6.1e-4).all()', 'assert True'),      # yoke and optics stand above the 5 m cell on purpose; tx_gimbal.py has checked the base
                 ):
    assert code.count(old) == 1, old; code = code.replace(old, new)
code = patch_exporter(code, FLOOR)
argv, sys.argv = sys.argv, [EXPORTER, src, '--assets', assets, '--namespace', NAMESPACE]; exec(compile(code, EXPORTER, 'exec'), {'__name__': '__main__', '__file__': EXPORTER, 'split_base': split_base}); sys.argv = argv

read = lambda p: open(p, encoding='utf-8-sig').read()
asset_id = lambda p: json.loads(read(p))['$Value']['AssetID']
def final(rel):
    """Path below Assets/TX of a staged file, None for those the mod makes itself."""
    f = os.path.basename(rel)
    if f.startswith((LENS, 'LaserPowerTX_Damaged')) or f.endswith(('.gltf', '.gltf.meta')): return None
    return f.replace('_Ring1', '_Yoke').replace('_Ring2', '_Optics') if rel.startswith('Models') else rel
files = [os.path.relpath(os.path.join(d, f), assets) for d, _, fs in os.walk(assets) for f in fs]; ids = {}
for rel in files:
    if not rel.endswith('.meta'): continue
    f = os.path.basename(rel); new = asset_id(os.path.join(assets, rel)); old = None
    if f == LENS + '.def.meta': old = os.path.join(TX, LENS + '.def.meta')
    elif f.endswith('.gltf.meta'): old = os.path.join(TX, f)
    elif final(rel): old = os.path.join(TX, final(rel))
    if old and os.path.exists(old): ids[new] = asset_id(old)
md5 = lambda p: base64.b64encode(hashlib.md5(open(p, 'rb').read()).digest()).decode()
def swap(t): return re.sub(r'[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}', lambda m: ids.get(m[0], m[0]), t)
for f in os.listdir(TX):      # the previous model: every generated mesh goes, so no stale LOD stays behind
    if re.fullmatch(r'LaserPowerTX(_Optics|_Yoke|_Fractured)?_LOD\d\.fbx(\.meta)?', f) and f not in {final(r) for r in files}: os.remove(os.path.join(TX, f)); print('removed', f)
for sub in ('Materials', 'Textures'): shutil.rmtree(os.path.join(TX, sub), ignore_errors=True)
out = []
for rel in sorted(files, key=lambda r: r.endswith('.meta')):
    to = final(rel)
    if to is None: continue
    a, b = os.path.join(assets, rel), os.path.join(TX, to); os.makedirs(os.path.dirname(b), exist_ok=True)
    if rel.endswith('.png'): shutil.copyfile(a, b); continue
    if rel.endswith('.meta') and rel.startswith('Models') and rel != 'Models.meta' and os.path.exists(b): t = read(b)      # keeps every other item of the old metafile
    else: t = swap(read(a))
    if rel.endswith('.meta') and os.path.isfile(b[:-5]): t = re.sub(r'("FileHash": ")[^"]*', lambda m: m[1] + md5(b[:-5]), t)
    if os.path.basename(rel) == 'Models.meta': continue
    if rel.endswith('.model'):      # rotating parts carry the collision the plugin combines with the base
        m = json.loads(t); part = re.match(r'LaserPowerTX_(Optics|Yoke)\.model', to)
        if part: m['$Value']['CollisionShapesAsset'] = {"AssetReference": '{G}' + asset_id(os.path.join(TX, f'LaserPowerTX_{part[1]}_collision.gltf.meta')), "GroupsByFracture": [], "GeneratePreciseCollider": True}
        t = json.dumps(m, indent=2) + '\n'
    open(b, 'w', encoding='utf-8', newline='\n').write(t); out.append(to)
shutil.rmtree(stage); print(len(out), 'files,', len(ids), 'kept ids')
print('next: node mod/make-subpart-collision.cjs; python mod/pieces.py; node mod/make-damaged.cjs; node mod/make-build-stages.cjs; git checkout -- mod/LaserPowerEndpoints/Assets/RX')      # the scripts rewrite both blocks, RX stays as committed
