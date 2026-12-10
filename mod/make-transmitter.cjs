const fs = require('node:fs');
const path = require('node:path');
const {createHash} = require('node:crypto');
const assert = require('node:assert/strict');

// Generates the TX models (base, yoke, optics, fractured whole) with LODs into a staging copy of Assets/TX.
// Run with a staging directory and optionally the path to the SDK project.
// Asset IDs, pivots and file names are kept; the subpart envelopes used by Game/OpticalTracking.cs are asserted.
const source = process.argv[3] ?? path.join(__dirname, 'LaserPowerEndpoints');
const vanilla = 'C:/Program Files (x86)/Steam/steamapps/common/Space Engineers 2 - Mod SDK/GameData/Vanilla/Assets';
const output = process.argv[2];
assert(output, 'Usage: node make-transmitter.cjs <staging-directory> [SDK-project-directory]');
assert(path.resolve(output)!==path.resolve(source, 'Assets/TX'), 'Stage before replacing SDK assets');
fs.cpSync(path.join(source,'Assets/TX'),output,{recursive:true});
const read = file => JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
const write = (file, value) => fs.writeFileSync(file, JSON.stringify(value, null, 2) + '\n');
const asset = 'Assets';
const refs = {};
for (const name of ['PaintedMetalColorable','PaintedMetalGrey','PaintedMetalDarker','Chrome','Rubber','EmissiveOff','Terminal','PaintedMetalYellow','WarningStripes','BrushedMetal','GratingMetallic']) {
  refs[name] = read(path.join(vanilla, 'BlockMaterials', name + '.def')).$Value.Guid;
}
// Light armour takes the block paint; graphite (PaintedMetalGrey) for machinery; near-black (PaintedMetalDarker) only for recesses.
const shell = 'PaintedMetalColorable', grey = 'PaintedMetalGrey', dark = grey, black = 'PaintedMetalDarker';
const chrome = 'Chrome', rubber = 'Rubber', yellow = 'PaintedMetalYellow', stripes = 'WarningStripes';
const brushed = 'BrushedMetal', grille = 'GratingMetallic', status = 'EmissiveOff';
const cyan = 'LaserPowerCyanLens';
refs[cyan] = read(path.join(source,asset,'TX',cyan+'.def')).$Value.Guid;
// Accent lights are part of the status-light part: the plugin swaps EmissiveOff for the red/amber/cyan/green state on base, yoke and optics.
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
    if (e<=.0015 || Q>=3) return box(center,[sx,sy,sz],material,u,v);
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
    const tiers = e>.0015 && Q<3 ? [[inset(e),t0],[poly,t0+e],[poly,t1-e],[inset(e),t1]] : [[poly,t0],[poly,t1]];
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

