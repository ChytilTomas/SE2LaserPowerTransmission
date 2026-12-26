# python preview.py : README.md and the release notes as local pages that look like GitHub's, bin/media/github-preview.html and release-preview.html. Nothing is sent anywhere.
# Knows the Markdown these two files use: headings, lists with continued lines, tables, code, links, pictures, HTML blocks.
import base64, html, os, re, subprocess
R = os.path.abspath(os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..')); O = os.path.join(R, 'bin', 'media')
def inline(t):
    keep = []; hold = lambda s: (keep.append(s), f'\0{len(keep) - 1}\0')[1]
    t = re.sub(r'`([^`]+)`', lambda m: hold('<code>' + html.escape(m[1], False) + '</code>'), t); t = re.sub(r'</?(?:img|br|p|a|b|sub)\b[^>]*>', lambda m: hold(m[0]), t); t = html.escape(t, False)
    t = re.sub(r'\[([^\]]+)\]\(([^)]+)\)', lambda m: f'<a href="{m[2]}">{m[1]}</a>', t); t = re.sub(r'\*\*(.+?)\*\*', r'<strong>\1</strong>', t); t = re.sub(r'(?<![\w*])\*(?!\s)(.+?)(?<!\s)\*(?![\w*])', r'<em>\1</em>', t)
    while '\0' in t: t = re.sub('\0(\\d+)\0', lambda m: keep[int(m[1])], t)
    return t
def md(text):
    L = text.replace('\r\n', '\n').split('\n'); out, i = [], 0; item = re.compile(r'^(\s*)([-*]|\d+\.) (.*)')
    def lst(ind):
        nonlocal i; kind = 'ol' if item.match(L[i])[2][0].isdigit() else 'ul'; s = f'<{kind}>'
        while i < len(L) and (m := item.match(L[i])) and len(m[1]) == ind:
            body = [m[3]]; i += 1; sub = ''
            while i < len(L) and L[i].strip():
                n = item.match(L[i])
                if n and len(n[1]) > ind: sub += lst(len(n[1])); continue
                if n: break
                body.append(L[i].strip()); i += 1
            s += f'<li>{inline(" ".join(body))}{sub}</li>'
        return s + f'</{kind}>'
    while i < len(L):
        l = L[i]
        if not l.strip(): i += 1
        elif l.startswith('```'):
            i += 1; c = []
            while not L[i].startswith('```'): c.append(L[i]); i += 1
            i += 1; out.append('<pre><code>' + html.escape('\n'.join(c), False) + '</code></pre>')
        elif m := re.match(r'^(#+) (.*)', l): k = len(m[1]); a = re.sub(r'[^\w\- ]', '', m[2].lower()).replace(' ', '-'); out.append(f'<h{k} id="{a}">{inline(m[2])}</h{k}>'); i += 1
        elif l.startswith('|') and re.match(r'^\|[\s:|-]+\|$', L[i + 1]):
            cells = lambda r: [c.strip() for c in r.strip().strip('|').split('|')]; al = ['center' if c[0] == c[-1] == ':' else 'right' if c[-1] == ':' else 'left' for c in cells(L[i + 1])]; row = lambda r, t: '<tr>' + ''.join(f'<{t} style="text-align:{a}">{inline(c)}</{t}>' for a, c in zip(al, cells(r))) + '</tr>'; s = '<table><thead>' + row(l, 'th') + '</thead><tbody>'; i += 2
            while i < len(L) and L[i].startswith('|'): s += row(L[i], 'td'); i += 1
            out.append(s + '</tbody></table>')
        elif item.match(l): out.append(lst(len(item.match(l)[1])))
        elif re.match(r'^<(p|div|table)\b', l):
            b = []
            while i < len(L) and L[i].strip(): b.append(L[i]); i += 1
            out.append('\n'.join(b))
        else:
            b = []
            while i < len(L) and L[i].strip() and not re.match(r'^(#+ |```|\||<p)', L[i]) and not (b and item.match(L[i])): b.append(L[i].strip()); i += 1
            out.append('<p>' + inline(' '.join(b)) + '</p>')
    return '\n'.join(out)
CSS = '''*{box-sizing:border-box}body{margin:0;background:#fff;color:#1f2328;font:16px/1.5 -apple-system,"Segoe UI","Noto Sans",Helvetica,Arial,sans-serif}a{color:#0969da;text-decoration:none}a:hover{text-decoration:underline}
.top{background:#f6f8fa;border-bottom:1px solid #d1d9e0;padding:16px 32px}.top b{font-size:20px;font-weight:400}.top strong{font-weight:600}.tag{border:1px solid #d1d9e0;border-radius:2em;font-size:12px;padding:1px 8px;color:#59636e;margin-left:6px;vertical-align:2px}
.note{background:#fff8c5;border-bottom:1px solid #d4a72c66;padding:8px 32px;font-size:14px}.wrap{max-width:1280px;margin:0 auto;padding:24px 32px;display:grid;grid-template-columns:minmax(0,1fr) 296px;gap:24px}.wrap.one{grid-template-columns:minmax(0,1fr);max-width:1012px}
.files,.box{border:1px solid #d1d9e0;border-radius:6px;margin-bottom:16px;overflow:hidden}.files div{display:flex;gap:10px;padding:7px 16px;font-size:14px;border-top:1px solid #d1d9e0}.files div:first-child{background:#f6f8fa;border:0}.files svg{flex:none;margin-top:3px}.tab{padding:12px 16px;border-bottom:1px solid #d1d9e0;font-size:14px;font-weight:600}
.md{padding:32px;overflow-wrap:break-word}.md h1,.md h2{border-bottom:1px solid #d1d9e0b3;padding-bottom:.3em}.md h1{font-size:2em;margin:0 0 16px}.md h2{font-size:1.5em}.md h3{font-size:1.25em}.md h2,.md h3{margin:24px 0 16px;line-height:1.25}.md p,.md ul,.md ol,.md table,.md pre{margin:0 0 16px}.md ul,.md ol{padding-left:2em}.md li+li{margin-top:.25em}
.md img{max-width:100%;height:auto}.md table{border-collapse:collapse;display:block;width:max-content;max-width:100%;overflow:auto}.md th,.md td{border:1px solid #d1d9e0;padding:6px 13px}.md tbody tr:nth-child(2n){background:#f6f8fa}.md code{background:#818b981f;border-radius:6px;padding:.2em .4em;font:85% ui-monospace,Consolas,monospace}.md pre{background:#f6f8fa;border-radius:6px;padding:16px;overflow:auto}.md pre code{background:none;padding:0}
.side h3{font-size:16px;margin:0 0 12px}.side section{border-bottom:1px solid #d1d9e0;padding-bottom:16px;margin-bottom:16px;font-size:14px}.topic{display:inline-block;background:#ddf4ff;color:#0969da;border-radius:2em;padding:2px 10px;font-size:12px;font-weight:500;margin:0 4px 6px 0}.latest{color:#1a7f37;border-color:#1a7f37}.muted{color:#59636e}
@media(max-width:900px){.wrap{grid-template-columns:minmax(0,1fr);padding:16px}.md{padding:16px}.top,.note{padding-left:16px;padding-right:16px}}
@media(prefers-color-scheme:dark){body{background:#0d1117;color:#f0f6fc}a{color:#4493f8}.top,.files div:first-child,.md pre,.md tbody tr:nth-child(2n){background:#151b23}.top,.files,.files div,.box,.tab,.md th,.md td,.side section,.tag{border-color:#3d444d}.md h1,.md h2{border-color:#3d444db3}.note{background:#3a2d10;border-color:#694d1a}.topic{background:#121d2f;color:#4493f8}.muted,.tag{color:#9198a1}.latest{color:#3fb950;border-color:#3fb950}}'''
DIR = '<svg width="16" height="16" viewBox="0 0 16 16" fill="#54aeff"><path d="M1.75 2A1.75 1.75 0 0 0 0 3.75v8.5C0 13.2.8 14 1.75 14h12.5A1.75 1.75 0 0 0 16 12.25v-6.5A1.75 1.75 0 0 0 14.25 4H7.5L6.2 2.5A1.5 1.5 0 0 0 5.1 2z"/></svg>'; DOC = '<svg width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="#59636e" stroke-width="1.4"><path d="M3 1.7h6l4 4v8.6H3zM9 1.7v4h4"/></svg>'
def page(title, body, one=False): return f'<!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>{title}</title><style>{CSS}</style><div class="note">Local preview. Nothing is published; GitHub\'s own page can differ in small details.</div><div class="top"><b><a href="github-preview.html">ChytilTomas</a> / <strong><a href="github-preview.html">SE2LaserPowerTransmission</a></strong></b><span class="tag">Public</span></div><div class="wrap{" one" if one else ""}">{body}</div></html>'
def data(m): f = os.path.join(R, m[1]); return f'src="data:image/{m[1][-4:].strip(".")};base64,{base64.b64encode(open(f, "rb").read()).decode()}"' if os.path.exists(f) else m[0]      # the pictures travel inside the page
def local(h): return re.sub(r'src="(docs/[^"]+)"', data, h).replace('href="../../releases"', 'href="release-preview.html"').replace('href="https://github.com/ChytilTomas/SE2LaserPowerTransmission#readme"', 'href="github-preview.html"')
if __name__ == '__main__':
    hide = re.compile(r'^(AGENTS|CLAUDE|BatteryTransfer|\.claude|\.mcp)'); tree = [l.split('\t') for l in subprocess.run(['git', '-C', R, 'ls-tree', 'HEAD'], capture_output=True, text=True).stdout.strip().split('\n')]; rows = sorted(((m.split()[1] != 'tree', n) for m, n in tree if not hide.match(n)), key=lambda x: (x[0], x[1].lower()))
    size = os.path.getsize(os.path.join(R, 'dist', 'LaserPowerTransmission-v1.1.0.zip')) / 2 ** 20; readme = local(md(open(os.path.join(R, 'README.md'), encoding='utf-8').read())); notes = local(md(open(os.path.join(R, 'release', 'RELEASE_NOTES_v1.1.0.md'), encoding='utf-8').read()))
    topics = ''.join(f'<span class="topic">{t}</span>' for t in 'csharp harmony prototype se2-prototype space-engineers space-engineers-2 wireless-power'.split())
    side = f'<aside class="side"><section><h3>About</h3><p>Directional laser power transmission prototype for Space Engineers 2: transmitter and receiver blocks (plugin plus block content). Experimental, not an official feature.</p>{topics}</section><section><h3>Releases <span class="tag" style="margin:0">4</span></h3><a href="release-preview.html"><strong>Laser Power Transmission v1.1.0</strong></a><span class="tag latest">Latest</span></section><section><h3>License</h3>MIT</section></aside>'
    files = '<div class="files"><div><strong>main</strong><span class="muted">Release v1.1.0</span></div>' + ''.join(f'<div>{DOC if f else DIR}<span>{n}</span></div>' for f, n in rows) + '</div>'
    open(os.path.join(O, 'github-preview.html'), 'w', encoding='utf-8').write(page('SE2LaserPowerTransmission, preview', f'<main>{files}<div class="box"><div class="tab">README &nbsp; <span class="muted">MIT license</span></div><article class="md">{readme}</article></div></main>{side}'))
    open(os.path.join(O, 'release-preview.html'), 'w', encoding='utf-8').write(page('Release v1.1.0, preview', f'<main><p><span class="tag latest" style="margin:0">Latest</span> &nbsp;<span class="muted">v1.1.0</span></p><div class="box"><article class="md">{notes}<h3>Assets</h3><div class="files"><div>{DOC}<span>LaserPowerTransmission-v1.1.0.zip</span><span class="muted">{size:.1f} MB</span></div><div>{DOC}<span>LaserPowerTransmission-v1.1.0.zip.sha256</span></div><div>{DOC}<span>Source code (zip)</span></div></div></article></div></main>', True))
    miss = [p for p in re.findall(r'src="(docs/[^"]+)"', readme + notes)]; ids = set(re.findall(r' id="([^"]+)"', readme)); dead = [a for a in re.findall(r'href="#([^"]+)"', readme) if a not in ids]; print('missing pictures:', miss, 'dead links:', dead)
