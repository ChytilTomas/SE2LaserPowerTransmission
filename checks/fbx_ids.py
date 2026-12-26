"""Every mesh, node and material in an exported FBX needs its own id: a shared id makes the SDK lose a part without a warning.  python checks/fbx_ids.py <Assets folder>"""
import collections, pathlib, re, sys
bad = 0; files = sorted(pathlib.Path(sys.argv[1]).rglob('*.fbx'))
for f in files:
    twice = [i for i, n in collections.Counter(re.findall(r'^\s*(?:Geometry|Model|Material): (\d+),', f.read_text(errors='replace'), re.M)).items() if n > 1]
    if twice: bad += 1; print('FAIL', f.name, 'ids used twice:', twice)
print(f'{len(files)} files, {bad} with shared ids'); sys.exit(bool(bad or not files))