// ---------------------------------------------------------------- static base (block centre origin, z up)
function buildBase(base) {
  const O=[0,0,0];
  stage=0;
  // Last LOD (vanilla budget 32 triangles): a hexagonal frustum, corners on the x = 0 fracture plane so halves need no clipping.
  if (Q===4) { base.profile(O,up,[[-2.5,0],[-2.5,2.4],[-.6,1.0],[-.6,0]],shell,6,Math.PI/6); return; }
  if (Q===3) {
    // Silhouette proxy: plinth, drum and stator in one profile, side housings, status lights and the console.
    base.profile(O,up,[[-2.5,0],[-2.5,2.42],[-2.38,2.42],[-2.06,2.2],[-2.06,1.43],[-1.24,1.43],[-1.13,1.31],[-1.04,1.0],[-.585,.9],[-.585,0]],shell,12);
    for (const s of [-1,1]) {
      base.box([s*1.77,0,-.78],[.86,1.24,.96],shell);
      base.box([s*1.79,0,-1.66],[.70,.96,.80],shell);
      base.box([0,s*1.468,-1.46],[.32,.012,.06],status);
    }
    radio(base);
    return terminalConsole(base);
  }
  // Tiered mounting plinth: bolted flange, segmented armour ring with recessed grilles and hazard inserts, deck.
  base.profile(O,up,[[-2.5,0],[-2.5,2.38],[-2.48,2.42],[-2.40,2.42],[-2.38,2.38],[-2.38,2.18]],dark,S(72));
  base.profile(O,up,[[-2.38,2.18],[-2.07,2.18]],black,S(72));
  base.panels(O,up,[[-2.38,2.18],[-2.38,2.22],[-2.35,2.25],[-2.12,2.25],[-2.09,2.22],[-2.09,2.18]],shell,8,.26,tau/16);
  base.profile(O,up,[[-2.09,2.21],[-2.07,2.19],[-2.06,2.16],[-2.06,0]],shell,S(72));
  if (mid()) for (let i=0;i<8;i++) {
    const t=i*tau/8+tau/16, w=.26-.06;
    base.profile(O,up,[[-2.33,2.18],[-2.33,2.205],[-2.15,2.205],[-2.15,2.18]],i%2?stripes:black,S(6),t-w/2,w,xAxis,true);
    if (i%2===0) base.profile(O,up,[[-2.31,2.207],[-2.17,2.207]],grille,S(6),t-w/2+.01,w-.02);
  }
  if (mid()) for (let i=0;i<8;i++) base.profile(O,up,[[-2.465,2.421],[-2.435,2.421]],accent,S(8),i*tau/8+tau/16-.09,.18);
  for (let i=0;i<32;i++) {const t=(i+.5)*tau/32; base.bolt([2.30*Math.cos(t),2.30*Math.sin(t),-2.38],up,.03);}
  for (const t of [60,120,240,300]) if (mid()) base.profile(O,up,[[-2.058,2.12],[-2.058,1.96]],stripes,S(10),t*Math.PI/180-.2,.4);
  // Deck gussets bracing the drum.
  if (coarse()) for (let i=0;i<16;i++) {
    const t=(i+.5)*tau/16, R=[Math.cos(t),Math.sin(t),0], T=[-Math.sin(t),Math.cos(t),0];
    if (Math.abs(Math.cos(t))>.8 || i%2) continue;
    base.prism([[1.40,-2.06],[1.80,-2.06],[1.80,-1.98],[1.40,-1.72]],-.06,.06,.02,shell,O,R,up,T);
    if (fine()) base.bolt(add(mul(R,1.62),[0,0,-1.98]),up,.02);
  }
  // Static lower rotary drum: armour staves with vent channels, top ring, cyan service band, chrome race.
  base.profile(O,up,[[-2.06,1.47],[-2.02,1.47],[-2.02,1.36]],dark,S(56));
  base.profile(O,up,[[-2.02,1.36],[-1.21,1.36]],black,S(56));
  base.panels(O,up,[[-2.02,1.36],[-2.02,1.40],[-1.99,1.43],[-1.27,1.43],[-1.24,1.40],[-1.24,1.36]],shell,12,.17,-tau/24);
  if (mid()) for (let i=0;i<12;i++) base.profile(O,up,[[-1.94,1.385],[-1.32,1.385]],grille,S(4),(i+.5)*tau/12-.06,.12);
  base.profile(O,up,[[-1.24,1.36],[-1.24,1.46],[-1.22,1.485],[-1.15,1.485],[-1.13,1.45],[-1.13,1.31]],dark,S(56));
  if (mid()) base.profile(O,up,[[-1.13,1.312],[-1.095,1.312]],accent,S(56));
  base.profile(O,up,[[-1.095,1.31],[-1.095,1.345],[-1.075,1.36],[-1.055,1.36],[-1.04,1.34],[-1.04,.98]],chrome,S(56));
  for (let i=0;i<24;i++) {const t=(i+.5)*tau/24; base.bolt([1.40*Math.cos(t),1.40*Math.sin(t),-1.13],up,.022);}
  // Static stator: finned motor housing and bearing race under the yoke rotor.
  base.profile(O,up,[[-1.04,.98],[-.66,.98],[-.645,.96],[-.645,.82]],brushed,S(48));
  if (coarse()) for (let i=0;i<40;i++) {
    const t=(i+.5)*tau/40, cs=Math.cos(t), sn=Math.sin(t);
    base.box([1.0*cs,1.0*sn,-.85],[.05,.018,.30],black,[cs,sn,0],[-sn,cs,0]);
  }
  base.profile(O,up,[[-1.02,.98],[-1.02,1.03],[-.99,1.03],[-.99,.98]],dark,S(48));
  base.profile(O,up,[[-.71,.98],[-.71,1.03],[-.68,1.03],[-.68,.98]],dark,S(48));
  base.profile(O,up,[[-.645,.86],[-.605,.86],[-.585,.83],[-.585,.70]],brushed,S(48));
  // Status lights (recoloured by the plugin through the EmissiveOff part) on the front and rear staves.
  for (const s of [-1,1]) {
    base.obox([0,s*1.442,-1.46],[.40,.05,.16],.012,dark);
    base.box([0,s*1.468,-1.46],[.32,.012,.06],status);
    if (fine()) for (const x of [-.17,.17]) base.bolt([x,s*1.468,-1.40],[0,s,0],.012);
  }
  // Side service housings: armoured box with framed grille, vents, bolted lid, pedestal and conduits into the plinth.
  for (const s of [-1,1]) {
    const X = x => s*x;
    base.obox([X(1.77),0,-.78],[.86,1.24,.96],.05,shell);
    base.obox([X(1.78),0,-.262],[.74,1.08,.05],.018,grey);
    if (fine()) for (const [a,b] of corners) base.bolt([X(1.78)+a*.32,b*.48,-.237],up,.018);
    base.prism([[-.48,-2.06],[.48,-2.06],[.48,-1.26],[-.48,-1.26]],X(1.44),X(2.14),.025,shell,[0,0,0],yAxis,up,xAxis);
    base.obox([X(2.14),0,-1.62],[.03,.72,.56],.01,dark);
    if (coarse() && s<0) for (let i=0;i<6;i++) base.box([X(2.158),0,-1.42-i*.08],[.012,.60,.03],black);
    if (fine()) for (const [a,b] of corners) base.bolt([X(2.142),a*.42,-1.62+b*.32],[s,0,0],.016);
    base.grillePanel([X(2.20),0,-.80],[s,0,0],yAxis,.96,.66,.07,.05,shell);
    if (mid()) base.box([X(2.253),-.30,-.505],[.008,.24,.03],accent);
    for (const y of [-1,1]) if (coarse()) for (let i=0;i<4;i++) base.box([X(1.77),y*.623,-.98+i*.06],[.56,.012,.025],black);
    if (mid()) for (const k of [-1,1]) base.tube([[X(1.85+k*.1),.60,-1.05],[X(1.86+k*.1),.85,-1.25],[X(1.84+k*.1),.98,-1.65],[X(1.82+k*.1),1.0,-2.05]],.04,rubber,10,5,[.45]);
  }
  radio(base);
  return terminalConsole(base);
}

// Control terminal: wall console on the +X housing pedestal, under the service housing; screen faces +X, tilted up 35 degrees.
function terminalConsole(base) {
  const o=[2.14,0,-1.805];
  for (const y of [-.24,.24]) base.prism([[0,-.06],[.16,-.06],[0,-.22]],y-.015,y+.015,.006,dark,o,xAxis,up,yAxis);
  return lectern(base,o,[[0,-.06],[.20,-.06],[.30,.04],[.04,.41],[0,.41]],2,.30,dark,shell);
}

