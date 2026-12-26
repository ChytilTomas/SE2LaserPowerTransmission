"""Build-menu icon of the RX, rendered from the exported game files: python mod/collector/icon.py [out.png]      (default: the mod's LaserPowerRX_Icon.png; its .meta keeps the id)
Runs mod/gimbal/icon.py with the RX names, pivot height and framing."""
import os
HERE = os.path.dirname(os.path.abspath(__file__)); GIMBAL = os.path.join(HERE, '..', 'gimbal', 'icon.py'); code = open(GIMBAL, encoding='utf-8').read()
for a, b, n in (('LaserPowerTX', 'LaserPowerRX', 6), ("'Assets', 'TX')", "'Assets', 'RX')", 1), ('@0,0,2.70', '@0,0,3.95', 2), ("'0,-.2,.9,-34,16,22'", "'0,0,2.1,146,30,22'", 1)): assert code.count(a) == n, (code.count(a), a); code = code.replace(a, b)
exec(compile(code, GIMBAL, 'exec'), {'__name__': '__main__', '__file__': os.path.abspath(__file__)})
