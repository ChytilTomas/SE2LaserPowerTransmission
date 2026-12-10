const fs = require('node:fs');
const path = require('node:path');
const {createHash} = require('node:crypto');
const assert = require('node:assert/strict');

// Generates the RX models (base, yoke, optics, fractured whole) with LODs into a staging copy of Assets/RX.
// Run with a staging directory and optionally the path to the SDK project.
// Built with the TX mesh kit and LOD scheme (make-transmitter.cjs). Asset IDs, pivot (0,0,-3.95), the 0.27 rad rest tilt,
// the impact point (centre optic, axial -0.362 from the dish centre) and file names are kept; OpticalTracking.RxSweep is asserted against the approved RX.
const source = process.argv[3] ?? path.join(__dirname, 'LaserPowerEndpoints');
const vanilla = 'C:/Program Files (x86)/Steam/steamapps/common/Space Engineers 2 - Mod SDK/GameData/Vanilla/Assets';
const output = process.argv[2];
assert(output, 'Usage: node make-receiver.cjs <staging-directory> [SDK-project-directory]');
assert(path.resolve(output)!==path.resolve(source, 'Assets/RX'), 'Stage before replacing SDK assets');
fs.cpSync(path.join(source,'Assets/RX'),output,{recursive:true});
const read = file => JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
const write = (file, value) => fs.writeFileSync(file, JSON.stringify(value, null, 2) + '\n');
const asset = 'Assets';
const refs = {};
for (const name of ['PaintedMetalColorable','PaintedMetalGrey','PaintedMetalDarker','Chrome','Rubber','EmissiveOff','Terminal','PaintedMetalYellow','WarningStripes','BrushedMetal','GratingMetallic']) {
  refs[name] = read(path.join(vanilla, 'BlockMaterials', name + '.def')).$Value.Guid;
}
// TX palette: light armour takes the block paint; graphite (PaintedMetalGrey) for machinery; near-black (PaintedMetalDarker) for recesses.
const shell = 'PaintedMetalColorable', grey = 'PaintedMetalGrey', dark = grey, black = 'PaintedMetalDarker';
const chrome = 'Chrome', rubber = 'Rubber', yellow = 'PaintedMetalYellow', stripes = 'WarningStripes';
const brushed = 'BrushedMetal', grille = 'GratingMetallic', status = 'EmissiveOff';
const gold = 'LaserPowerCollectorGold';
refs[gold] = '52cd4ceb-b751-401d-a3a6-dd76696406cb';
// Accent lights are the status-light part: the plugin swaps EmissiveOff for the status colour on base, yoke and optics. No baked cyan.
const accent = status;
// Texture repeat per metre for the planar UVs (vanilla textures: painted metal ~4 m, grilles and hazard stripes are fine patterns).
const uvScale = {[grille]:1.4, [stripes]:1.1, [brushed]:.6};

const add = (a,b) => a.map((v,i)=>v+b[i]);
const sub = (a,b) => a.map((v,i)=>v-b[i]);
const mul = (a,k) => a.map(v=>v*k);
const dot = (a,b) => a[0]*b[0]+a[1]*b[1]+a[2]*b[2];
const cross = ([x,y,z],[a,b,c]) => [y*c-z*b,z*a-x*c,x*b-y*a];
const unit = a => mul(a, 1/Math.hypot(...a));
const lerp = (a,b,t) => add(a,mul(sub(b,a),t));
const ring = (c,u,v,r,a) => add(c,add(mul(u,r*Math.cos(a)),mul(v,r*Math.sin(a))));
const up = [0,0,1];
const xAxis = [1,0,0];
const yAxis = [0,1,0];
const barrel = [0,-1,0];
const toGame = ([x,y,h]) => [x,-y,-h];
const tau = Math.PI*2;
const corners = [[-1,-1],[1,-1],[-1,1],[1,1]];

// Detail level: 0 = LOD0 (everything), 1 = no fasteners/fine trim, 2 = silhouettes and main panels, 3 = silhouette proxy.
let Q = 0;
const S = n => Math.max([8,8,6,6,6][Q], Math.round(n/[1.25,3.9,6.5,12,12][Q]));
const fine = Q0 => Q===0, mid = () => Q<=1, coarse = () => Q<=2;