// Radio link antenna on a bracket at the -X service housing, outside the optics sweep.
function radio(base) {
  base.obox([-2.29,-.50,-.36],[.18,.12,.16],.01,dark);
  antenna(base,[-2.31,-.50,-.28],.75);
}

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

// ---------------------------------------------------------------- yoke (azimuth rotor + gimbal arms), origin on the elevation axis
function buildYoke(yoke) {
  const O=[0,0,0];
  stage=0;
  // Last LOD (vanilla budget 32 triangles): the two arms.
  if (Q===4) { for (const s of [-1,1]) yoke.box([s*1.575,0,-1.11],[.25,1.04,2.94],shell); return; }
  if (Q===3) {
    // Silhouette proxy: rotor and turntable, beam, arms with feet, service housings, bearings and drive pods.
    yoke.profile(O,up,[[-3.265,0],[-3.265,.80],[-2.74,.80],[-2.66,1.20],[-2.575,1.20],[-2.575,0]],shell,12);
    yoke.box([0,0,-2.49],[3.18,.62,.17],shell);
    for (const s of [-1,1]) {
      const X = x => s*x, ax=[s,0,0];
      yoke.prism([[-.52,-2.42],[.52,-2.42],[.46,-1.85],[.34,.20],[.24,.36],[-.24,.36],[-.34,.20],[-.46,-1.85]],X(1.45),X(1.70),0,shell,O,yAxis,up,xAxis);
      yoke.prism([[1.50,-2.42],[1.90,-2.42],[1.90,-2.18],[1.70,-1.96],[1.50,-1.96]].map(([x,z])=>[s*x,z]),-.30,.30,0,shell,O,xAxis,up,yAxis);
      yoke.box([X(1.85),0,-1.62],[.32,.66,.66],shell);
      yoke.profile([X(1.45),0,0],ax,[[0,0],[0,.49],[.23,.49],[.38,.30],[.38,0]],shell,8,0,tau,yAxis);
      yoke.profile([X(1.64),0,-.64],ax,[[0,0],[0,.20],[.37,.20],[.37,0]],shell,6,0,tau,yAxis);
    }
    return;
  }
  // Rotor drum: bearing race, slotted rotor, cyan data ring, chrome band, bolted ring and slewing ring under the beam.
  yoke.profile(O,up,[[-3.265,.60],[-3.265,.78],[-3.245,.80],[-3.215,.80],[-3.215,.70]],brushed,S(48));
  yoke.profile(O,up,[[-3.215,.70],[-3.20,.73],[-2.90,.73],[-2.88,.70]],shell,S(48));
  if (coarse()) for (let i=0;i<16;i++) {
    const t=(i+.5)*tau/16, cs=Math.cos(t), sn=Math.sin(t);
    if (i%4!==1) yoke.box([.731*cs,.731*sn,-3.08],[.012,.06,.20],black,[cs,sn,0],[-sn,cs,0]);
  }
  if (mid()) yoke.profile(O,up,[[-2.96,.733],[-2.935,.733]],accent,S(48));
  yoke.profile(O,up,[[-2.88,.70],[-2.88,.745],[-2.84,.745],[-2.84,.70]],chrome,S(48));
  yoke.profile(O,up,[[-2.84,.70],[-2.84,.72],[-2.76,.72],[-2.74,.70],[-2.74,.5]],dark,S(48));
  yoke.profile(O,up,[[-2.74,.5],[-2.74,.93],[-2.725,.95],[-2.635,.95],[-2.62,.93],[-2.62,.5]],brushed,S(56));
  for (let i=0;i<24;i++) {const t=(i+.5)*tau/24; yoke.bolt([.86*Math.cos(t),.86*Math.sin(t),-2.62],up,.018);}
  // Cross beam carrying the arms, with a recessed graphite deck and hazard strip.
  yoke.profile(O,up,[[-2.62,.94],[-2.66,.97],[-2.66,1.12],[-2.645,1.14],[-2.645,0]],dark,S(64));
  yoke.profile(O,up,[[-2.645,1.14],[-2.645,1.17],[-2.625,1.20],[-2.595,1.20],[-2.575,1.17],[-2.575,0]],shell,S(64));
  for (let i=0;i<16;i++) {const t=(i+.5)*tau/16; yoke.bolt([1.13*Math.cos(t),1.13*Math.sin(t),-2.575],up,.018);}
  yoke.obox([0,0,-2.49],[3.18,.62,.17],.035,shell);
  for (const y of [-1,1]) yoke.obox([0,y*.315,-2.52],[2.9,.03,.09],.01,dark);
  yoke.obox([0,0,-2.404],[2.5,.40,.012],.004,dark);
  if (mid()) yoke.box([0,0,-2.397],[.9,.12,.004],stripes);
  if (fine()) for (const x of [-1.05,-.6,.6,1.05]) for (const y of [-.15,.15]) yoke.bolt([x,y,-2.398],up,.018);
  for (const s of [-1,1]) {
    const X = x => s*x;
    // Arm: tapered plate with raised edge rails around a recessed graphite web.
    const poly=[[-.52,-2.42],[.52,-2.42],[.46,-1.85],[.38,-.95],[.34,.20],[.24,.36],[-.24,.36],[-.34,.20],[-.38,-.95],[-.46,-1.85]];
    yoke.prism(poly,X(1.45),X(1.62),.025,shell,O,yAxis,up,xAxis);
    yoke.prism([[-.28,-2.30],[.28,-2.30],[.24,-.95],[.22,-.30],[-.22,-.30],[-.24,-.95]],X(1.615),X(1.64),.006,dark,O,yAxis,up,xAxis);
    const edge=[[.52,-2.42],[.46,-1.85],[.38,-.95],[.34,.20]];
    for (const side of [-1,1]) for (let i=1;i<edge.length;i++) {
      const [a,b]=[edge[i-1],edge[i]], q=[[a[0]*side,a[1]],[b[0]*side,b[1]],[(b[0]-.11)*side,b[1]],[(a[0]-.12)*side,a[1]]];
      yoke.prism(q,X(1.615),X(1.70),.014,shell,O,yAxis,up,xAxis);
    }
    if (coarse()) for (const z of [-2.0,-1.45,-.9]) yoke.obox([X(1.63),0,z],[.04,.44-(z+2)*.04,.06],.01,grey);
    if (fine()) for (const z of [-2.1,-1.7,-1.3,-.9,-.5]) for (const y of [-1,1]) yoke.bolt([X(1.703),y*(.30+(-z-.5)*.07),z],[s,0,0],.016);
    if (fine()) for (const z of [-2.1,-1.5,-.9]) for (const y of [-.12,.12]) yoke.bolt([X(1.45),y,z],[-s,0,0],.02);
    // Foot bracket and knee block tying the arm to the beam.
    yoke.prism([[1.50,-2.42],[1.90,-2.42],[1.90,-2.18],[1.70,-1.96],[1.50,-1.96]].map(([x,z])=>[s*x,z]),-.30,.30,.02,dark,O,xAxis,up,yAxis);
    yoke.obox([X(1.33),0,-2.20],[.26,.50,.42],.03,dark);
    yoke.obox([X(1.33),0,-1.975],[.24,.46,.03],.01,grey);
    if (fine()) for (const y of [-.17,.17]) for (const z of [-2.06,-2.32]) yoke.bolt([X(1.33),y*1.5,z],[0,Math.sign(y),0],.018);
    // Lower service housing on the arm with a framed grille and indicator.
    yoke.obox([X(1.82),0,-1.62],[.26,.66,.66],.035,shell);
    yoke.grillePanel([X(1.95),0,-1.64],[s,0,0],yAxis,.58,.54,.06,.035,shell);
    if (mid()) yoke.box([X(1.986),0,-1.40],[.008,.20,.025],accent);
    for (const y of [-1,1]) if (coarse()) for (let i=0;i<3;i++) yoke.box([X(1.82),y*.331,-1.80+i*.06],[.16,.012,.025],black);
    // Elevation bearing: layered housing, bolted race, brushed ring, chrome cap, cyan accents, axle boss to the optics.
    const J=[X(1.45),0,0], ax=[s,0,0];
    yoke.profile(J,ax,[[0,0],[0,.46],[.03,.49],[.20,.49],[.23,.46],[.23,.40]],shell,S(48),0,tau,yAxis);
    yoke.profile(J,ax,[[.23,.40],[.27,.40],[.29,.37],[.29,.30]],dark,S(40),0,tau,yAxis);
    yoke.profile(J,ax,[[.29,.30],[.32,.29],[.34,.24],[.34,.17]],brushed,S(40),0,tau,yAxis);
    yoke.profile(J,ax,[[.34,.17],[.37,.15],[.38,.10],[.38,0]],chrome,S(32),0,tau,yAxis);
    for (let i=0;i<12;i++) {const t=i*tau/12; yoke.bolt([X(1.74),.345*Math.cos(t),.345*Math.sin(t)],ax,.022);}
    if (mid()) for (let i=0;i<8;i++) {const t=(i+.5)*tau/8; yoke.cylinder([X(1.682),.435*Math.cos(t),.435*Math.sin(t)],ax,.012,.022,accent,8,yAxis);}
    yoke.profile([X(1.34),0,0],ax,[[0,0],[0,.12],[.11,.12],[.11,0]],chrome,S(24),0,tau,yAxis);
    // Elevation drive: finned motor pod with end cap, belt cover to the bearing.
    yoke.obox([X(1.66),0,-.38],[.14,.22,.34],.02,dark);
    const D=[X(1.64),0,-.64];
    yoke.profile(D,ax,[[0,0],[0,.17],[.03,.20],[.30,.20],[.33,.17]],shell,S(32),0,tau,yAxis);
    if (coarse()) for (let i=0;i<5;i++) yoke.profile(D,ax,[[.06+i*.05,.20],[.06+i*.05,.225],[.08+i*.05,.225],[.08+i*.05,.20]],dark,S(32),0,tau,yAxis);
    yoke.profile(D,ax,[[.33,.17],[.33,.14],[.36,.13],[.37,.09],[.37,0]],chrome,S(24),0,tau,yAxis);
    // Power and control cables from the rotor drum along the arm to the elevation motor.
    if (mid()) for (const k of [-1,1]) yoke.tube([[X(.62),k*.36,-2.95],[X(.98),k*.38,-2.80],[X(1.25),k*.39,-2.66],[X(1.70),k*.56,-2.42],[X(1.74),k*.54,-2.0],[X(1.74),k*.38,-1.30],[X(1.74),k*.37,-.98],[X(1.76),k*.14,-.84]],.035,rubber,10,5,[.3,.62]);
  }
}

