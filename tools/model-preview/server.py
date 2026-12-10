# Local preview server for tools/model-preview/index.html (loopback only).
# GET /repo/<path>  -> file under the repository (FBX models)
# GET /tex/<path>   -> vanilla BlockMaterials texture from the installed Mod SDK
# POST /save?name=x -> writes the posted PNG to docs/images/tx-redesign/<x>.png
import http.server, os, sys, urllib.parse

repo = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
sdk = 'C:/Program Files (x86)/Steam/steamapps/common/Space Engineers 2 - Mod SDK/GameData/Vanilla/Assets/BlockMaterials'
out = os.path.join(repo, 'docs', 'images', 'tx-redesign')
here = os.path.dirname(os.path.abspath(__file__))


def inside(root, rel):
    p = os.path.abspath(os.path.join(root, rel))
    return p if p.startswith(os.path.abspath(root) + os.sep) else None


class H(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *a): pass

    def do_GET(self):
        u = urllib.parse.urlparse(self.path)
        p = urllib.parse.unquote(u.path)
        if p in ('/', '/index.html'): f = os.path.join(here, 'index.html')
        elif p.startswith('/repo/'): f = inside(repo, p[6:])
        elif p.startswith('/tex/'): f = inside(sdk, p[5:])
        else: f = None
        if not f or not os.path.isfile(f):
            self.send_error(404); return
        data = open(f, 'rb').read()
        self.send_response(200)
        self.send_header('Content-Type', 'text/html' if f.endswith('.html') else 'image/png' if f.endswith('.png') else 'application/octet-stream')
        self.send_header('Cache-Control', 'no-store')
        self.send_header('Content-Length', str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def do_POST(self):
        q = urllib.parse.parse_qs(urllib.parse.urlparse(self.path).query)
        name = ''.join(c for c in q.get('name', ['preview'])[0] if c.isalnum() or c in '-_')
        body = self.rfile.read(int(self.headers['Content-Length']))
        os.makedirs(out, exist_ok=True)
        open(os.path.join(out, name + '.png'), 'wb').write(body)
        self.send_response(200); self.end_headers(); self.wfile.write(b'ok')


port = int(sys.argv[1]) if len(sys.argv) > 1 else 8765
http.server.ThreadingHTTPServer(('127.0.0.1', port), H).serve_forever()