let stage = 0;
function mesh() {
  const faces = [];
  // Faces are wound to match their normals (explicit) or to face away from the solid's centre (flat faces of convex parts).
  const emit = (points, material, normals, centre) => {
    const n = points.reduce((m,p,i)=>{const q=points[(i+1)%points.length]; return [m[0]+(p[1]-q[1])*(p[2]+q[2]),m[1]+(p[2]-q[2])*(p[0]+q[0]),m[2]+(p[0]-q[0])*(p[1]+q[1])];},[0,0,0]);
    let flip = false;
    if (normals) flip = dot(n, normals.reduce((a,b)=>add(a,b))) < 0;
    else if (centre) flip = dot(n, sub(mul(points.reduce((a,b)=>add(a,b)),1/points.length),centre)) < 0;
    faces.push(flip ? {points:[...points].reverse(), material, normals:normals&&[...normals].reverse(), stage} : {points, material, normals, stage});
  };
  // Box with chamfered edges along axes u, v (w = u x v); size along (u, v, w).
  function obox(center, [sx,sy,sz], bevel, material, u=xAxis, v=yAxis) {
    const w = cross(u,v), P = (a,b,c) => add(center,add(mul(u,a),add(mul(v,b),mul(w,c))));
    const x=sx/2, y=sy/2, z=sz/2, e=Math.min(bevel, x*.45, y*.45, z*.45);
    if (e<=.0015 || Q>=2) return box(center,[sx,sy,sz],material,u,v);  // RX: bevels end at LOD2 (SDK LOD2 budget)
    const tiers = [[-z,e],[-z+e,0],[z-e,0],[z,e]].map(([level,inset])=>{
      const a=x-inset, b=y-inset, c=e-inset;
      return [[a,b-c],[a-c,b],[-a+c,b],[-a,b-c],[-a,-b+c],[-a+c,-b],[a-c,-b],[a,-b+c]].map(([p,q])=>P(p,q,level));
    });
    emit(tiers[0],material,null,center);
    for(let i=1;i<4;i++) for(let j=0;j<8;j++){const k=(j+1)%8; emit([tiers[i-1][j],tiers[i-1][k],tiers[i][k],tiers[i][j]],material,null,center);}
    emit(tiers[3],material,null,center);
  }
  function box(center, size, material, u=xAxis, v=yAxis) {
    const w = cross(u,v);
    const c = [[-1,-1,-1],[1,-1,-1],[-1,1,-1],[1,1,-1],[-1,-1,1],[1,-1,1],[-1,1,1],[1,1,1]]
      .map(([a,b,d])=>add(center,add(mul(u,a*size[0]/2),add(mul(v,b*size[1]/2),mul(w,d*size[2]/2)))));
    for (const f of [[0,2,3,1],[4,5,7,6],[0,1,5,4],[2,6,7,3],[0,4,6,2],[1,3,7,5]]) emit(f.map(i=>c[i]),material,null,center);
  }
  // Surface of revolution through (axial, radius) stops; cap closes a partial sweep with its two end profiles.
  function profile(center, axis, stops, material, segments=48, start=0, sweep=tau, u=xAxis, cap=false) {
    const v=cross(axis,u);
    const at = (a,radius,angle) => ring(add(center,mul(axis,a)),u,v,radius,angle);
    for(let k=1;k<stops.length;k++) {
      const [a,r]=stops[k-1], [b,s]=stops[k];
      if (a===b && r===s) continue;
      const normal = angle=>unit(add(mul(axis,r-s),mul(add(mul(u,Math.cos(angle)),mul(v,Math.sin(angle))),b-a)));
      for(let j=0;j<segments;j++) {
        const t=start+sweep*j/segments, q=start+sweep*(j+1)/segments;
        const A=at(a,r,t), B=at(a,r,q), C=at(b,s,q), D=at(b,s,t), N=normal(t), M=normal(q);
        if (r===0) emit([A,C,D],material,[N,M,N]);
        else if (s===0) emit([A,B,C],material,[N,M,M]);
        else emit([A,B,C,D],material,[N,M,M,N]);
      }
    }
    if (cap && sweep<tau) {
      const mid = start+sweep/2;
      for (const [angle,side] of [[start,-1],[start+sweep,1]]) {
        const pts = stops.map(([a,r])=>at(a,r,angle));
        const out = unit(add(mul(u,-Math.sin(angle)),mul(v,Math.cos(angle))));
        const n = mul(out, side);
        emit(pts, material, pts.map(()=>n));
      }
      void mid;
    }
  }
  // Armour ring split into `count` panels with seams of `gap` radians (one closed ring on coarse LODs).
  function panels(center, axis, stops, material, count, gap, offset=0, u=xAxis, pick=()=>material) {
    if (Q>=1) { profile(center,axis,stops,material,S(64),0,tau,u); return; }
    for (let i=0;i<count;i++) profile(center,axis,stops,pick(i),S(Math.max(6,Math.round(64/count))),offset+i*tau/count+gap/2,tau/count-gap,u,true);
  }
  function cylinder(center, axis, length, radius, material, segments=32, u=xAxis) {
    const h=length/2, edge=Math.min(.035,h/3,radius/3);
    profile(center,axis,[[-h,0],[-h,radius-edge],[-h+edge,radius],[h-edge,radius],[h,radius-edge],[h,0]],material,segments,0,tau,u);
  }
  const perp = axis => unit(cross(Math.abs(axis[2])>.9?xAxis:up,axis));
  function rod(a,b,r,material,segments=8) {
    const axis=unit(sub(b,a));
    cylinder(lerp(a,b,.5),axis,Math.hypot(...sub(b,a))+.01,r,material,segments,perp(axis));
  }
  // Hex bolt head on a surface with outward normal n.
  function bolt(p, n, size=.022, material=chrome) {
    if (!fine()) return;
    cylinder(add(p,mul(n,size*.35)),n,size*.7,size,material,6,perp(n));
  }
  // Smooth tube through points (Catmull-Rom), parallel-transported rings, smooth normals, end caps.
  function tube(points, r, material, segments=10, steps=6, bands=null) {
    const P = [points[0], ...points, points[points.length-1]], path = [];
    if (Q>0) steps=Math.min(steps,2);  // RX: coarser cable paths beyond LOD0
    for (let i=1;i<P.length-2;i++) for (let s=0;s<steps;s++) {
      const t=s/steps, [p0,p1,p2,p3]=[P[i-1],P[i],P[i+1],P[i+2]];
      path.push([0,1,2].map(k=>.5*((2*p1[k])+(-p0[k]+p2[k])*t+(2*p0[k]-5*p1[k]+4*p2[k]-p3[k])*t*t+(-p0[k]+3*p1[k]-3*p2[k]+p3[k])*t*t*t)));
    }
    path.push(points[points.length-1]);
    const seg = S(segments);
    let T = unit(sub(path[1],path[0])), N = perp(T);
    const rings = path.map((p,i)=>{
      const t = unit(sub(path[Math.min(i+1,path.length-1)], path[Math.max(i-1,0)]));
      N = unit(sub(N, mul(t, dot(N,t)))); T = t;
      const B = cross(t,N);
      return Array.from({length:seg},(_,j)=>{const a=j*tau/seg, d=add(mul(N,Math.cos(a)),mul(B,Math.sin(a))); return {p:add(p,mul(d,r)),n:d};});
    });
    for (let i=1;i<rings.length;i++) for (let j=0;j<seg;j++) {
      const k=(j+1)%seg, a=rings[i-1][j], b=rings[i-1][k], c=rings[i][k], d=rings[i][j];
      emit([a.p,b.p,c.p,d.p],material,[a.n,b.n,c.n,d.n]);
    }
    for (const [i,dir] of [[0,-1],[rings.length-1,1]]) {
      const t = unit(sub(path[Math.min(i+1,path.length-1)],path[Math.max(i-1,0)]));
      emit(rings[i].map(x=>x.p),material,rings[i].map(()=>mul(t,dir)));
    }
    if (bands && fine()) for (const f of bands) {
      const i = Math.round(f*(path.length-1)), t = unit(sub(path[Math.min(i+1,path.length-1)],path[Math.max(i-1,0)]));
      cylinder(path[i],t,.05,r*1.18,yellow,seg,perp(t));
    }
    for (const i of [0,path.length-1]) if (mid()) {
      const t = unit(sub(path[Math.min(i+1,path.length-1)],path[Math.max(i-1,0)]));
      cylinder(path[i],t,.07,r*1.45,chrome,seg,perp(t));
    }
  }
  // Chamfered prism: convex polygon in the (U, V) plane at origin o, extruded along W from t0 to t1.
  function prism(poly, t0, t1, bevel, material, o=[0,0,0], U=yAxis, V=up, W=xAxis) {
    [t0,t1]=[Math.min(t0,t1),Math.max(t0,t1)];
    const n=poly.length, P=([p,q],t)=>add(o,add(mul(U,p),add(mul(V,q),mul(W,t))));
    const area = poly.reduce((s,[x,y],i)=>{const [a,b]=poly[(i+1)%n]; return s+x*b-a*y;},0), sgn=Math.sign(area);
    const inset = d => poly.map((p,i)=>{
      const a=poly[(i+n-1)%n], b=poly[(i+1)%n];
      const n1=unit2([(p[1]-a[1])*sgn,-(p[0]-a[0])*sgn]), n2=unit2([(b[1]-p[1])*sgn,-(b[0]-p[0])*sgn]);
      const k=d/(1+n1[0]*n2[0]+n1[1]*n2[1]);
      return [p[0]-(n1[0]+n2[0])*k, p[1]-(n1[1]+n2[1])*k];
    });
    const e=Math.min(bevel,(t1-t0)*.45), c=mul(add(P(poly.reduce((s,p)=>[s[0]+p[0]/n,s[1]+p[1]/n],[0,0]),0),mul(W,(t0+t1)/2)),1);
    const tiers = e>.0015 && Q<2 ? [[inset(e),t0],[poly,t0+e],[poly,t1-e],[inset(e),t1]] : [[poly,t0],[poly,t1]];
    const rings = tiers.map(([p,t])=>p.map(q=>P(q,t)));
    emit([...rings[0]],material,null,c);
    for (let i=1;i<rings.length;i++) for (let j=0;j<n;j++){const k=(j+1)%n; emit([rings[i-1][j],rings[i-1][k],rings[i][k],rings[i][j]],material,null,c);}
    emit([...rings[rings.length-1]],material,null,c);
  }
  // Recessed grille on a face: frame bars of depth d around an opening, dark backing and an alpha-cutout grille inside.
  function grillePanel(o, N, U, w, h, border, d, material) {
    const V = cross(N,U);
    for (const [cu,cv,su,sv] of [[0,(h-border)/2,w,border],[0,-(h-border)/2,w,border],[(w-border)/2,0,border,h-2*border],[-(w-border)/2,0,border,h-2*border]])
      obox(add(o,add(add(mul(U,cu),mul(V,cv)),mul(N,d/2))),[su,sv,d],Math.min(.012,d*.4),material,U,V);
    box(add(o,mul(N,.002)),[w-border*2+.01,h-border*2+.01,.004],black,U,V);
    if (mid()) box(add(o,mul(N,d*.45)),[w-border*2+.004,h-border*2+.004,.004],grille,U,V);
    if (fine()) for (const [a,b] of corners) bolt(add(o,add(add(mul(U,a*(w-border)/2),mul(V,b*(h-border)/2)),mul(N,d))),N,.016);
  }
  // Far LODs drop whole parts whose footprint (second-largest bounding extent) is below a threshold; the terminal and the proxy's status lights stay.
  const part = f => (...args) => {
    const n = faces.length; f(...args);
    const added = faces.slice(n);
    if (Q<1 || added.some(x=>x.material==='Terminal'||Q===3&&x.material===status)) return;
    const pts = added.flatMap(x=>x.points);
    const ext = [0,1,2].map(k=>Math.max(...pts.map(p=>p[k]))-Math.min(...pts.map(p=>p[k]))).sort((a,b)=>b-a);
    if (ext[1] < [0,.06,.12,.40,.40][Q]) faces.length = n;
  };
  return {faces,...Object.fromEntries(Object.entries({box,obox,profile,panels,cylinder,rod,bolt,tube,prism,grillePanel}).map(([k,f])=>[k,part(f)]))};
}
const unit2 = ([x,y]) => {const l=Math.hypot(x,y); return [x/l,y/l];};