// ---------------------------------------------------------------- optics (elevating head), origin on the elevation axis, barrel along -y
function buildOptics(optics) {
  const O=[0,0,0], A=(a,x,h)=>[x,-a,h];
  stage=0;
  // Last LOD (vanilla budget 32 triangles): a hexagonal barrel.
  if (Q===4) { optics.profile(O,barrel,[[-2.2,0],[-2.2,1.1],[2.49,1.1],[2.49,0]],shell,6,Math.PI/6); return [0,0,0]; }
  if (Q===3) {
    // Silhouette proxy: barrel with cooler, hood and recessed lens; top housing; side pods; elevation joint bosses.
    optics.profile(O,barrel,[[-2.2,0],[-2.2,.99],[-2.06,1.08],[-1.55,1.10],[2.22,1.12],[2.30,1.12],[2.49,1.02],[2.46,.93],[2.24,.83],[1.98,.62],[1.964,0]],shell,12);
    optics.box(A(-.70,0,1.25),[.96,1.30,.40],shell);
    for (const s of [-1,1]) {
      optics.profile(A(-.86,s*1.02,-.36),barrel,[[-.84,0],[-.84,.35],[-.70,.37],[.62,.37],[.84,.28],[.84,0]],shell,8);
      stage=1;
      optics.profile([s*1.26,0,0],[s,0,0],[[-.125,0],[-.125,.44],[.118,.44],[.118,0]],shell,8,0,tau,yAxis);
      stage=0;
    }
    return [0,0,0];
  }
  // Rear heat-sink housing: dark core, finned cooler rings, armour straps, chrome transition band.
  optics.profile(O,barrel,[[-2.15,0],[-2.15,.90],[-2.13,.96],[-2.10,.99],[-1.50,.99]],dark,S(56));
  if (coarse()) for (let k=0;k<7;k++) { const a=-2.04+k*.07; optics.profile(O,barrel,[[a-.012,.99],[a-.012,1.08],[a+.012,1.08],[a+.012,.99]],k===6?chrome:dark,S(56)); }
  else optics.profile(O,barrel,[[-2.06,.99],[-2.06,1.06],[-1.60,1.06],[-1.60,.99]],dark,S(16));
  if (coarse()) for (let i=0;i<4;i++) optics.profile(O,barrel,[[-2.12,.99],[-2.12,1.05],[-2.09,1.092],[-1.60,1.092],[-1.57,1.05],[-1.57,.99]],shell,S(6),(i+.5)*tau/4-.15,.30,xAxis,true);
  optics.profile(O,barrel,[[-1.56,.99],[-1.56,1.105],[-1.50,1.105],[-1.50,1.06]],chrome,S(56));
  // Rear cover: fan grille in a chrome lip, hub, four maintenance panels, bolt circles, cyan service lights.
  optics.profile(O,barrel,[[-2.15,.40],[-2.19,.42],[-2.19,.47],[-2.15,.50]],chrome,S(48));
  if (mid()) optics.profile(O,barrel,[[-2.165,0],[-2.165,.40]],grille,S(32));
  optics.profile(O,barrel,[[-2.215,0],[-2.215,.10],[-2.20,.13],[-2.15,.13]],dark,S(24));  // centre outwards: faces point out of the rear cover
  optics.profile(O,barrel,[[-2.225,0],[-2.225,.04],[-2.215,.06]],chrome,S(16));
  if (mid()) for (let i=0;i<3;i++) {const t=i*tau/3; optics.box(A(-2.17,.25*Math.cos(t),.25*Math.sin(t)),[.26,.012,.05],black,[Math.cos(t),0,Math.sin(t)],yAxis);}
  if (coarse()) for (let i=0;i<4;i++) optics.profile(O,barrel,[[-2.15,.56],[-2.17,.58],[-2.17,.84],[-2.15,.86]],grey,S(10),(i+.5)*tau/4-.62,1.24,xAxis,true);
  for (let i=0;i<12;i++) {const t=i*tau/12; optics.bolt(A(-2.19,.52*Math.cos(t),.52*Math.sin(t)),[0,1,0],.016);}
  for (let i=0;i<16;i++) {const t=(i+.5)*tau/16; optics.bolt(A(-2.15,.92*Math.cos(t),.92*Math.sin(t)),[0,1,0],.018);}
  if (mid()) for (let i=0;i<8;i++) {const t=i*tau/8; optics.cylinder(A(-2.155,.885*Math.cos(t),.885*Math.sin(t)),barrel,.012,.022,accent,8);}
  // Main tube: graphite core under three rows of segmented armour panels, clamp bands between rows.
  optics.profile(O,barrel,[[-1.50,1.06],[2.26,1.06]],black,S(56));
  const rows=[[-1.48,-.60],[-.50,.30],[.40,1.00]];
  rows.forEach(([a0,a1],r)=>{
    optics.panels(O,barrel,[[a0,1.06],[a0,1.09],[a0+.03,1.115],[a1-.03,1.115],[a1,1.09],[a1,1.06]],shell,8,.035,tau/16,xAxis,i=>(i+r)%7===3?grey:shell);
    if (fine()) for (let i=0;i<8;i++) for (const d of [-.07,.07]) {const t=tau/16+(i+.5)*tau/8+d; if (Math.sin(t)<-.75) continue; optics.bolt(A(a1-.06,1.115*Math.cos(t),1.115*Math.sin(t)),[Math.cos(t),0,Math.sin(t)],.016);}
  });
  optics.profile(O,barrel,[[-.585,1.06],[-.585,1.10],[-.575,1.125],[-.525,1.125],[-.515,1.10],[-.515,1.06]],chrome,S(56));
  optics.profile(O,barrel,[[.31,1.06],[.31,1.09],[.39,1.09],[.39,1.06]],dark,S(56));
  for (let i=0;i<16;i++) {const t=(i+.5)*tau/16; optics.bolt(A(.35,1.09*Math.cos(t),1.09*Math.sin(t)),[Math.cos(t),0,Math.sin(t)],.016);}
  // Front lens housing: segmented shell, bolted retaining band, deep hood with layered retaining rings and the approved lens.
  optics.panels(O,barrel,[[1.06,1.06],[1.06,1.09],[1.09,1.12],[1.92,1.12],[1.95,1.09],[1.95,1.06]],shell,8,.03,0);
  optics.profile(O,barrel,[[1.95,1.06],[1.95,1.10],[1.97,1.11],[2.02,1.11],[2.03,1.092],[2.05,1.092],[2.06,1.11],[2.11,1.11],[2.12,1.092],[2.14,1.092],[2.15,1.11],[2.20,1.11],[2.22,1.10],[2.22,1.06]],dark,S(64));
  optics.profile(O,barrel,[[1.33,1.12],[1.33,1.14],[1.35,1.15],[1.41,1.15],[1.43,1.14],[1.43,1.12]],dark,S(56));
  optics.profile(O,barrel,[[2.22,1.06],[2.22,1.12],[2.29,1.12],[2.44,1.08],[2.49,1.02],[2.49,.96],[2.46,.93]],shell,S(64));
  for (let i=0;i<16;i++) {const t=(i+.5)*tau/16; optics.bolt(A(2.478,.99*Math.cos(t),.99*Math.sin(t)),[0,-1,0],.014);}
  optics.profile(O,barrel,[[2.46,.93],[2.44,.915],[2.40,.915],[2.40,.885]],chrome,S(64));
  optics.profile(O,barrel,[[2.40,.885],[2.30,.875],[2.28,.86]],black,S(64));
  optics.profile(O,barrel,[[2.28,.86],[2.28,.835],[2.24,.83]],brushed,S(64));
  for (let i=0;i<12;i++) {const t=(i+.5)*tau/12; optics.bolt(A(2.28,.848*Math.cos(t),.848*Math.sin(t)),[0,-1,0],.012);}
  optics.profile(O,barrel,[[2.24,.83],[2.16,.815],[2.14,.79],[2.125,.785]],black,S(64));
  optics.profile(O,barrel,[[2.125,.785],[2.075,.750],[2.025,.716],[1.986,.667],[1.976,.620]],cyan,S(64));
  optics.profile(O,barrel,[[1.976,.620],[1.965,.552],[1.963,.500]],black,S(56));
  if (mid()) optics.profile(O,barrel,[[1.9715,.338],[1.976,.330],[1.976,.318],[1.9705,.312]],chrome,S(48));
  if (mid()) optics.profile(O,barrel,[[1.976,.632],[1.984,.622],[1.984,.608],[1.974,.598]],chrome,S(56));
  optics.profile(O,barrel,[[1.995,.500],[1.982,.431],[1.971,.325],[1.964,0]],cyan,S(56));
  // Top electronics housing with the cyan status strip, lid grille, handles and cable glands.
  optics.obox(A(-.70,0,1.13),[.80,1.20,.16],.03,dark);
  optics.obox(A(-.70,0,1.32),[.96,1.30,.24],.045,shell);
  optics.obox(A(-.70,0,1.445),[.80,1.10,.02],.008,grey);
  if (mid()) { optics.box(A(-.62,0,1.4575),[.58,.52,.004],dark); optics.box(A(-.62,0,1.4605),[.56,.50,.004],grille); }
  if (mid()) optics.box(A(-.044,0,1.36),[.56,.012,.05],accent);
  if (coarse()) for (const s of [-1,1]) for (let i=0;i<4;i++) optics.box(A(-.70,s*.481,1.25+i*.045),[.012,.8,.02],black);
  if (fine()) for (const a of [-.20,-1.20]) optics.tube([A(a,-.30,1.454),A(a,-.30,1.468),A(a,.30,1.468),A(a,.30,1.454)],.012,chrome,6,2);
  if (fine()) for (const [a,b] of corners) optics.bolt(A(-.70+b*.5,a*.36,1.455),up,.014);
  for (const x of [-.30,-.18,.18,.30]) if (mid()) optics.cylinder(A(-1.37,x,1.30),[0,1,0],.06,.05,chrome,10);
  // Side service pods along the tube: armoured shell with an outboard grille window, clamp bands, front lamp, rear cap.
  for (const s of [-1,1]) {
    const C=A(-.86,s*1.02,-.36), th=s>0?0:Math.PI;
    optics.profile(C,barrel,[[-.84,0],[-.84,.31],[-.81,.35],[-.70,.35]],dark,S(32));
    if (mid()) {
      optics.profile(C,barrel,[[-.72,.35],[-.70,.37],[.60,.37],[.62,.35]],shell,S(32),th+.5,tau-1.0,xAxis,true);
      optics.profile(C,barrel,[[-.50,.345],[.42,.345]],black,S(6),th-.5,1.0);
      optics.profile(C,barrel,[[-.48,.362],[.40,.362]],grille,S(6),th-.48,.96);
    } else optics.profile(C,barrel,[[-.72,.35],[-.70,.37],[.60,.37],[.62,.35]],shell,S(32));
    for (const a of [-.62,.52]) optics.profile(C,barrel,[[a-.03,.37],[a-.03,.377],[a+.03,.377],[a+.03,.37]],dark,S(32));
    optics.profile(C,barrel,[[.62,.35],[.64,.36],[.70,.36],[.72,.34]],chrome,S(32));
    optics.profile(C,barrel,[[.72,.34],[.80,.32],[.84,.28],[.84,0]],dark,S(32));
    optics.cylinder(add(C,mul(barrel,.85)),barrel,.03,.09,status,16);
    // Elevation trunnion: layered joint boss with rubber boot and bearing balls (approved geometry).
    stage=1;
    const axis=[s,0,0], joint=[s*1.26,0,0];
    optics.profile(joint,axis,[[-.125,0],[-.125,.38],[-.092,.44],[.056,.44],[.097,.41],[.097,.35]],grey,S(32),0,tau,yAxis);
    optics.profile(joint,axis,[[.097,.35],[.118,.332],[.118,.272],[.071,.254]],chrome,S(32),0,tau,yAxis);
    optics.cylinder(add(joint,mul(axis,.073)),axis,.05,.251,dark,S(28),yAxis);
    optics.cylinder(add(joint,mul(axis,.104)),axis,.037,.14,chrome,S(12),yAxis);
    optics.profile(joint,axis,[[-.07,.44],[-.07,.468],[-.02,.482],[.03,.468],[.03,.44]],rubber,S(32),0,tau,yAxis);
    if (fine()) for (let i=0;i<12;i++) {const a=i*tau/12; optics.cylinder(add(joint,add(mul(axis,.12),[0,.3*Math.cos(a),.3*Math.sin(a)])),axis,.03,.02,dark,6,yAxis);}
    for (let i=0;i<8;i++) {const a=i*tau/8; optics.bolt([s*1.36,.40*Math.cos(a),.40*Math.sin(a)],axis,.03);}
    stage=0;
    // Cables from the electronics housing over the rear cooler into the pod's rear cap.
    if (mid()) for (const k of [0,1]) optics.tube([A(-1.40,s*(.18+.12*k),1.30),A(-1.66,s*(.22+.13*k),1.24),A(-1.98,s*(.46+.10*k),1.08),A(-2.06,s*(.84+.05*k),.80),A(-1.99,s*1.12,.30-.08*k),A(-1.86,s*1.09,-.06-.06*k),A(-1.72,s*1.04,-.24-.08*k)],.038,rubber,10,5,[.35,.7]);
  }
  return [0,0,0];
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
  const header = fs.readFileSync(path.join(source,asset,'TX/LaserPowerTX.fbx'),'utf8').split('Objects:')[0];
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

const name='LaserPowerTX';
const stem=path.join(output,name);
const original=path.join(source,asset,'TX',name+'.fbx.meta');
const raised=[0,0,2.70];
const LODS=[0,1,2,3,4];
const built={};
let screen;
for (const q of LODS) {
  Q=q;
  const base=mesh(), optic=mesh(), yoke=mesh();
  const c=buildBase(base); if (q===0) screen=c;
  buildYoke(yoke);
  const pivot=buildOptics(optic);
  const move=(face,offset)=>({...face,points:face.points.map(point=>add(point,offset))});
  // The fractured last LOD (budget 58 triangles) keeps base and barrel only.
  const whole=[...base.faces,...optic.faces.map(face=>move(face,sub(raised,pivot))),...(q===4?[]:yoke.faces).map(face=>move(face,raised))];
  built[q]={base:remap(base.faces,q),optic:remap(optic.faces,q),yoke:remap(yoke.faces,q),whole:remap(whole,q),pivot};
}

// ---------------------------------------------------------------- checks
const B=built[0];
const finite = faces => faces.every(f=>f.points.every(p=>p.every(Number.isFinite)));
assert(finite(B.base)&&finite(B.optic)&&finite(B.yoke), 'finite geometry');
assert(B.base.every(f=>f.points.every(p=>p.every(v=>Math.abs(v)<=2.5+1e-7))), 'TX base inside its 5 m cell');
assert(B.base.every(f=>f.points.every(p=>p[2]<=.02 || Math.hypot(p[0],p[1])>2.3)), 'base stays below the yoke sweep');
// Optics in game coordinates must stay inside the slice envelopes OpticalTracking.TxSweep and the optics collider.
const sweep=[[-1.365,-2.301,-1.402,1.365,-1.700,1.099],[-1.400,-1.700,-1.530,1.400,-0.649,1.120],[-1.400,-0.650,-1.495,1.400,0.450,1.142],[-1.163,0.450,-1.158,1.163,1.450,1.158],[-1.120,1.450,-1.120,1.120,2.490,1.120]];
// The approved elevation joint boss (coaxial with the elevation axis, |x|>1.13, radius <= .5) predates TxSweep and is exempt.
for (const f of B.optic) for (const p of f.points) {
  if (Math.abs(p[0])>1.13 && Math.hypot(p[1],p[2])<=.5) continue;
  const g=toGame(p), slice=sweep.filter(b=>g[1]>=b[1]-1e-6&&g[1]<=b[4]+1e-6);
  assert(slice.length && slice.some(b=>g[0]>=b[0]-1e-6&&g[0]<=b[3]+1e-6&&g[2]>=b[2]-1e-6&&g[2]<=b[5]+1e-6), `optics outside TxSweep at ${g.map(v=>v.toFixed(3))}`);
}
// Swept clearance: optics over the full elevation range against the yoke's arms/beam/brackets, and the yoke against the base over 360 degrees of yaw.
const keep = (faces, test) => faces.filter(f=>f.material!=='never').flatMap(f=>f.points).filter(test);
const opticPts = keep(B.optic, p=>Math.abs(p[0])<1.13 || Math.hypot(p[1],p[2])>.5);
const yokeSolids=[[1.45,-.47,-2.43,1.9,.47,-1.95],[1.45,-.31,-1.95,1.65,.31,-.6],[-1.62,-.29,-2.59,1.62,.29,-2.385],[1.19,-.26,-2.42,1.46,.26,-1.96]].flatMap(([a,b,c,d,e,f])=>[[a,b,c,d,e,f],[-d,b,c,-a,e,f]]);
let worst=Infinity;
for (let e=-30;e<=90;e+=1) {
  const r=-e*Math.PI/180, cs=Math.cos(r), sn=Math.sin(r);
  for (const [x,y,z] of opticPts) {
    const p=[x, y*cs - z*sn, y*sn + z*cs];
    for (const s of yokeSolids) if (p[0]>s[0]&&p[0]<s[3]&&p[1]>s[1]&&p[1]<s[4]&&p[2]>s[2]&&p[2]<s[5]) assert.fail(`optics hits yoke at elevation ${e}: ${p.map(v=>v.toFixed(3))}`);
    if (Math.abs(p[0])<1.62) worst=Math.min(worst,p[2]+2.405);
  }
}
const lowestYoke = Math.min(...keep(B.yoke,p=>Math.hypot(p[0],p[1])>1.0).map(p=>p[2]+raised[2]));
const highestBase = Math.max(...keep(B.base,p=>Math.hypot(p[0],p[1])>1.0&&Math.hypot(p[0],p[1])<2.3).map(p=>p[2]));
assert(lowestYoke > highestBase, `yoke (${lowestYoke.toFixed(3)}) must clear the base (${highestBase.toFixed(3)}) outside the bearing`);
// Optics over the elevation range and 360 degrees of yaw: every base vertex (antenna included) stays below the lowest optics point at its radius.
const lowOptic=new Map();
for (let e=-30;e<=90;e+=2) {
  const r=-e*Math.PI/180, cs=Math.cos(r), sn=Math.sin(r);
  for (const f of B.optic) for (const [x,y,z] of f.points) {const p=[x,y*cs-z*sn,y*sn+z*cs], k=Math.round(Math.hypot(p[0],p[1])/.05); lowOptic.set(k,Math.min(lowOptic.get(k)??9,p[2]+raised[2]));}
}
let opticOverBase=Infinity;
for (const f of B.base) for (const p of f.points) {const k=Math.round(Math.hypot(p[0],p[1])/.05); for (const j of [k-1,k,k+1]) if (lowOptic.has(j)) opticOverBase=Math.min(opticOverBase,lowOptic.get(j)-p[2]);}
assert(opticOverBase>=.05, `optics sweep only ${opticOverBase.toFixed(3)} m above the base`);
console.log(`clearance: optics over beam ${worst.toFixed(3)} m, yoke over base ${(lowestYoke-highestBase).toFixed(3)} m, optics sweep over base ${opticOverBase.toFixed(3)} m`);

// ---------------------------------------------------------------- write models
const suffixes = {
  '':       q=>[{name:name+'_Base',faces:built[q].base.filter(f=>f.stage!==3)},...(q<2?[{name:name+'_Terminal',section:'TerminalRight',faces:built[q].base.filter(f=>f.stage===3)}]:[{name:name+'_Terminal',faces:built[q].base.filter(f=>f.stage===3)}])],
  '_Optics':q=>[{name:name+'_Optics',faces:built[q].optic,pivot:built[q].pivot}],
  '_Yoke':  q=>[{name:name+'_Yoke',faces:built[q].yoke}],
  '_Fractured':q=>[false,true].flatMap((right,i)=>[0,1,2,3].map(s=>({name:`Fracture_0${i+1}_S${s}`,group:'Fracture_0'+(i+1),section:s===3&&q<2?'TerminalRight':undefined,faces:half(built[q].whole,right).filter(f=>f.stage===s),fracture:true})).filter(g=>g.faces.length)),
};
const report={};
for (const [suffix,groups] of Object.entries(suffixes)) {
  const file=stem+suffix+'.fbx';
  const id=suffix==='_Yoke'?'aec5b60a-b24f-4472-ad6d-f5e47265084f':read(file+'.meta').$Value.AssetID;
  const levels=suffix?LODS:[0,1,3,4];  // the base model's sparser LOD0 puts it in the 4-LOD tier
  const lods=levels.map((q,i)=>{
    const geometry=fbx(groups(q).filter(g=>g.faces.length), i===levels.length-1);
    const lodFile=i?`${stem}${suffix}_LOD${i}.fbx`:file, lodId=i?guid(`TX${suffix}_LOD${i}-fbx`):id;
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
    doc.$Value.CollisionShapesAsset={AssetReference:'{G}'+read(path.join(source,asset,'TX',name+suffix+'_collision.gltf.meta')).$Value.AssetID,GroupsByFracture:[],GeneratePreciseCollider:true};
    first.Transformations.Translation={X:0,Y:0,Z:0};
  }
  const zero={Translation:{X:0,Y:0,Z:0},Rotation:{X:0,Y:0,Z:0},Scale:1};
  doc.$Value.GeometryAssets=lods.map((l,q)=>({AssetReference:'{G}'+l.id,UsedMaterials:l.materials,Transformations:q?zero:first.Transformations}));
  const all=[...new Set(lods.flatMap(l=>l.materials))];
  doc.$Value.MaterialAssignments=all.map(MaterialName=>({MaterialName,MaterialReference:refs[MaterialName]}));
  write(modelFile,doc);
  if(suffix==='_Optics') meta(original,modelFile,'dc09351e-a09a-4498-86b4-7acb4b1f307f');
  else if(suffix==='_Yoke') meta(original,modelFile,'75cf95d3-bc7c-46c8-a422-34379e23ee30');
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
const key = '4572d7e6-9aa4-4420-9f7a-f95c81e735cf';
const index = dummies.Keys.includes(key) ? dummies.Keys.indexOf(key) : dummies.Keys.push(key)-1;
dummies.Changed = dummies.Changed.filter(item=>item.Value?.Name!=='TerminalRight');
dummies.Changed.push({Kind:'Insert',Index:index,Value:terminal});
write(block,blockDoc);
meta(block+'.meta',block,read(block+'.meta').$Value.AssetID);
