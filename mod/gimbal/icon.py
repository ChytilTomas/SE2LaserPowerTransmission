"""Build-menu icon of the TX, rendered from the exported game files: python mod/gimbal/icon.py [out.png]      (default: the mod's LaserPowerTX_Icon.png; its .meta keeps the id)"""
import os, subprocess, sys
HERE = os.path.dirname(os.path.abspath(__file__)); TX = os.path.join(HERE, '..', 'LaserPowerEndpoints', 'Assets', 'TX'); RENDER = os.path.expanduser('~/.claude/skills/se2-asset-design/scripts/render_asset.py')
RAW = os.path.abspath(os.path.join(HERE, '..', '..', 'bin', 'asset', 'LaserPowerTX', 'previews'))
if '--python' not in sys.argv:
    import base64, hashlib, re
    from PIL import Image
    subprocess.run(['C:/Program Files/Blender Foundation/Blender 5.3/blender.exe', '-b', '--factory-startup', '--python-exit-code', '1', '--python', os.path.abspath(__file__)], check=True, stdout=subprocess.DEVNULL)
    im = Image.open(os.path.join(RAW, 'icon-at1.png')).convert('RGBA'); im = im.crop(im.getchannel('A').point(lambda a: 255 * (a > 8)).getbbox()); k = 184 / max(im.size); im = im.resize((round(im.width * k), round(im.height * k)), Image.LANCZOS)
    out = Image.new('RGBA', (200, 200)); out.paste(im, ((200 - im.width) // 2, (200 - im.height) // 2)); path = sys.argv[1] if len(sys.argv) > 1 else os.path.join(TX, 'LaserPowerTX_Icon.png'); out.save(path)
    if os.path.exists(path + '.meta'):
        t = open(path + '.meta', encoding='utf-8-sig').read(); open(path + '.meta', 'w', encoding='utf-8', newline='\n').write(re.sub(r'("FileHash": ")[^"]*', lambda m: m[1] + base64.b64encode(hashlib.md5(open(path, 'rb').read()).digest()).decode(), t))
    print('wrote', path)
else:
    m = lambda n: os.path.abspath(os.path.join(TX, n + '.model')); code = open(RENDER, encoding='utf-8').read(); a = "sc.view_settings.exposure = -1.5"; assert code.count(a) == 1
    code = code.replace(a, "sc.view_settings.exposure = .35; sc.render.film_transparent = True; sc.render.image_settings.color_mode = 'RGBA'")
    a = "VIEWS = {"; assert code.count(a) == 1      # status lamps lit, as on a linked transmitter
    code = code.replace(a, '''for a_ in parts:
    mm = bpy.data.materials.get(f"{a_.mat.get('EmissiveOff')}")
    if mm and not mm.get('icon'): mm['icon'] = 1; nt = mm.node_tree; nt.nodes.clear(); e_ = nt.nodes.new('ShaderNodeEmission'); e_.inputs[0].default_value = (.12, .75, 1, 1); e_.inputs[1].default_value = 4; nt.links.new(e_.outputs[0], nt.nodes.new('ShaderNodeOutputMaterial').inputs[0])
''' + a)
    sys.argv = ['render_asset.py', '--', '--model', m('LaserPowerTX'), '--part', m('LaserPowerTX_Yoke') + '@0,0,2.70', '--part', m('LaserPowerTX_Optics') + '@0,0,2.70', '--out', RAW, '--prefix', 'icon-', '--at', '0,-.2,.9,-34,16,22']
    exec(compile(code, RENDER, 'exec'), {'__name__': '__main__', '__file__': RENDER})