// ---------------------------------------------------------------- static base (block centre origin, z up, half-height cell z -1.25..1.25)
function buildBase(base) {
  const O=[0,0,0];
  stage=0;
  // Last LOD (vanilla budget 32 triangles): a hexagonal frustum, corners on the x = 0 fracture plane so halves need no clipping.
  if (Q===4) { base.profile(O,up,[[-1.25,0],[-1.25,2.3],[.55,1.05],[.55,0]],shell,6,Math.PI/6); return; }
  if (Q===3) {
    // Silhouette proxy: plinth, drum, shoulder and stator in one profile, service modules, status lights and the console.
    base.profile(O,up,[[-1.25,0],[-1.25,2.34],[-1.13,2.34],[-.95,1.88],[-.30,1.88],[.45,1.28],[.58,1.13],[.74,1.13],[.74,0]],shell,12);
    for (const [dx,dy] of modules) {
      const N=[dx,dy,0], T=[-dy,dx,0], at=(r,z)=>[N[0]*r,N[1]*r,z];
      base.box(at(1.95,-.76),[.46,.92,.74],shell,N,T);
      base.box(at(2.183,-.50),[.008,.40,.03],status,N,T);
    }
    radio(base);
    return terminalConsole(base);
  }
  // Mounting plinth: bolted graphite flange with status lights on its rim, 8 armour panels, hazard and grille inserts in the seams.
  base.profile(O,up,[[-1.25,0],[-1.25,2.30],[-1.23,2.34],[-1.15,2.34],[-1.13,2.30],[-1.13,2.16]],dark,S(72));
  base.profile(O,up,[[-1.13,2.16],[-1.12,2.14],[-.955,1.92],[-.95,1.80]],black,S(72));
  base.panels(O,up,[[-1.13,2.17],[-1.11,2.20],[-1.085,2.20],[-.965,1.99],[-.94,1.95],[-.94,1.88]],shell,8,.22,tau/16);
  if (mid()) for (let i=0;i<8;i++) {
    const t=i*tau/8+tau/16, w=.22-.05;
    base.profile(O,up,[[-1.12,2.155],[-1.11,2.17],[-.97,1.975],[-.96,1.95]],i%2?stripes:black,S(6),t-w/2,w,xAxis,true);
    if (i%2===0) base.profile(O,up,[[-1.0936,2.1522],[-.9816,1.9962]],grille,S(6),t-w/2+.012,w-.024);
  }
  if (mid()) for (let i=0;i<8;i++) base.profile(O,up,[[-1.215,2.342],[-1.165,2.342]],accent,S(8),i*tau/8+tau/16-.09,.18);
  for (let i=0;i<32;i++) {const t=(i+.5)*tau/32; base.bolt([2.23*Math.cos(t),2.23*Math.sin(t),-1.13],up,.024);}
  // Lower rotary housing: 12 armour staves with grille vents in the seams, chrome race, collar with a status band.
  base.profile(O,up,[[-.95,1.80],[-.30,1.80]],black,S(64));
  base.panels(O,up,[[-.95,1.80],[-.94,1.86],[-.92,1.88],[-.40,1.88],[-.38,1.86],[-.37,1.80]],shell,12,.16,-tau/24);
  if (mid()) for (let i=0;i<12;i++) base.profile(O,up,[[-.90,1.812],[-.42,1.812]],grille,S(4),(i+.5)*tau/12-.055,.11);
  base.profile(O,up,[[-.37,1.80],[-.37,1.86],[-.35,1.88],[-.32,1.88],[-.30,1.86],[-.30,1.80]],chrome,S(64));
  // Bolted access plates on the staves between the modules (0/90/180/270 degrees are hidden behind them), vent slats on every other one.
  for (let i=0;i<12;i++) {
    if (i%3===0) continue;
    const t=i*tau/12, R=[Math.cos(t),Math.sin(t),0], T=[-Math.sin(t),Math.cos(t),0], at=(r,v,z)=>add(mul(R,r),add(mul(T,v),[0,0,z]));
    base.obox(at(1.878,0,-.66),[.02,.44,.40],.006,grey,R,T);
    if (fine()) for (const [a,b] of corners) base.bolt(at(1.888,a*.18,-.66+b*.16),R,.014);
    if (mid() && i%2) for (let k=0;k<3;k++) base.box(at(1.890,0,-.74+k*.08),[.012,.30,.03],black,R,T);
  }
  base.profile(O,up,[[-.30,1.80],[-.30,1.84],[-.24,1.84]],dark,S(64));
  if (mid()) base.profile(O,up,[[-.285,1.843],[-.255,1.843]],accent,S(64));
  // Sloped armour shoulder (8 panels on a dark substrate), deck and the static azimuth stator with its status ring.
  base.profile(O,up,[[-.24,1.84],[.45,1.28],[.47,1.26]],black,S(64));
  base.panels(O,up,[[-.24,1.845],[-.222,1.866],[.455,1.316],[.47,1.29]],shell,8,.10,0);
  if (fine()) for (let i=0;i<8;i++) for (const d of [-.12,.12]) {const t=(i+.5)*tau/8+d; base.bolt([1.70*Math.cos(t),1.70*Math.sin(t),-.115],[.63*Math.cos(t),.63*Math.sin(t),.776],.016);}
  // Bolted access hatches on the shoulder panels.
  if (mid()) for (let i=0;i<8;i++) {
    const t=(i+.5)*tau/8, R=[Math.cos(t),Math.sin(t),0], T=[-Math.sin(t),Math.cos(t),0], N=add(mul(R,.776),[0,0,.631]), D=cross(N,T), c=add(mul(R,1.53),[0,0,.192]);
    base.obox(add(c,mul(N,.004)),[.016,.50,.30],.006,grey,N,T);
    if (fine()) for (const [a,b] of corners) base.bolt(add(c,add(mul(N,.012),add(mul(T,a*.21),mul(D,b*.11)))),N,.014);
  }
  base.profile(O,up,[[.47,1.26],[.50,1.22],[.56,1.19],[.58,1.16]],dark,S(56));
  base.profile(O,up,[[.58,1.16],[.60,1.16],[.62,1.13],[.72,1.13],[.74,1.11],[.74,0]],brushed,S(56));
  if (mid()) base.profile(O,up,[[.655,1.132],[.685,1.132]],accent,S(56));
  if (coarse()) for (let i=0;i<24;i++) {const t=(i+.5)*tau/24; base.box([1.16*Math.cos(t),1.16*Math.sin(t),.525],[.05,.016,.07],black,[Math.cos(t),Math.sin(t),0],[-Math.sin(t),Math.cos(t),0]);}
  // Service modules on three sides: armoured box, framed grille, lid, side vents and a status strip.
  for (const [dx,dy] of modules) {
    const N=[dx,dy,0], T=[-dy,dx,0], at=(r,t,z)=>[N[0]*r+T[0]*t,N[1]*r+T[1]*t,z];
    base.obox(at(1.95,0,-.76),[.46,.92,.74],.04,shell,N,T);
    base.obox(at(1.95,0,-.38),[.40,.84,.03],.012,grey,N,T);
    if (fine()) for (const [a,b] of corners) base.bolt(at(1.95+a*.15,b*.36,-.365),up,.016);
    base.grillePanel(at(2.18,0,-.80),N,T,.74,.46,.06,.04,shell);
    if (mid()) base.box(at(2.183,0,-.50),[.008,.40,.03],accent,N,T);
    for (const side of [-1,1]) if (coarse()) for (let i=0;i<3;i++) base.box(at(1.95,side*.461,-.95+i*.07),[.30,.012,.03],black,N,T);
    if (mid()) for (const k of [-1,1]) base.tube([at(2.0,k*.30,-1.06),at(2.24,k*.32,-1.00),at(2.30,k*.32,-1.10),at(2.27,k*.30,-1.135)],.03,rubber,8,4);
  }
  radio(base);
  return terminalConsole(base);
}
const modules=[[0,1],[0,-1],[-1,0]];

// Control terminal: a console module at +X matching the three service modules; screen faces +X, tilted up 35 degrees.
function terminalConsole(base) {
  const c=lectern(base,[1.72,0,-1.13],[[0,0],[.48,0],[.48,.38],[.24,.72],[0,.74]],2,.40,shell,dark);
  if (mid()) base.box([2.203,0,-.80],[.008,.40,.03],accent);
  base.grillePanel([2.20,0,-.99],xAxis,yAxis,.50,.24,.05,.03,shell);
  for (const side of [-1,1]) if (coarse()) for (let i=0;i<3;i++) base.box([1.92,side*.401,-.95+i*.07],[.26,.012,.03],black);
  if (mid()) for (const k of [-1,1]) base.tube([[2.02,k*.30,-1.06],[2.26,k*.32,-1.00],[2.32,k*.32,-1.10],[2.29,k*.30,-1.135]],.03,rubber,8,4);
  return c;
}

