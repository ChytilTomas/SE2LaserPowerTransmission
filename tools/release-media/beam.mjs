// node beam.mjs link|blocked : draws the beam over the plates of media.py with the preview engine of concepts/laser-vfx (a copy of the plugin's beam code and a port of the
// game's shaders; the port, engine.js, is not in the public repository) in a headless Chrome and writes the frames to bin/media/<job>-frames.
import http from 'node:http'; import fs from 'node:fs'; import os from 'node:os'; import path from 'node:path'; import { fileURLToPath } from 'node:url'; import { spawn, execFileSync } from 'node:child_process';
const job = process.argv[2], here = path.dirname(fileURLToPath(import.meta.url)), root = path.join(here, '..', '..'), dir = path.join(root, 'bin/media', job), out = dir + '-frames', FPS = 20;
fs.rmSync(out, { recursive: true, force: true }); fs.mkdirSync(out, { recursive: true });
const view = JSON.parse(fs.readFileSync(path.join(dir, 'view.json'))), stop = job === 'link' ? 5.2 : 4.0, WALL = 6.2 - 1.247 - 1.964;      // seconds of the beam's own clock; metres from the lens to the armour block
let js = execFileSync('python', ['-c', "import sys; sys.stdout.reconfigure(encoding='utf-8'); sys.path.insert(0, sys.argv[1]); import build; print(build.code())", path.join(root, 'concepts/laser-blocked')], { encoding: 'utf8', maxBuffer: 1e8 });
for (const [a, b] of [['GAP = 30', `GAP = ${view.gap}`], ['STOP = 7.2', `STOP = ${stop}`], ['L > 1000 ? 24700 : 15.036', String(WALL)]]) { if (js.split(a).length !== 2) throw Error('not found once: ' + a); js = js.replace(a, b); }
// one entry per frame: [plate, beam clock, blocked]
const F = [], add = (n, f) => { for (let i = 0; i < n; i++) F.push(f(i)); }, p3 = i => String(i).padStart(3, '0');
if (job === 'link') {
  add(12, () => ['turn000', 0]); add(50, i => [`turn${p3(i + 1)}`, 0]); add(48, i => ['ready', i / FPS]); add(56, i => ['on', 2.4 + i / FPS]); add(14, i => ['ready', stop + (i + 1) / FPS]); add(50, i => [`turn${p3(49 - i)}`, 9]);
} else {      // the block falls into the beam; from fall011 on it covers the beam
  add(24, i => ['fall000', 2.9 + (i - 12) / FPS + .001]); add(10, i => [`fall${p3(i + 1)}`, 3.5 + i / FPS]); add(5, i => [`fall${p3(i + 11)}`, stop + (i + .1) / FPS, 1]); add(76, i => ['stop', stop + (i + 5.1) / FPS, 1]);
}
const page = `<!doctype html><canvas></canvas><script>${js}
VIEWS.shot={pos:${JSON.stringify(view.pos)},look:${JSON.stringify(view.look)},fov:${view.fov},rx:R0};
(async()=>{try{const F=${JSON.stringify(F)},E=new Engine(document.querySelector('canvas'),1280,720);let have='';
for(let i=0;i<F.length;i++){const[p,t,b]=F[i];if(p!==have){const s={base:'/p/'+p+'_base.png',z:'/p/'+p+'_z.png'};if(!p.startsWith('turn'))Object.assign(s,{tx:'/p/'+p+'_tx.png',rx:'/p/'+p+'_rx.png'});const o=E.plates.shot;await E.plate('shot',s);if(o)for(const k of['base','z','tx','rx'])if(o[k])E.gl.deleteTexture(o[k]);have=p}
E.occ={};E.frame('P1','shot',t,{blocked:!!b});const blob=await new Promise(r=>E.canvas.toBlob(r,'image/png'));await fetch('/f/'+String(i).padStart(3,'0'),{method:'POST',body:blob})}
await fetch('/done',{method:'POST',body:'ok '+F.length})}catch(x){await fetch('/done',{method:'POST',body:'ERROR '+x.message+x.stack})}})()</script>`;
const profile = fs.mkdtempSync(path.join(os.tmpdir(), 'beam-')); let chrome;
const server = http.createServer((q, r) => {
  if (q.method === 'GET') { if (q.url === '/') return r.setHeader('content-type', 'text/html; charset=utf-8'), r.end(page); const f = path.join(dir, path.basename(q.url)); return q.url.startsWith('/p/') && fs.existsSync(f) ? r.end(fs.readFileSync(f)) : (r.statusCode = 404, r.end()); }
  const b = []; q.on('data', d => b.push(d)).on('end', () => { r.end(); if (q.url.startsWith('/f/')) fs.writeFileSync(path.join(out, path.basename(q.url) + '.png'), Buffer.concat(b)); else end(Buffer.concat(b).toString()); });
}).listen(0, '127.0.0.1', () => { chrome = spawn('C:/Program Files/Google/Chrome/Application/chrome.exe', ['--headless=new', '--user-data-dir=' + profile, '--no-first-run', '--use-angle=d3d11', `http://127.0.0.1:${server.address().port}/`], { stdio: 'ignore' }); });
const end = m => { console.log(job, m); chrome?.kill(); clearTimeout(limit); setTimeout(() => { fs.rmSync(profile, { recursive: true, force: true, maxRetries: 5 }); process.exit(m.startsWith('ok') ? 0 : 1); }, 800); }, limit = setTimeout(() => end('ERROR timeout'), 170000);