// Radio link antenna on the -X service module lid, under the yoke and dish sweep.
function radio(base) { antenna(base,[-2.02,.20,-.365],1.1); }

// Control lectern facing +X: `poly` in the (x, z) plane at o, extruded over |y| <= w; edge poly[f]..poly[f+1] is the 35-degree screen face.
function lectern(base, o, poly, f, w, body, cheek) {
  const P=([x,z])=>add(o,[x,0,z]), a=P(poly[f]), b=P(poly[f+1]), H=unit(sub(b,a)), N=cross(yAxis,H), m=lerp(a,b,.5);
  base.prism(poly,-w+.02,w-.02,.02,body,o,xAxis,up,yAxis);
  for (const s of [-1,1]) base.prism(poly,s*(w-.02),s*w,.006,cheek,o,xAxis,up,yAxis);
  const c0=add(m,mul(H,.035));
  base.obox(add(c0,mul(N,.008)),[.03,.46,.32],.012,chrome,N,yAxis);
  base.box(add(c0,mul(N,.024)),[.008,.42,.28],dark,N,yAxis);
  if (fine()) for (let i=0;i<4;i++) base.box(add(add(m,mul(H,-.175)),add(mul(yAxis,-.12+i*.08),mul(N,.006))),[.012,.04,.02],i===3?yellow:chrome,N,yAxis);
  stage=3;
  const c=add(c0,mul(N,.0285)), sw=.19, sh=.13;
  base.faces.push({material:'Terminal', stage, points:[add(c,add(mul(yAxis,-sw),mul(H,-sh))),add(c,add(mul(yAxis,sw),mul(H,-sh))),add(c,add(mul(yAxis,sw),mul(H,sh))),add(c,add(mul(yAxis,-sw),mul(H,sh)))], uv:[[0,1],[1,1],[1,0],[0,0]]});
  stage=0;
  return c;
}

// Radio link antenna: mounting plate, base housing, insulator, whip with a loading coil, a short dipole crossbar and a yellow tip.
function antenna(m, foot, h) {
  const top=add(foot,[0,0,h]), whip=add(foot,[0,0,.25]);
  m.obox(add(foot,[0,0,.015]),[.16,.16,.03],.008,dark);
  m.cylinder(add(foot,[0,0,.09]),up,.12,.05,chrome,S(16));
  m.cylinder(add(foot,[0,0,.20]),up,.10,.032,black,S(12));
  m.rod(whip,top,.012,dark,S(8));
  m.cylinder(lerp(whip,top,.4),up,.09,.024,black,S(10));
  m.rod(add(top,[0,-.13,-.16]),add(top,[0,.13,-.16]),.008,dark,S(6));
  m.cylinder(add(top,[0,0,.02]),up,.04,.022,yellow,S(10));
}

// ---------------------------------------------------------------- yoke (azimuth turntable + gimbal arms), origin on the elevation axis
const FOOT=[[1.5,-2.8],[2.78,-2.8],[2.78,-1.35],[2.52,-1.35],[2,-1.62],[1.5,-2.08]];   // follows the dish sweep envelope
const KNEE=[[1,-2.8],[1.5,-2.8],[1.5,-2.08],[1,-2.3]];
const COLUMN=[[-.38,-1.4],[.38,-1.4],[.3,-.5],[.25,.15],[-.25,.15],[-.3,-.5]];
function buildYoke(yoke) {
  const O=[0,0,0];
  stage=0;
  // Last LOD (vanilla budget 32 triangles): the two arms.
  if (Q===4) { for (const s of [-1,1]) yoke.box([s*2.62,0,-1.35],[.24,.60,2.9],shell); return; }
  if (Q===3) {
    yoke.profile(O,up,[[-3.17,0],[-3.17,1.06],[-2.815,1.06],[-2.815,0]],shell,12);
    yoke.box([0,0,-2.73],[5.16,.52,.17],shell);
    for (const s of [-1,1]) {
      const X=x=>s*x, ax=[s,0,0];
      yoke.prism(FOOT.map(([x,z])=>[s*x,z]),-.40,.40,0,shell,O,xAxis,up,yAxis);
      yoke.prism(COLUMN,X(2.5),X(2.68),0,shell,O,yAxis,up,xAxis);
      yoke.box([X(2.76),0,-.96],[.20,.54,.68],shell);
      yoke.profile([X(2.5),0,0],ax,[[0,0],[0,.49],[.23,.49],[.38,.17],[.38,0]],shell,8,0,tau,yAxis);
      yoke.profile([X(2.5),0,0],ax,[[.2315,.452],[.2315,.408]],status,8,0,tau,yAxis);
    }
    return;
  }
  // Azimuth turntable: brushed slewing ring, slotted motor drum with a status ring, chrome band, collar under the beam.
  yoke.profile(O,up,[[-3.17,0],[-3.17,.80]],black,S(24));
  yoke.profile(O,up,[[-3.17,.80],[-3.17,1.02],[-3.15,1.06],[-3.09,1.06],[-3.07,1.02]],brushed,S(56));
  yoke.profile(O,up,[[-3.07,1.02],[-3.05,1.00],[-2.90,1.00],[-2.88,1.02]],shell,S(56));
  if (coarse()) for (let i=0;i<16;i++) {const t=(i+.5)*tau/16, cs=Math.cos(t), sn=Math.sin(t); yoke.box([1.001*cs,1.001*sn,-3.005],[.012,.07,.07],black,[cs,sn,0],[-sn,cs,0]);}
  if (mid()) yoke.profile(O,up,[[-2.945,1.003],[-2.915,1.003]],accent,S(56));
  yoke.profile(O,up,[[-2.88,1.02],[-2.88,1.06],[-2.84,1.06],[-2.84,1.02]],chrome,S(56));
  yoke.profile(O,up,[[-2.84,1.02],[-2.83,.99],[-2.815,.97],[-2.815,0]],dark,S(56));
  for (let i=0;i<24;i++) {const t=(i+.5)*tau/24; yoke.bolt([1.035*Math.cos(t),1.035*Math.sin(t),-2.84],up,.014);}
  // Cross beam with grooved flanks, recessed deck plate and hazard strip (the dish passes 0.09 m above it).
  yoke.obox([0,0,-2.73],[5.16,.52,.17],.035,shell);
  for (const y of [-1,1]) yoke.obox([0,y*.262,-2.75],[4.9,.03,.08],.01,dark);
  yoke.obox([0,0,-2.6445],[4.4,.36,.012],.004,dark);
  if (mid()) yoke.box([0,0,-2.6375],[1.2,.14,.004],stripes);
  if (fine()) for (const x of [-2.0,-1.0,1.0,2.0]) for (const y of [-.13,.13]) yoke.bolt([x,y,-2.6385],up,.016);
  for (const s of [-1,1]) {
    const X=x=>s*x, ax=[s,0,0];
    // Foot: graphite knee and armoured foot plate, louvred grilles in both flanks, edge straps.
    yoke.prism(KNEE.map(([x,z])=>[s*x,z]),-.36,.36,.03,dark,O,xAxis,up,yAxis);
    yoke.prism(FOOT.map(([x,z])=>[s*x,z]),-.40,.40,.04,shell,O,xAxis,up,yAxis);
    for (const y of [-1,1]) {
      yoke.grillePanel([X(2.30),y*.40,-2.15],[0,y,0],xAxis,.70,.56,.06,.04,shell);
      if (coarse()) yoke.obox([X(1.62),y*.405,-2.42],[.07,.03,.60],.01,dark);
      if (fine()) for (const x of [1.15,1.35]) for (const z of [-2.7,-2.4]) yoke.bolt([X(x),y*.36,z],[0,y,0],.018);
    }
    // Column: plate with raised edge rails around a recessed graphite web.
    yoke.prism(COLUMN,X(2.5),X(2.64),.025,shell,O,yAxis,up,xAxis);
    yoke.prism([[-.24,-1.32],[.24,-1.32],[.20,-.55],[-.20,-.55]],X(2.635),X(2.655),.006,black,O,yAxis,up,xAxis);
    const edge=[[.38,-1.4],[.3,-.5],[.25,.15]];
    for (const side of [-1,1]) for (let i=1;i<edge.length;i++) {
      const [a,b]=[edge[i-1],edge[i]], q=[[a[0]*side,a[1]],[b[0]*side,b[1]],[(b[0]-.09)*side,b[1]],[(a[0]-.09)*side,a[1]]];
      yoke.prism(q,X(2.62),X(2.70),.012,shell,O,yAxis,up,xAxis);
    }
    // Gimbal service housing on the column: framed grille, side slots, status strip.
    yoke.obox([X(2.76),0,-.96],[.20,.54,.68],.03,shell);
    yoke.grillePanel([X(2.86),0,-1.0],ax,yAxis,.44,.48,.05,.03,shell);
    if (mid()) yoke.box([X(2.862),0,-.68],[.008,.30,.025],accent);
    for (const y of [-1,1]) if (coarse()) for (let i=0;i<3;i++) yoke.box([X(2.76),y*.271,-1.15+i*.06],[.12,.012,.025],black);
    // Precision elevation bearing: layered housing with a status ring, bolted race, brushed ring, chrome cap, axle boss.
    const J=[X(2.5),0,0];
    yoke.profile(J,ax,[[0,0],[0,.46],[.03,.49],[.20,.49],[.23,.46],[.23,.40]],shell,S(48),0,tau,yAxis);
    if (mid()) yoke.profile(J,ax,[[.2315,.452],[.2315,.408]],accent,S(48),0,tau,yAxis);
    yoke.profile(J,ax,[[.23,.40],[.27,.40],[.29,.37],[.29,.30]],dark,S(40),0,tau,yAxis);
    yoke.profile(J,ax,[[.29,.30],[.32,.29],[.34,.24],[.34,.17]],brushed,S(40),0,tau,yAxis);
    yoke.profile(J,ax,[[.34,.17],[.37,.15],[.38,.10],[.38,0]],chrome,S(32),0,tau,yAxis);
    for (let i=0;i<12;i++) {const t=i*tau/12; yoke.bolt([X(2.79),.345*Math.cos(t),.345*Math.sin(t)],ax,.022);}
    if (coarse()) for (let i=0;i<24;i++) {const t=(i+.5)*tau/24; yoke.box([X(2.615),.492*Math.cos(t),.492*Math.sin(t)],[.10,.014,.012],dark,ax,[0,Math.cos(t),Math.sin(t)]);}
    yoke.profile([X(2.42),0,0],ax,[[0,0],[0,.12],[.08,.12],[.08,0]],chrome,S(24),0,tau,yAxis);
    // Power and control cables from the turntable along the beam and foot flank into the service housing.
    if (mid()) for (const k of [-1,1]) yoke.tube([[X(.95),k*.32,-3.00],[X(1.30),k*.46,-2.90],[X(1.90),k*.47,-2.86],[X(2.50),k*.46,-2.78],[X(2.72),k*.45,-2.45],[X(2.72),k*.45,-1.60],[X(2.82),k*.34,-1.40],[X(2.82),k*.16,-1.31]],.033,rubber,10,5,[.3,.62]);
  }
}

// ---------------------------------------------------------------- optics (collector dish), origin on the elevation axis
// Dish frame: axis tilted 0.27 rad from +z towards +y (rest pose), dish centre 0.42 m along it; X across the trunnions.
const tilt=.27, AX=[0,Math.sin(tilt),Math.cos(tilt)], V=cross(AX,xAxis), C=mul(AX,.42);
const P=(x,y,h)=>add(C,add(mul(xAxis,x),add(mul(V,y),mul(AX,h))));
const rad=t=>add(mul(xAxis,Math.cos(t)),mul(V,Math.sin(t)));
const at=(r,h,t,w=0)=>add(C,add(mul(rad(t),r),add(mul(AX,h),mul(cross(AX,rad(t)),w))));
const BACK=[[.62,-.56],[1.14,-.56],[1.83,-.32],[2.26,-.17]];
function buildOptics(optics) {
  stage=1;
  // Last LOD (vanilla budget 32 triangles): a hexagonal dish, corners on the x = 0 fracture plane.
  if (Q===4) { optics.profile(C,AX,[[-.56,0],[-.09,2.34],[.30,1.62],[-.36,0]],shell,6,Math.PI/6); stage=0; return; }
  if (Q===3) {
    // Silhouette proxy: back shell and rim, gold collector, rim housings and trunnions.
    optics.profile(C,AX,[[-.68,0],[-.68,.5],[-.56,.6],[-.56,1.14],[-.32,1.83],[-.17,2.26],[-.09,2.345],[.10,2.345],[.33,1.74],[.30,1.60]],shell,12);
    optics.profile(C,AX,[[.30,1.60],[.145,1.476],[-.08,1.02],[-.264,.389],[-.362,0]],gold,12);
    // Spokes and hub are below the proxy's part-size threshold; the rim housings carry the silhouette.
    for (let i=0;i<4;i++) {const t=i*tau/4, u=rad(t), tg=cross(AX,u); optics.box(at(2.275,.195,t),[.39,.40,.43],shell,u,tg);}
    for (const s of [-1,1]) optics.profile([s*2.30,0,0],[s,0,0],[[0,0],[0,.18],[.16,.18],[.16,0]],shell,8,0,tau,yAxis);
    stage=0; return;
  }
  // Rear housing: graphite back shell, 8 armoured radial ribs, vented hatches and grilles, finned hub, conduits to the trunnions.
  optics.profile(C,AX,[[-.69,0],[-.69,.10],[-.675,.12],[-.675,.28],[-.66,.30],[-.66,.48],[-.64,.50],[-.60,.50],[-.60,.60],[-.585,.62],[-.56,.62]],dark,S(40));
  if (mid()) optics.profile(C,AX,[[-.677,.13],[-.677,.27]],grille,S(32));
  if (coarse()) for (let i=0;i<16;i++) {const t=(i+.5)*tau/16, u=rad(t); optics.box(at(.55,-.63,t),[.10,.014,.05],black,u,cross(AX,u));}
  optics.profile(C,AX,[[-.56,.62],[-.56,1.14],[-.32,1.83],[-.17,2.26],[-.09,2.34]],grey,S(64));
  for (let i=0;i<8;i++) {
    const t=(i+.5)*tau/8, u=rad(t), tg=cross(AX,u);
    for (let k=1;k<BACK.length;k++) {const [r0,h0]=BACK[k-1], [r1,h1]=BACK[k]; optics.prism([[r0,h0+.02],[r1,h1+.02],[r1,h1-.07],[r0,h0-.07]],-.035,.035,.012,shell,C,u,AX,tg);}
    if (fine()) for (const r of [.80,1.50,2.05]) for (const w of [-1,1]) {const h=r<1.14?-.63:-.56+(r-1.14)*.348-.07; optics.bolt(at(r,h,t,w*.05),mul(AX,-1),.014);}
  }
  const slopeN=t=>add(mul(rad(t),.3285),mul(AX,-.9446));
  for (let i=0;i<4;i++) {
    const t=(i+.5)*tau/4, u=rad(t), tg=cross(AX,u);
    optics.grillePanel(at(.88,-.56,t),mul(AX,-1),tg,.34,.40,.04,.025,shell);
    optics.grillePanel(at(1.485,-.44,t),slopeN(t),tg,.40,.50,.05,.03,shell);
  }
  for (const t of [Math.PI/2,-Math.PI/2]) {
    const u=rad(t), tg=cross(AX,u), along=unit(add(mul(u,.9446),mul(AX,.3285)));
    optics.obox(add(at(1.485,-.44,t),mul(slopeN(t),.06)),[.46,.30,.12],.025,grey,along,tg);
    if (coarse()) for (let k=0;k<4;k++) optics.box(add(at(1.30+k*.12,-.44+(k*.12-.185)*.348,t),mul(slopeN(t),.122)),[.03,.24,.006],black,along,tg);
  }
  // Optical rim: grey band, recessed seam, 16 armour panels on a dark substrate, layered inserts, fasteners, status dashes.
  optics.profile(C,AX,[[-.09,2.34],[-.016,2.345],[.003,2.33]],grey,S(72));
  optics.profile(C,AX,[[.003,2.33],[.036,2.33],[.051,2.345]],black,S(72));
  optics.profile(C,AX,[[.051,2.345],[.080,2.326],[.145,2.248],[.313,1.734],[.304,1.650]],black,S(72));
  optics.panels(C,AX,[[.057,2.345],[.095,2.345],[.161,2.265],[.331,1.74],[.321,1.654]],shell,16,.03,0);
  for (let i=0;i<16;i++) {
    const t=(i+.5)*tau/16, n=add(mul(AX,.951),mul(rad(t),.309));
    if (i%2===0) {
      if (mid()) optics.profile(C,AX,[[.1814,2.202],[.1928,2.2057],[.3084,1.8487],[.297,1.845]],grey,S(6),t-.12,.24,xAxis,true);
      if (fine()) for (const w of [-1,1]) optics.bolt(add(at(2.03,.252,t,w*.15),mul(n,.012)),n,.015);
    } else {
      if (mid()) optics.profile(C,AX,[[.1158,2.3356],[.1554,2.2876]],accent,S(12),t-.10,.20);
      if (fine()) for (const w of [-1,1]) optics.bolt(at(2.0,.2565,t,w*.16),n,.015);
    }
  }
  optics.profile(C,AX,[[.304,1.650],[.319,1.636],[.308,1.602],[.275,1.588]],chrome,S(64));
  optics.profile(C,AX,[[.275,1.588],[.206,1.548],[.157,1.496],[.145,1.476]],grey,S(64));
  // Gold collector: 16 outer and 8 inner petals on a dark substrate, chrome ring between the rows.
  const outer=[[.145,1.476],[.055,1.31],[-.08,1.02]], inner=[[-.08,1.02],[-.205,.69],[-.264,.389],[-.268,.351]];
  if (fine()) optics.profile(C,AX,[...outer,...inner.slice(1)].map(([h,r])=>[h-.012,r]),black,S(64));
  optics.panels(C,AX,outer,gold,16,.012,tau/32);
  optics.panels(C,AX,inner,gold,8,.016,0);
  // Flat-shaded facets: each petal reads as a set of mirror segments catching the light separately.
  for (const face of optics.faces) if (face.material===gold) delete face.normals;
  if (mid()) optics.profile(C,AX,[[-.075,1.05],[-.055,1.04],[-.055,1.00],[-.075,.99]],chrome,S(64));
  // Central receiver optic: chrome retaining ring, dark well and the receiver cone; the impact point is its apex (axial -0.362).
  optics.profile(C,AX,[[-.268,.351],[-.247,.335],[-.247,.304],[-.273,.291]],chrome,S(48));
  optics.profile(C,AX,[[-.273,.291],[-.31,.265],[-.337,.240],[-.342,.215]],black,S(48));
  optics.profile(C,AX,[[-.342,.215],[-.342,.172],[-.358,.105],[-.362,0]],chrome,S(40));
  for (let i=0;i<8;i++) {const t=(i+.5)*tau/8; optics.bolt(at(.32,-.247,t),AX,.012);}
  if (mid()) for (let i=0;i<4;i++) {const t=(i+.5)*tau/4, u=rad(t); optics.obox(at(.47,-.225,t),[.10,.07,.06],.012,grey,u,cross(AX,u));}
  // Open hub ring where the spokes meet (the beam passes through its bore to the impact point).
  const hub=P(0,0,.435);
  optics.profile(hub,AX,[[-.06,.16],[-.06,.30],[-.04,.32],[.04,.32],[.06,.30],[.06,.16]],grey,S(40));
  optics.profile(hub,AX,[[.06,.16],[-.06,.16]],chrome,S(40));
  for (let i=0;i<8;i++) {const t=(i+.5)*tau/8; optics.bolt(at(.24,.495,t),AX,.013);}
  // Four reinforced spokes: armoured box beam, under-rail, chrome tension rods, clamp collar, bezel post, rim mounting housing.
  for (let i=0;i<4;i++) {
    const t=i*tau/4, u=rad(t), tg=cross(AX,u), A=(r,h,w=0)=>at(r,h,t,w);
    optics.obox(A(.37,.435),[.14,.20,.15],.02,shell,u,tg);
    optics.obox(A(1.24,.435),[1.76,.12,.10],.025,shell,u,tg);
    optics.obox(A(1.24,.37),[1.64,.07,.04],.01,dark,u,tg);
    if (mid()) for (const w of [-.085,.085]) optics.rod(A(.45,.43,w),A(2.08,.43,w),.018,chrome,S(8));
    optics.obox(A(1.24,.435),[.14,.17,.15],.02,dark,u,tg);
    optics.obox(A(1.95,.33),[.12,.22,.13],.02,dark,u,tg);
    optics.obox(A(2.275,.195),[.39,.40,.43],.03,dark,u,tg);
    optics.obox(A(2.26,.44),[.28,.26,.07],.02,yellow,u,tg);
    for (const w of [-1,1]) {
      optics.obox(A(2.27,.18,w*.205),[.30,.02,.30],.006,shell,u,tg);
      if (mid()) optics.box(A(2.27,.27,w*.2165),[.20,.006,.035],accent,u,tg);
    }
    if (fine()) for (const [a,b] of corners) optics.bolt(A(2.26+a*.09,.475,b*.08),AX,.014);
  }
  // Trunnions: strut from the rim bracket to the axle, layered chrome cap facing the yoke bearing.
  for (const s of [-1,1]) {
    optics.obox(P(s*2.16,0,-.12),[.20,.30,.24],.025,shell,xAxis,V);
    optics.rod([s*2.30,0,0],P(s*2.15,0,-.12),.12,dark,S(16));
    optics.profile([s*2.355,0,0],[s,0,0],[[0,0],[0,.171],[.02,.18],[.085,.18],[.105,.16],[.105,0]],chrome,S(24),0,tau,yAxis);
    if (mid()) for (const k of [-1,1]) {const t=s>0?0:Math.PI; optics.tube([at(.62,-.64,t,k*.10),at(1.14,-.63,t,k*.10),at(1.83,-.39,t,k*.10),P(s*2.07,s*k*.10,-.27)],.03,rubber,8,5,[.5]);}
  }
  stage=0;
}

function half(faces,right) {
  const inside = p => right ? p[0]>=0 : p[0]<=0;
  return faces.flatMap(face=>{
    if(face.points.every(inside)) return [face];
    const out=[], normals=[];
    for(let i=0;i<face.points.length;i++){
      const k=(i+1)%face.points.length, a=face.points[i], b=face.points[k];
      if(inside(a)) { out.push(a); normals.push(face.normals?.[i]); }
      if(a[0]*b[0]<0) { const t=-a[0]/(b[0]-a[0]); out.push(lerp(a,b,t)); normals.push(face.normals&&unit(lerp(face.normals[i],face.normals[k],t))); }
    }
    return out.length>=3 ? [{points:out,material:face.material,stage:face.stage,normals:face.normals&&normals,uv:face.uv}] : [];
  });
}

function fbx(groups, single=false) {
  const header = fs.readFileSync(path.join(source,asset,'RX/LaserPowerRX.fbx'),'utf8').split('Objects:')[0];
  const mat = f => single ? shell : f.material;
  const materials = [...new Set(groups.flatMap(g=>g.faces.map(mat)))];
  const data = (key, values) => `${key}: *${values.length} { a: ${values.map(v=>Number(v.toFixed(7))).join(',')} }`;
  const objects=[], links=[];
  let triangles=0;
  groups.forEach(({name,group,section,faces,pivot=[0,0,0],fracture},index)=>{
    const vertices=[], polygons=[], normals=[], uv=[], uvIndices=[], surface=[];
    for(const face of faces){
      const scale = uvScale[face.material] ?? .25;
      for(let i=1;i<face.points.length-1;i++){
        const indices=[0,i,i+1];
        const points=indices.map(k=>face.points[k]);
        const normal=cross(sub(points[1],points[0]),sub(points[2],points[0]));
        if(Math.hypot(...normal)<1e-9) continue;
        const start=vertices.length/3, n=unit(normal);
        const projection = n.map(Math.abs).indexOf(Math.max(...n.map(Math.abs)));
        points.forEach((point,j)=>{
          vertices.push(...toGame(sub(point,pivot)));
          normals.push(...toGame(face.normals?.[indices[j]]??n));
          uv.push(...(face.uv && !single ? face.uv[indices[j]] : point.filter((_,k)=>k!==projection).map(v=>v*scale+.5)));
          uvIndices.push(start+j);
        });
        polygons.push(start,start+1,-start-3);
        surface.push(materials.indexOf(mat(face)));
        triangles++;
      }
    }
    const g=10+index, m=20+index;
    objects.push(`Geometry: ${g}, "Geometry::${name}", "Mesh" {
      ${data('Vertices',vertices)}
      ${data('PolygonVertexIndex',polygons)}
      LayerElementNormal: 0 { Version: 101 Name: "" MappingInformationType: "ByPolygonVertex" ReferenceInformationType: "Direct" ${data('Normals',normals)} }
      LayerElementUV: 0 { Version: 101 Name: "UVMap" MappingInformationType: "ByPolygonVertex" ReferenceInformationType: "IndexToDirect" ${data('UV',uv)} ${data('UVIndex',uvIndices)} }
      LayerElementMaterial: 0 { Version: 101 Name: "" MappingInformationType: "ByPolygon" ReferenceInformationType: "IndexToDirect" ${data('Materials',surface)} }
      Layer: 0 { Version: 100 LayerElement: { Type: "LayerElementNormal" TypedIndex: 0 } LayerElement: { Type: "LayerElementUV" TypedIndex: 0 } LayerElement: { Type: "LayerElementMaterial" TypedIndex: 0 } }
    }`);
    const sec=section?` P: "SECTION", "KString", "", "U", "${section}"`:'';
    const prop=fracture?`Properties70: { P: "GROUP", "KString", "", "U", "${group??name}"${sec} }`:(sec?`Properties70: {${sec} }`:'');
    objects.push(`Model: ${m}, "Model::${name}", "Mesh" { Version: 232 ${prop} Shading: T Culling: "CullingOff" }`);
    links.push(`C: "OO",${g},${m}`, ...materials.map((_,i)=>`C: "OO",${100+i},${m}`), `C: "OO",${m},0`);
  });
  materials.forEach((name,i)=>objects.push(`Material: ${100+i}, "Material::${name}", "" { Version: 102 ShadingModel: "phong" MultiLayer: 0 }`));
  return {materials, triangles, contents:`${header}Objects: {\n${objects.join('\n')}\n}\nConnections: {\n${links.join('\n')}\n}\n`};
}

function meta(template, file, id) {
  const value=read(template);
  value.$Value.AssetID=id;
  value.$Value.InternalItems[0].FileHash=createHash('md5').update(fs.readFileSync(file)).digest('base64');
  write(file+'.meta',value);
}
const guid = seed => { const h = createHash('sha1').update(seed).digest('hex'); return `${h.slice(0,8)}-${h.slice(8,12)}-5${h.slice(13,16)}-8${h.slice(17,20)}-${h.slice(20,32)}`; };

// Lower LODs fold minor materials into their neighbours so each level stays inside the per-LOD material budget.
const fold = {2:{[grille]:black,[brushed]:chrome,[stripes]:yellow,[rubber]:black,Terminal:black}};
const remap = (faces,q) => fold[q] ? faces.map(f=>({...f,material:fold[q][f.material]??f.material,uv:fold[q][f.material]?undefined:f.uv})) : faces;

// Polished gold collector: vanilla GoldThread (its pure-metal texels average albedo .79,.63,.30 sRGB, roughness .25), brighter, richer and smoother.
// cm = albedo RGB + metalness 1 (+ constant 1 as in vanilla); nr = flat normal + roughness .18; add = AO 1, no emission.
const goldTemplate = path.join(vanilla,'Components/Simple/GoldThread/Materials/GoldThread');
const collector = read(goldTemplate+'.def');
collector.$Value.Guid=refs[gold];
for(const [suffix,slot,id,channels] of [
  ['cm','ColorMetalTexture','50053300-313a-445a-8d35-c6c93dbff94f',[.95,.70,.26,1,1]],
  ['nr','NormalRoughnessTexture','a9106ce6-8a4c-42ea-904c-e0ed341d3a29',[.49804,.49804,1,.18]],
  ['add','ExtensionsTexture','25b3d086-f4e6-4047-805f-130f227aa8c2',[1,0,0,1]]
]){
  const template=goldTemplate+'_'+suffix+'.comptex';
  const texture=read(template);
  const sources=texture.$Value.PresetModel.TextureSourceModels;
  assert.equal(sources.length,channels.length);
  sources.forEach((source,index)=>Object.assign(source,{
    Texture:null, ConstantValue:channels[index], SourceSelection:'Constant'
  }));
  const file=path.join(output,gold+'_'+suffix+'.comptex');
  write(file,texture);
  meta(path.join(source,asset,'RX/LaserPowerRX.fbx.meta'),file,id);
  collector.$Value[slot]='{G}'+id;
}
const collectorFile=path.join(output,gold+'.def');
write(collectorFile,collector);
meta(path.join(source,asset,'RX/LaserPowerRX.fbx.meta'),collectorFile,refs[gold]);

const name='LaserPowerRX';
const stem=path.join(output,name);
const original=path.join(source,asset,'RX',name+'.fbx.meta');
const raised=[0,0,3.95];
const LODS=[0,1,2,3,4];
const built={};
let screen;
for (const q of LODS) {
  Q=q;
  const base=mesh(), optic=mesh(), yoke=mesh();
  const c=buildBase(base); if (q===0) screen=c;
  buildYoke(yoke);
  buildOptics(optic);
  const move=(face,offset)=>({...face,points:face.points.map(point=>add(point,offset))});
  // The fractured last LOD (budget 58 triangles) keeps base and dish only.
  const whole=[...base.faces,...optic.faces.map(face=>move(face,raised)),...(q===4?[]:yoke.faces).map(face=>move(face,raised))];
  built[q]={base:remap(base.faces,q),optic:remap(optic.faces,q),yoke:remap(yoke.faces,q),whole:remap(whole,q),pivot:[0,0,0]};
}

// ---------------------------------------------------------------- checks
const B=built[0];
const finite = faces => faces.every(f=>f.points.every(p=>p.every(Number.isFinite)));
assert(finite(B.base)&&finite(B.optic)&&finite(B.yoke), 'finite geometry');
assert(B.base.every(f=>f.points.every(p=>p.every((v,i)=>Math.abs(v)<=(i===2?1.25:2.5)+1e-7))), 'RX base inside its 5 x 5 x 2.5 m cell');
// Optics in game coordinates (pivot origin) must stay inside the slice envelopes OpticalTracking.RxSweep and the optics collider.
const sweep=[[-1.978,-2.547,-0.452,1.978,-1.350,0.421],[-2.283,-1.350,-0.710,2.283,-0.649,0.440],[-2.470,-0.650,-1.030,2.470,0.651,0.326],[-2.206,0.649,-1.162,2.206,1.350,-0.034],[-1.798,1.350,-1.308,1.798,2.274,-0.317]];
// The approved RX dish already reached up to 0.199 m outside these slices (committed LaserPowerRX_Optics.fbx); the redesign must not reach further.
const excess=g=>Math.min(...sweep.map(box=>Math.hypot(...[0,1,2].map(k=>Math.max(box[k]-g[k],g[k]-box[k+3],0)))));
const worstSweep=B.optic.flatMap(f=>f.points).map(p=>[excess(toGame(p)),toGame(p)]).reduce((m,x)=>x[0]>m[0]?x:m,[0]);
assert(worstSweep[0]<=.20, `optics ${worstSweep[0].toFixed(3)} m outside RxSweep at ${worstSweep[1].map(v=>v.toFixed(3))}`);
// Surface samples every 8 cm (vertices alone miss large faces).
const sample=(faces,step)=>{
  const out=[];
  for (const f of faces) for (let k=1;k<f.points.length-1;k++) {
    const [a,b,d]=[f.points[0],f.points[k],f.points[k+1]];
    const m=Math.max(1,Math.ceil(Math.max(Math.hypot(...sub(b,a)),Math.hypot(...sub(d,a)))/step));
    for (let i=0;i<=m;i++) for (let j=0;j<=m-i;j++) out.push(add(a,add(mul(sub(b,a),i/m),mul(sub(d,a),j/m))));
  }
  return out;
};
const dish=sample(B.optic,.08);
// Elevation -30..+90 deg: dish against the cross beam, feet and knees; outboard of |x| 2.48 only the coaxial trunnion is allowed.
const inPoly=(poly,x,z)=>{const s=Math.sign(poly.reduce((t,[a,b],i)=>{const [c,d]=poly[(i+1)%poly.length]; return t+a*d-c*b;},0)); return poly.every(([a,b],i)=>{const [c,d]=poly[(i+1)%poly.length]; return s*((c-a)*(z-b)-(d-b)*(x-a))>=0;});};
const feet=[FOOT,KNEE].flatMap(p=>[p,p.map(([x,z])=>[-x,z])]);
let overBeam=Infinity;
const dishLow=new Map();
for (let deg=-30;deg<=90.001;deg+=2.5) {
  const theta=deg*Math.PI/180-(Math.PI/2-tilt), cs=Math.cos(theta), sn=Math.sin(theta);
  for (const p of dish) {
    const y=-p[1], z=-p[2];
    const q=[p[0],-(y*cs-z*sn),-(y*sn+z*cs)], kq=Math.round(Math.hypot(q[0],q[1])/.05);
    dishLow.set(kq,Math.min(dishLow.get(kq)??9,q[2]+raised[2]));
    if (Math.abs(q[0])<=2.58 && Math.abs(q[1])<=.26) { overBeam=Math.min(overBeam,q[2]+2.62); assert(q[2]>-2.62, `dish hits the beam at ${deg} deg: ${q.map(v=>v.toFixed(3))}`); }
    if (Math.abs(q[1])<=.46) for (const poly of feet) assert(!inPoly(poly,q[0],q[2]), `dish hits a foot at ${deg} deg: ${q.map(v=>v.toFixed(3))}`);
    assert(Math.abs(q[0])<=2.48 || Math.hypot(q[1],q[2])<.20, `dish reaches the arms at ${deg} deg: ${q.map(v=>v.toFixed(3))}`);
  }
}
// Yoke cables pass under the beam level: outside the dish's largest radius about the elevation axis.
const dishRho=dish.filter(p=>Math.abs(p[0])<=2.48).reduce((m,p)=>Math.max(m,Math.hypot(p[1],p[2])),0);
const cableRho=Math.min(...B.yoke.filter(f=>f.material===rubber).flatMap(f=>f.points).filter(p=>Math.abs(p[0])<2.48).map(p=>Math.hypot(p[1],p[2])));
assert(cableRho>dishRho+.02, `yoke cables (${cableRho.toFixed(3)}) inside the dish radius (${dishRho.toFixed(3)})`);
// Azimuth 360 deg: every yoke sample stays above the base at its own radius.
const bins=new Map();
for (const p of sample(B.base,.08)) {const k=Math.round(Math.hypot(p[0],p[1])/.05); bins.set(k,Math.max(bins.get(k)??-9,p[2]));}
let overBase=Infinity;
for (const p of sample(B.yoke,.1)) {
  const k=Math.round(Math.hypot(p[0],p[1])/.05), top=Math.max(bins.get(k-1)??-9,bins.get(k)??-9,bins.get(k+1)??-9);
  overBase=Math.min(overBase,p[2]+raised[2]-top);
}
// Dish over the elevation range and 360 degrees of yaw: the base (antenna included) stays below the lowest dish point at each radius.
let dishOverBase=Infinity;
for (const [k,z] of dishLow) for (const j of [k-1,k,k+1]) if (bins.has(j)) dishOverBase=Math.min(dishOverBase,z-bins.get(j));
assert(dishOverBase>=.05, `dish sweep only ${dishOverBase.toFixed(3)} m above the base`);
assert(overBase>=.03, `yoke over base ${overBase.toFixed(3)} m`);
console.log(`RxSweep excess ${worstSweep[0].toFixed(3)} m (approved RX 0.199) at ${worstSweep[1].map(v=>v.toFixed(2))}`);
console.log(`clearance: dish over beam ${overBeam.toFixed(3)} m, dish radius ${dishRho.toFixed(3)} / cables ${cableRho.toFixed(3)} m, yoke over base ${overBase.toFixed(3)} m, dish sweep over base ${dishOverBase.toFixed(3)} m, ${dish.length} dish samples`);

// ---------------------------------------------------------------- write models
const suffixes = {
  '':       q=>[{name:name+'_Base',faces:built[q].base.filter(f=>f.stage!==3)},...(q<2?[{name:name+'_Terminal',section:'TerminalRight',faces:built[q].base.filter(f=>f.stage===3)}]:[{name:name+'_Terminal',faces:built[q].base.filter(f=>f.stage===3)}])],
  '_Optics':q=>[{name:name+'_Optics',faces:built[q].optic,pivot:built[q].pivot}],
  '_Yoke':  q=>[{name:name+'_Yoke',faces:built[q].yoke}],
  '_Fractured':q=>[false,true].flatMap((right,i)=>[0,1,2,3].map(s=>({name:`Fracture_0${i+1}_S${s}`,group:'Fracture_0'+(i+1),section:s===3&&q<2?'TerminalRight':undefined,faces:half(built[q].whole,right).filter(f=>f.stage===s),fracture:true})).filter(g=>g.faces.length)),
};
const levelsOf={'':LODS};
const report={};
for (const [suffix,groups] of Object.entries(suffixes)) {
  const file=stem+suffix+'.fbx';
  const id=suffix==='_Yoke'?'aec5b60a-b24f-4472-ad6d-f5e47265084e':read(file+'.meta').$Value.AssetID;
  const levels=levelsOf[suffix]??LODS;
  const lods=levels.map((q,i)=>{
    const geometry=fbx(groups(q).filter(g=>g.faces.length), i===levels.length-1);
    const lodFile=i?`${stem}${suffix}_LOD${i}.fbx`:file, lodId=i?guid(`RX${suffix}_LOD${i}-fbx`):id;
    fs.writeFileSync(lodFile,geometry.contents);
    meta(original,lodFile,lodId);
    return {...geometry,id:lodId};
  });
  report[name+suffix]=lods.map(l=>`${l.triangles} tris / ${l.materials.length} mat`);

  const part=suffix==='_Optics'||suffix==='_Yoke';
  const modelFile=stem+suffix+'.model', doc=read(part?stem+'.model':modelFile);
  const first=doc.$Value.GeometryAssets[0];
  if(part){
    doc.$Value.SuggestedModelSize=null;
    doc.$Value.CollisionShapesAsset={AssetReference:'{G}'+read(path.join(source,asset,'RX',name+suffix+'_collision.gltf.meta')).$Value.AssetID,GroupsByFracture:[],GeneratePreciseCollider:true};
    first.Transformations.Translation={X:0,Y:0,Z:0};
  }
  const zero={Translation:{X:0,Y:0,Z:0},Rotation:{X:0,Y:0,Z:0},Scale:1};
  doc.$Value.GeometryAssets=lods.map((l,q)=>({AssetReference:'{G}'+l.id,UsedMaterials:l.materials,Transformations:q?zero:first.Transformations}));
  const all=[...new Set(lods.flatMap(l=>l.materials))];
  doc.$Value.MaterialAssignments=all.map(MaterialName=>({MaterialName,MaterialReference:refs[MaterialName]}));
  write(modelFile,doc);
  if(suffix==='_Optics') meta(original,modelFile,'dc09351e-a09a-4498-86b4-7acb4b1f307e');
  else if(suffix==='_Yoke') meta(original,modelFile,'75cf95d3-bc7c-46c8-a422-34379e23ee31');
  else meta(modelFile+'.meta',modelFile,read(modelFile+'.meta').$Value.AssetID);
}
console.log(JSON.stringify(report,null,1));

// Terminal interaction dummy at the console screen (model geometry and the block definition share the SDK's 0.125 m offset).
const battery = read(path.join(vanilla,'Blocks/Batteries/Battery/250/Battery250_BlockModelDefinition.partialdef'));
const terminal = battery.$Value.Manipulator.Dummies.Changed.find(item=>item.Value?.Name==='TerminalRight').Value;
const g = toGame(screen);
terminal.Transform.Transform.Position={X:+(g[0]+.125).toFixed(3),Y:+(g[1]+.125).toFixed(3),Z:+(g[2]+.125).toFixed(3)};
terminal.Scale={X:.2,Y:.44,Z:.36};
terminal.SupportingFracture={Id:'Fracture_02'};
terminal.HighlightSection={Id:'TerminalRight'};
const block = stem+'_BlockModelDefinition.partialdef';
const blockDoc = read(block);
const dummies = blockDoc.$Value.Manipulator.Dummies;
const key = 'ba4b709c-998c-4aeb-adb1-863c44a83ed8';
const index = dummies.Keys.includes(key) ? dummies.Keys.indexOf(key) : dummies.Keys.push(key)-1;
dummies.Changed = dummies.Changed.filter(item=>item.Value?.Name!=='TerminalRight');
dummies.Changed.push({Kind:'Insert',Index:index,Value:terminal});
write(block,blockDoc);
meta(block+'.meta',block,read(block+'.meta').$Value.AssetID);
