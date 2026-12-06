const fs = require('node:fs');
const path = require('node:path');
const {createHash} = require('node:crypto');
const assert = require('node:assert/strict');

// Run with a staging directory and optionally the path to the SDK project.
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
for (const name of ['PaintedMetalColorable','PaintedMetalGrey','PaintedMetalDarker','Chrome','PaintedMetalYellow','Terminal','EmissiveOff']) {
  refs[name] = read(path.join(vanilla, 'BlockMaterials', name + '.def')).$Value.Guid;
}
const shell = 'PaintedMetalColorable', grey = 'PaintedMetalGrey', dark = 'PaintedMetalDarker';
const chrome = 'Chrome';
const gold = 'LaserPowerCollectorGold', yellow = 'PaintedMetalYellow';
refs[gold] = '52cd4ceb-b751-401d-a3a6-dd76696406cb';

const add = (a,b) => a.map((v,i)=>v+b[i]);
const sub = (a,b) => a.map((v,i)=>v-b[i]);
const mul = (a,k) => a.map(v=>v*k);
const cross = ([x,y,z],[a,b,c]) => [y*c-z*b,z*a-x*c,x*b-y*a];
const unit = a => mul(a, 1/Math.hypot(...a));
const lerp = (a,b,t) => add(a,mul(sub(b,a),t));
const ring = (c,u,v,r,a) => add(c,add(mul(u,r*Math.cos(a)),mul(v,r*Math.sin(a))));
const up = [0,0,1];
const xAxis = [1,0,0];
const barrel = [0,-1,0];
const toGame = ([x,y,h]) => [x,-y,-h];
const tau = Math.PI*2;

let stage = 0;
function mesh() {
  const faces = [], solids = [];
  const solid = fn => (...args) => { const start=faces.length; fn(...args); solids.push(faces.slice(start)); };
  const emit = (points, material, normals) => faces.push({points, material, normals, stage});
  const beveledBox = solid(function beveledBox([x,y,z], [width,depth,height], bevel, material, U=xAxis, V=[0,1,0]) {
    const W=cross(U,V);
    const w=width/2, d=depth/2, h=height/2;
    const tiers = [[-h,bevel],[-h+bevel,0],[h-bevel,0],[h,bevel]]
      .map(([level,inset])=>{
        const a=w-inset, b=d-inset, c=Math.max(.001,bevel-inset);
        return [[a,b-c],[a-c,b],[-a+c,b],[-a,b-c],[-a,-b+c],[-a+c,-b],[a-c,-b],[a,-b+c]]
          .map(([a2,b2])=>add([x,y,z],add(mul(U,a2),add(mul(V,b2),mul(W,level)))));
      });
    emit([...tiers[0]].reverse(),material);
    for(let i=1;i<tiers.length;i++) {
      for(let j=0;j<8;j++){
        const k=(j+1)%8;
        emit([tiers[i-1][j],tiers[i-1][k],tiers[i][k],tiers[i][j]],material);
      }
    }
    emit(tiers[3],material);
  });
  const box = solid(function box(center, size, material, u=xAxis, v=[0,1,0]) {
    const w = cross(u,v);
    const corners = [[-1,-1,-1],[1,-1,-1],[-1,1,-1],[1,1,-1],[-1,-1,1],[1,-1,1],[-1,1,1],[1,1,1]]
      .map(([a,b,c])=>add(center,add(mul(u,a*size[0]/2),add(mul(v,b*size[1]/2),mul(w,c*size[2]/2)))));
    for (const indices of [[0,2,3,1],[4,5,7,6],[0,1,5,4],[2,6,7,3],[0,4,6,2],[1,3,7,5]]) {
      emit(indices.map(i=>corners[i]),material);
    }
  });
  function profile(center, axis, stops, material, segments=48, start=0, sweep=tau, u=xAxis) {
    const v=cross(axis,u);
    for(let k=1;k<stops.length;k++) {
      const [a,r]=stops[k-1], [b,s]=stops[k];
      const ca=add(center,mul(axis,a)), cb=add(center,mul(axis,b));
      for(let j=0;j<segments;j++) {
        const t=start+sweep*j/segments, q=start+sweep*(j+1)/segments;
        const at = (c,radius,angle) => ring(c,u,v,radius,angle);
        const normal = angle=>unit(add(mul(axis,r-s),mul(add(mul(u,Math.cos(angle)),mul(v,Math.sin(angle))),b-a)));
        const A=at(ca,r,t), B=at(ca,r,q), C=at(cb,s,q), D=at(cb,s,t);
        const N=normal(t), M=normal(q);
        if (r===0) emit([A,C,D],material,[N,M,N]);
        else if (s===0) emit([A,B,C],material,[N,M,M]);
        else emit([A,B,C,D],material,[N,M,M,N]);
      }
    }
  }
  const cylinder = solid(function cylinder(center, axis, length, radius, material, segments=32, u=xAxis) {
    const h=length/2, edge=Math.min(.035,h/3,radius/3);
    profile(center,axis,[[-h,0],[-h,radius-edge],[-h+edge,radius],[h-edge,radius],[h,radius-edge],[h,0]],material,segments,0,tau,u);
  });
  function rod(a,b,r,material,segments=8) {
    const axis=unit(sub(b,a));
    const u=unit(cross(Math.abs(axis[2])>.9?xAxis:up,axis));
    cylinder(lerp(a,b,.5),axis,Math.hypot(...sub(b,a))+.01,r,material,segments,u);
  }
  // Convex prism between two matching point loops; faces oriented outward.
  const prism = solid(function prism(A,B,material){
    const mean=pts=>mul(pts.reduce((a,b)=>add(a,b)),1/pts.length), c=mean([...A,...B]);
    const put=pts=>{
      const n=cross(sub(pts[1],pts[0]),sub(pts[2],pts[0])), m=mean(pts);
      emit(n.reduce((t,v,i)=>t+v*(m[i]-c[i]),0)<0?[...pts].reverse():pts,material);
    };
    put(A); put(B);
    for(let i=0;i<A.length;i++){const k=(i+1)%A.length; put([A[i],A[k],B[k],B[i]]);}
  });
  // Polygon in (a,z) extruded between w0 and w1 along y, or along x when axis is 'x' (polygon is then (y,z)).
  function hull(poly,w0,w1,material,axis='y'){
    const pt=(i,w)=>axis==='x'?[w,poly[i][0],poly[i][1]]:[poly[i][0],w,poly[i][1]];
    prism(poly.map((_,i)=>pt(i,w0)),poly.map((_,i)=>pt(i,w1)),material);
  }
  // Convex prism with chamfered end caps: polygon (a,z) between w0 and w1 along y (or x), bevel at both ends.
  const bevelHull = solid(function bevelHull(poly,w0,w1,bevel,material,axis='y'){
    const pt=(p,w)=>axis==='x'?[w,p[0],p[1]]:[p[0],w,p[1]];
    const c2=mul(poly.reduce((a,b)=>add(a,b)),1/poly.length);
    const R=poly.reduce((t,p)=>t+Math.hypot(...sub(p,c2)),0)/poly.length, k=1-bevel/R;
    const small=poly.map(p=>add(c2,mul(sub(p,c2),k)));
    const dir=Math.sign(w1-w0), rings=[[small,w0],[poly,w0+dir*bevel],[poly,w1-dir*bevel],[small,w1]].map(([q,w])=>q.map(p=>pt(p,w)));
    const all=rings.flat(), c=mul(all.reduce((a,b)=>add(a,b)),1/all.length);
    const put=pts=>{
      const n=cross(sub(pts[1],pts[0]),sub(pts[2],pts[0])), m=mul(pts.reduce((a,b)=>add(a,b)),1/pts.length);
      emit(n.reduce((t,v,i)=>t+v*(m[i]-c[i]),0)<0?[...pts].reverse():pts,material);
    };
    put(rings[0]); put(rings[3]);
    for(let r=0;r<3;r++) for(let i=0;i<poly.length;i++){const j=(i+1)%poly.length; put([rings[r][i],rings[r][j],rings[r+1][j],rings[r+1][i]]);}
  });
  return {faces,solids,box,beveledBox,profile,cylinder,rod,prism,hull,bevelHull};
}

// Recessed graphite panel: raised grey frame (layer 1) around a dark inset panel 35 mm below it, with louvres.
// u is the outward normal, v the horizontal tangent; the panel is vertical (world up).
function recessed(m,c,u,v,w,h,louvres=0){
  const bar=.05, thick=.12, inset=.035;
  const at=(du,dv,dz)=>add(c,add(mul(u,du),add(mul(v,dv),mul(up,dz))));
  for(const z of [-1,1]) m.beveledBox(at(0,0,z*(h/2-bar/2)),[thick,w,bar],.01,grey,u,v);
  for(const t of [-1,1]) m.beveledBox(at(0,t*(w/2-bar/2),0),[thick+.01,bar,h-2*bar+.02],.01,grey,u,v);
  m.beveledBox(at(-inset/2,0,0),[thick-inset,w-2*bar+.02,h-2*bar+.02],.005,dark,u,v);
  for(let i=0;i<louvres;i++) m.beveledBox(at(thick/2-inset,0,(i-(louvres-1)/2)*((h-2*bar-.08)/Math.max(1,louvres-1))),[.03,w-2*bar-.08,.022],.006,grey,u,v);
}

function receiver(base,optics) {
  base.profile([0,0,0],up,[[-1.25,0],[-1.25,1.68],[-1.2,1.83],[-1.172,1.853]],shell);
  base.profile([0,0,0],up,[[-1.172,1.853],[-1.157,1.835],[-1.121,1.835],[-1.108,1.848]],dark);
  base.profile([0,0,0],up,[[-1.108,1.848],[-1.02,1.85],[-.95,1.71],[-.95,0]],shell);
  // One integrated housing: skirt, chamfered shoulder and neck under the yoke collar (no stacked drums).
  stage=0;
  base.profile([0,0,0],up,[[-.96,1.66],[-.9,1.7],[-.1,1.7],[.1,1.62],[.45,1.4],[.62,1.3],[.68,1.25]],shell,64);
  base.profile([0,0,0],up,[[.68,1.25],[.68,.92]],dark,64);
  base.profile([0,0,0],up,[[.68,.92],[1,.92]],shell,64);
  base.profile([0,0,0],up,[[-.55,1.7],[-.53,1.74],[-.35,1.74],[-.33,1.7]],dark,64);
  base.cylinder([0,0,.42],up,1.5,.67,shell);
  // Recessed service panels (dark inset in a raised frame) and bolts on the wall.
  stage=2;
  // Layered wall armour: bevelled backing plate, recessed louvred graphite panel, corner bolts.
  for(const deg of [45,75,105,135,225,255,285,315]){
    const a=deg*Math.PI/180, u=[Math.cos(a),Math.sin(a),0], v=cross(up,u), at=(r,z,y=0)=>add([r*u[0],r*u[1],z],mul(v,y));
    base.beveledBox(at(1.69,-.65),[.14,.84,.5],.03,shell,u,v);
    recessed(base,at(1.755,-.65),u,v,.62,.34,4);
    for(const y of [-.36,.36]) for(const z of [-.84,-.46]) base.cylinder(at(1.765,z,y),u,.03,.025,chrome,6);
  }
  for(let i=0;i<16;i++){
    const a=i*tau/16+tau/32;
    if(Math.abs(Math.sin(a))<.45) continue;
    const u=[Math.cos(a),Math.sin(a),0];
    base.cylinder([1.71*u[0],1.71*u[1],-.2],u,.03,.025,chrome,6);
  }
  stage=0;
  // Integrated side modules: vented face, bolts and the status-light strips on both Y faces.
  for(const x of [-1,1]){
    base.beveledBox([x*1.56,0,-.49],[.56,1.0,.58],.04,grey);
    recessed(base,[x*1.84,0,-.49],[x,0,0],[0,1,0],.7,.44,5);
    for(const y of [-.42,.42]) for(const z of [-.7,-.28]) base.cylinder([x*1.845,y,z],[x,0,0],.025,.022,chrome,6,[0,1,0]);
    for(const s of [-1,1]){
      // Status light: recoloured by the plugin.
      base.box([x*1.69,s*.505,-.49],[.2,.02,.1],dark);
      base.box([x*1.69,s*.5125,-.49],[.14,.012,.05],'EmissiveOff');
    }
  }
  stage=3;
  // Match the transmitter's dark bezel, chrome frame and native terminal face.
  base.beveledBox([1.711,0,-1.04],[.179,.29,.40],.025,dark);
  base.beveledBox([1.809,0,-1.04],[.084,.24,.37],.016,chrome);
  base.box([1.852,0,-1.04],[.018,.186,.34],dark);
  base.faces.push({
    material:'Terminal', stage,
    points:[[1.862,-.075,-1.19],[1.862,.075,-1.19],[1.862,.075,-.89],[1.862,-.075,-.89]],
    uv:[[0,1],[1,1],[1,0],[0,0]]
  });
  stage=1;
  const c=[0,0,.14];
  const a=.27, axis=[0,Math.sin(a),Math.cos(a)], v=cross(axis,xAxis);
  const pivot=sub(c,mul(axis,.42));
  const point=(x,y,h)=>add(c,add([x,0,0],add(mul(v,y),mul(axis,h))));
  optics.profile(c,axis,[[-.56,0],[-.56,1.14],[-.32,1.83],[-.17,2.26],[-.09,2.34]],dark);
  optics.profile(c,axis,[[-.09,2.34],[-.016,2.34],[.003,2.327]],grey);
  optics.profile(c,axis,[[.003,2.327],[.036,2.327],[.051,2.345]],dark);
  // Panel gaps expose a recessed substrate. No finish faces share a plane.
  optics.profile(c,axis,[[.051,2.345],[.080,2.326],[.145,2.248],[.313,1.734],[.304,1.650]],dark);
  for(let i=0;i<16;i++) {
    optics.profile(c,axis,[[.057,2.345],[.095,2.345],[.161,2.265],[.331,1.74],[.321,1.654]],shell,6,i*tau/16+.012,tau/16-.024);
  }
  optics.profile(c,axis,[[.304,1.650],[.319,1.636],[.308,1.602],[.275,1.588]],chrome);
  optics.profile(c,axis,[[.275,1.588],[.206,1.548],[.157,1.496],[.145,1.476]],grey);
  const dish=[[.145,1.476],[.055,1.31],[-.08,1.02],[-.205,.69],[-.264,.389],[-.268,.351]];
  // Match the adjoining rim and optic rings exactly at 48 segments.
  const segments=48;
  const rings=dish.map(([h,r],i)=>{
    const [beforeH,beforeR]=dish[Math.max(0,i-1)], [afterH,afterR]=dish[Math.min(dish.length-1,i+1)];
    assert(beforeR>afterR,'Collector radii must decrease toward the optic');
    return Array.from({length:segments},(_,j)=>{
      const t=j*tau/segments, x=Math.cos(t), y=Math.sin(t);
      const radial=add(mul(xAxis,x),mul(v,y));
      return {
        point:point(r*x,r*y,h),
        normal:unit(add(mul(axis,beforeR-afterR),mul(radial,afterH-beforeH))),
        uv:[.5+r*x/3,.5+r*y/3]
      };
    });
  });
  for(let i=1;i<rings.length;i++) {
    for(let j=0;j<segments;j++){
      const k=(j+1)%segments;
      const corners=[rings[i-1][j],rings[i-1][k],rings[i][k],rings[i][j]];
      const points=corners.map(p=>p.point), normals=corners.map(p=>p.normal), uv=corners.map(p=>p.uv);
      for (const [b,d] of [[1,2],[2,3]]) {
        const n=cross(sub(points[b],points[0]),sub(points[d],points[0]));
        assert(n.reduce((dot,value,index)=>dot+value*axis[index],0)>0,'Collector front-face winding');
        const u=sub(uv[b],uv[0]), w=sub(uv[d],uv[0]);
        assert(u[0]*w[1]-u[1]*w[0]>0,'Collector UV winding');
      }
      optics.faces.push({material:gold,points,normals,uv,stage});
    }
  }
  optics.profile(c,axis,[[-.268,.351],[-.247,.335],[-.247,.304],[-.273,.291]],chrome);
  optics.profile(c,axis,[[-.273,.291],[-.31,.265],[-.337,.240],[-.342,.215]],dark);
  optics.profile(c,axis,[[-.342,.215],[-.342,.172],[-.358,.105],[-.362,0]],chrome);
  optics.profile(c,axis,[[.305,0],[.305,.236],[.32,.265],[.462,.265],[.478,.246],[.478,.213]],grey,32);
  optics.profile(c,axis,[[.478,.213],[.462,.188],[.419,.161],[.419,0]],dark,32);
  for(let i=0;i<8;i++){
    const t=i*tau/8, u=[Math.cos(t),v[1]*Math.sin(t),v[2]*Math.sin(t)];
    optics.box(add(point(0,0,.482),mul(u,.159)),[.12,.036,.024],chrome,u,cross(axis,u));
  }
  for(let i=0;i<4;i++){
    const t=i*tau/4, u=[Math.cos(t),v[1]*Math.sin(t),v[2]*Math.sin(t)], tangent=cross(axis,u);
    const at=(r,h)=>add(point(0,0,h),mul(u,r));
    // Raised tubes: held 0.08 m above the rim by brackets at the rim and a clamp post on the shell.
    optics.box(at(2.275,.195),[.39,.40,.43],grey,u,tangent);
    optics.box(at(2.286,.435),[.26,.23,.08],yellow,u,tangent);
    optics.box(at(1.95,.335),[.14,.3,.27],grey,u,tangent);
    for(const o of [-.115,.115]) optics.cylinder(add(at(1.95,.47),mul(tangent,o)),axis,.03,.022,chrome,6);
    for(const offset of [-.077,0,.077]){
      optics.rod(add(at(.2,.435),mul(tangent,offset)),add(at(2.27,.435),mul(tangent,offset)),.025,chrome);
    }
  }
  // Rim fasteners on every shell panel.
  for(let i=0;i<16;i++){
    const t=(i+.5)*tau/16, u=[Math.cos(t),v[1]*Math.sin(t),v[2]*Math.sin(t)], tg=cross(axis,u);
    for(const o of [-.14,.14]) optics.cylinder(add(point(0,0,.252),add(mul(u,2.0),mul(tg,o))),axis,.03,.028,chrome,6);
  }
  // Rear dish reinforcement: hub plate, radial ribs, vented maintenance panels.
  const radial=t=>[Math.cos(t),v[1]*Math.sin(t),v[2]*Math.sin(t)];
  const pos=(r,h,t,w=0)=>{const u=radial(t);return add(point(0,0,h),add(mul(u,r),mul(cross(axis,u),w)));};
  optics.cylinder(point(0,0,-.60),axis,.1,.5,grey,32);
  optics.cylinder(point(0,0,-.66),axis,.04,.2,dark,24);
  for(let i=0;i<8;i++) optics.cylinder(pos(.4,-.655,i*tau/8),axis,.03,.022,chrome,6);
  const back=[[.45,-.56],[1.14,-.56],[1.83,-.32],[2.26,-.17]];
  for(let i=0;i<8;i++){
    const t=i*tau/8+tau/16;
    for(let k=1;k<back.length;k++){
      const [r0,h0]=back[k-1], [r1,h1]=back[k];
      const quad=[[r0,h0+.02],[r1,h1+.02],[r1,h1-.06],[r0,h0-.06]];
      optics.prism(quad.map(([r,h])=>pos(r,h,t,-.03)),quad.map(([r,h])=>pos(r,h,t,.03)),grey);
    }
  }
  for(let i=0;i<4;i++){
    const t=i*tau/4, u=radial(t), tg=cross(axis,u);
    optics.box(pos(.85,-.565,t),[.4,.36,.03],dark,u,tg);
    for(const o of [-.08,0,.08]) optics.box(pos(.85+o,-.585,t),[.03,.3,.02],chrome,u,tg);
    for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) optics.cylinder(pos(.85+a*.17,-.58,t,b*.15),axis,.02,.018,chrome,6);
  }
  for(const side of [-1,1]){
    optics.rod(add(pivot,[side*2.35,0,0]),point(side*2.20,0,-.115),.125,grey,16);
    optics.cylinder(add(pivot,[side*2.407,0,0]),[side,0,0],.105,.171,chrome,24,[0,1,0]);
  }
  return pivot;
}

function half(faces,right) {
  const inside = p => right ? p[0]>=0 : p[0]<=0;
  return faces.flatMap(face=>{
    if(face.points.every(inside)) return [face];
    const points=[], uv=face.uv&&[], normals=face.normals&&[];
    for(let i=0;i<face.points.length;i++){
      const j=(i+1)%face.points.length, a=face.points[i], b=face.points[j];
      if(inside(a)){
        points.push(a);
        uv?.push(face.uv[i]);
        normals?.push(face.normals[i]);
      }
      if(a[0]*b[0]<0){
        const t=-a[0]/(b[0]-a[0]);
        points.push(lerp(a,b,t));
        if(uv) uv.push(lerp(face.uv[i],face.uv[j],t));
        if(normals) normals.push(unit(lerp(face.normals[i],face.normals[j],t)));
      }
    }
    return points.length>=3 ? [{points,material:face.material,uv,normals,stage:face.stage}] : [];
  });
}

function fbx(groups) {
  const header = fs.readFileSync(path.join(source,asset,'RX/LaserPowerRX.fbx'),'utf8').split('Objects:')[0];
  const materials = [...new Set(groups.flatMap(g=>g.faces.map(f=>f.material)))];
  const data = (key, values) => `${key}: *${values.length} { a: ${values.map(v=>Number(v.toFixed(7))).join(',')} }`;
  const objects=[], links=[];
  groups.forEach(({name,group,section,faces,pivot=[0,0,0],fracture,assembled},index)=>{
    const vertices=[], polygons=[], normals=[], uv=[], uvIndices=[], surface=[];
    for(const face of faces){
      for(let i=1;i<face.points.length-1;i++){
        const indices=[0,i,i+1];
        const points=indices.map(k=>face.points[k]);
        const normal=cross(sub(points[1],points[0]),sub(points[2],points[0]));
        if(Math.hypot(...normal)<1e-8) continue;
        const start=vertices.length/3, n=unit(normal);
        const projection = n.map(Math.abs).indexOf(Math.max(...n.map(Math.abs)));
        points.forEach((point,j)=>{
          vertices.push(...toGame(sub(point,pivot)));
          normals.push(...toGame(face.normals?.[indices[j]]??n));
          uv.push(...(face.uv?.[indices[j]]??point.filter((_,k)=>k!==projection).map(v=>v*.25+.5)));
          uvIndices.push(start+j);
        });
        polygons.push(start,start+1,-start-3);
        surface.push(materials.indexOf(face.material));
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
    const prop=fracture?`Properties70: { P: "GROUP", "KString", "", "U", "${group??name}"${sec} }`:
      assembled?`Properties70: { P: "Lcl Translation", "Lcl Translation", "", "A",${toGame(pivot).join(',')} }`:(sec?`Properties70: {${sec} }`:'');
    objects.push(`Model: ${m}, "Model::${name}", "Mesh" { Version: 232 ${prop} Shading: T Culling: "CullingOff" }`);
    links.push(`C: "OO",${g},${m}`, ...materials.map((_,i)=>`C: "OO",${100+i},${m}`), `C: "OO",${m},0`);
  });
  materials.forEach((name,i)=>objects.push(`Material: ${100+i}, "Material::${name}", "" { Version: 102 ShadingModel: "phong" MultiLayer: 0 }`));
  return {materials, contents:`${header}Objects: {\n${objects.join('\n')}\n}\nConnections: {\n${links.join('\n')}\n}\n`};
}

function meta(template, file, id) {
  const value=read(template);
  value.$Value.AssetID=id;
  value.$Value.InternalItems[0].FileHash=createHash('md5').update(fs.readFileSync(file)).digest('base64');
  write(file+'.meta',value);
}

const goldTemplate = path.join(vanilla,'Components/Simple/GoldThread/Materials/GoldThread');
const collector = read(goldTemplate+'.def');
collector.$Value.Guid=refs[gold];
for(const [suffix,slot,id,channels] of [
  ['cm','ColorMetalTexture','50053300-313a-445a-8d35-c6c93dbff94f',[.85,.62,.26,1,1]],
  ['nr','NormalRoughnessTexture','a9106ce6-8a4c-42ea-904c-e0ed341d3a29',[.49804,.49804,1,.32]],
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
const base=mesh(), optic=mesh(), yoke=mesh();
const pivot=receiver(base,optic), raised=[0,0,3.95];
stage=0;
yoke.beveledBox([0,0,-2.73],[5.16,.52,.17],.038,dark);
for(const side of [-1,1]){
  const X=(a,b)=>[side*a,side*b].sort((m,n)=>m-n);
  const S=poly=>poly.map(([x,z])=>[side*x,z]);
  stage=0;
  // Slim sculpted arm: bevelled foot following the dish sweep envelope, tapered column, bearing boss.
  yoke.bevelHull(S([[1,-2.8],[1.5,-2.8],[1.5,-2.08],[1,-2.3]]),-.4,.4,.04,dark);
  yoke.bevelHull(S([[1.5,-2.8],[2.78,-2.8],[2.78,-1.35],[2.52,-1.35],[2,-1.62],[1.5,-2.08]]),-.4,.4,.05,shell);
  yoke.bevelHull([[-.38,-1.4],[.38,-1.4],[.3,-.5],[.25,.15],[-.25,.15],[-.3,-.5]],...X(2.5,2.7),.03,shell,'x');
  yoke.cylinder([side*2.67,0,0],[side,0,0],.3,.42,dark,40,[0,1,0]);
  yoke.cylinder([side*2.575,0,0],[side,0,0],.05,.47,grey,40,[0,1,0]);
  yoke.cylinder([side*2.505,0,0],[side,0,0],.17,.12,chrome,24,[0,1,0]);
  stage=2;
  // Foot flank: raised straps, recessed louvred graphite panel (both Y faces), web ribs.
  for(const sy of [-1,1]){
    const u=[0,sy,0], v=[1,0,0];
    recessed(yoke,[side*2.25,sy*.4,-2.2],u,v,.9,.7,6);
    yoke.beveledBox([side*1.62,sy*.4,-2.4],[.07,.08,.65],.015,grey,u,v);
    for(const x of [1.15,1.35]) yoke.beveledBox([side*x,sy*.4,-2.55],[.07,.1,.45],.015,shell,u,v);
  }
  yoke.cylinder([side*2.74,0,0],[side,0,0],.02,.43,chrome,40,[0,1,0]);
  yoke.cylinder([side*2.665,0,0],[side,0,0],.025,.44,chrome,40,[0,1,0]);
  yoke.cylinder([side*2.835,0,0],[side,0,0],.05,.3,grey,32,[0,1,0]);
  yoke.cylinder([side*2.875,0,0],[side,0,0],.04,.12,chrome,24,[0,1,0]);
  for(let i=0;i<8;i++){const t=i*tau/8; yoke.cylinder([side*2.825,.36*Math.cos(t),.36*Math.sin(t)],[side,0,0],.02,.022,chrome,6,[0,1,0]);}
  // Recessed dark panels in raised frames: column plate and vented foot panel with louvres.
  const panel=(x,y,z,w,h)=>{
    yoke.box([side*x,y,z],[.02,w,h],dark);
    for(const dz of [-h/2-.015,h/2+.015]) yoke.box([side*x,y,z+dz],[.04,w+.06,.03],grey);
    for(const dy of [-w/2-.015,w/2+.015]) yoke.box([side*x,y+dy,z],[.04,.03,h],grey);
  };
  panel(2.7,0,-.62,.3,.8);
  for(const z of [-1.0,-.25]) yoke.cylinder([side*2.71,0,z],[side,0,0],.025,.025,chrome,6,[0,1,0]);
  panel(2.78,0,-2.05,.5,.55);
  for(let i=0;i<5;i++) yoke.box([side*2.795,0,-2.25+i*.1],[.02,.44,.025],grey);
  for(const y of [-.3,.3]) for(const z of [-2.5,-1.6]) yoke.cylinder([side*2.79,y,z],[side,0,0],.025,.025,chrome,6,[0,1,0]);
  stage=0;
}
// Rotating turntable and collar: the dish sweep reaches 0.09 m above the crossbar, so the
// protective housing wraps the fixed azimuth drum instead of rising above the turntable.
stage=0;
yoke.cylinder([0,0,-2.74],up,.17,.95,dark,48);
yoke.cylinder([0,0,-3.0],up,.4,1.02,shell,48);
yoke.cylinder([0,0,-3.12],up,.1,1.06,dark,48);
stage=2;
for(let i=0;i<12;i++){const t=i*tau/12, u=[Math.cos(t),Math.sin(t),0]; yoke.beveledBox([1.03*u[0],1.03*u[1],-2.95],[.1,.14,.2],.02,grey,u,cross(up,u));}
stage=0;
const move=(face,offset)=>({...face,points:face.points.map(point=>add(point,offset))});
const whole=[...base.faces,...optic.faces.map(face=>move(face,sub(raised,pivot))),...yoke.faces.map(face=>move(face,raised))];
assert(base.faces.every(f=>f.points.every(p=>p.every((v,i)=>Number.isFinite(v)&&Math.abs(v)<=(i===2?1.25:2.5)+1e-7))), 'RX base envelope');

// Clearance check: dish sweep over the full elevation range against every yoke solid.
{
  const planes=solid=>{
    const pts=solid.flatMap(f=>f.points), c=mul(pts.reduce((a,b)=>add(a,b)),1/pts.length);
    const list=solid.flatMap(f=>{
      let n=[0,0,0];
      for(let i=0;i<f.points.length;i++){const a=f.points[i],b=f.points[(i+1)%f.points.length];n=add(n,[(a[1]-b[1])*(a[2]+b[2]),(a[2]-b[2])*(a[0]+b[0]),(a[0]-b[0])*(a[1]+b[1])]);}
      if(Math.hypot(...n)<1e-9) return [];
      n=unit(n); let d=n.reduce((t,v,i)=>t+v*f.points[0][i],0);
      if(n.reduce((t,v,i)=>t+v*c[i],0)>d){n=mul(n,-1);d=-d;}
      return [{n,d}];
    });
    const lo=[0,1,2].map(i=>Math.min(...pts.map(p=>p[i]))), hi=[0,1,2].map(i=>Math.max(...pts.map(p=>p[i])));
    return {list,lo,hi};
  };
  const obstacles=yoke.solids.map(planes).filter(o=>!(o.lo[2]>=-.13&&o.hi[2]<=.13)), tol=.03; // hub chrome is coaxial with the optics pivot
  const samples=[];
  for(const f of optic.faces) for(let k=1;k<f.points.length-1;k++){
    const [a,b,d]=[f.points[0],f.points[k],f.points[k+1]];
    const m=Math.max(1,Math.ceil(Math.max(Math.hypot(...sub(b,a)),Math.hypot(...sub(d,a)))/.08));
    for(let i=0;i<=m;i++) for(let j=0;j<=m-i;j++) samples.push(add(a,add(mul(sub(b,a),i/m),mul(sub(d,a),j/m))));
  }
  const rel=samples.map(p=>sub(p,pivot));
  const hits=new Map(), env=new Map(); let lowest=Infinity;
  for(let deg=-30;deg<=90.001;deg+=2.5){
    const theta=deg*Math.PI/180-(Math.PI/2-.27), cs=Math.cos(theta), sn=Math.sin(theta);
    for(const p of rel){
      const y=-p[1], z=-p[2];                       // model to game
      const q=[p[0],-(y*cs-z*sn),-(y*sn+z*cs)];     // rotate about X, back to model
      lowest=Math.min(lowest,q[2]);
      if(process.env.RX_ENV){const k=Math.round(q[0]/.25)+','+Math.round(q[1]/.25);env.set(k,Math.min(env.get(k)??9,q[2]));}
      for(const o of obstacles){
        if(q[0]<o.lo[0]-tol||q[0]>o.hi[0]+tol||q[1]<o.lo[1]-tol||q[1]>o.hi[1]+tol||q[2]<o.lo[2]-tol||q[2]>o.hi[2]+tol) continue;
        const depth=Math.max(...o.list.map(({n,d})=>n.reduce((t,v,i)=>t+v*q[i],0)-d));
        if(depth<tol) hits.set(o,Math.min(hits.get(o)??9,depth));
      }
    }
  }
  if(process.env.RX_ENV) for(let y=-1.25;y<=1.25;y+=.25) console.log('y'+y.toFixed(2).padStart(6),[0,.5,1,1.5,2,2.5].map(x=>(env.get(Math.round(x/.25)+','+Math.round(y/.25))??NaN).toFixed(2)).join(' '));
  // Full 360 deg azimuth: the base is axisymmetric under the yoke (modules are lower than the drum),
  // so moving parts only need to stay above the base surface at their own radius.
  const pts=yoke.faces.flatMap(f=>f.points), outer=Math.min(...pts.filter(p=>Math.hypot(p[0],p[1])>1.3).map(p=>raised[2]+p[2]));
  const inner=Math.min(...pts.filter(p=>Math.hypot(p[0],p[1])<=1.3).map(p=>raised[2]+p[2]));
  assert(outer>=.62+.05&&inner>=.68+.05,`Azimuth clearance: yoke bottom ${outer.toFixed(2)} outside r1.3, ${inner.toFixed(2)} inside`);
  assert(raised[2]+lowest>=1.1+.05,'Azimuth clearance: dish below base drum');
  console.log(`Azimuth OK: yoke bottom ${outer.toFixed(2)} (r>1.3), ${inner.toFixed(2)} (collar), dish ${(raised[2]+lowest).toFixed(2)}; base top 1.10`);
  if(hits.size) throw new Error('Clearance: dish hits yoke solids at '+[...hits.keys()].map(o=>`[${o.lo.map(v=>v.toFixed(2))}]-[${o.hi.map(v=>v.toFixed(2))}]`).join(' '));
  console.log(`Clearance OK: elevation -30..90, dish lowest h ${lowest.toFixed(2)}, ${samples.length} samples, ${obstacles.length} yoke solids`);
}
const groups=[
  ['',fbx([{name:name+'_Base',faces:base.faces.filter(f=>f.stage!==3)},{name:name+'_Terminal',section:'TerminalRight',faces:base.faces.filter(f=>f.stage===3)}])],
  ['_Optics',fbx([{name:name+'_Optics',faces:optic.faces,pivot}])],
  ['_Yoke',fbx([{name:name+'_Yoke',faces:yoke.faces}])],
  ['_Fractured',fbx([false,true].flatMap((right,i)=>[0,1,2,3].map(s=>({name:`Fracture_0${i+1}_S${s}`,group:'Fracture_0'+(i+1),section:s===3?'TerminalRight':undefined,faces:half(whole,right).filter(f=>f.stage===s),fracture:true})).filter(g=>g.faces.length)))]
];
for(const [suffix,geometry] of groups) {
  const file=stem+suffix+'.fbx';
  const id=suffix==='_Yoke'?'aec5b60a-b24f-4472-ad6d-f5e47265084e':read(file+'.meta').$Value.AssetID;
  fs.writeFileSync(file,geometry.contents);
  meta(original,file,id);

  const part=suffix==='_Optics'||suffix==='_Yoke';
  const modelFile=stem+suffix+'.model', doc=read(part?stem+'.model':modelFile);
  if(part){
    const model=doc.$Value;
    model.SuggestedModelSize=null;
    model.CollisionShapesAsset={AssetReference:'{G}'+read(path.join(source,asset,'RX',name+suffix+'_collision.gltf.meta')).$Value.AssetID,GroupsByFracture:[],GeneratePreciseCollider:true};
    model.GeometryAssets[0].AssetReference='{G}'+id;
    model.GeometryAssets[0].Transformations.Translation={X:0,Y:0,Z:0};
  }
  doc.$Value.GeometryAssets[0].UsedMaterials=geometry.materials;
  doc.$Value.MaterialAssignments=geometry.materials.map(MaterialName=>({MaterialName,MaterialReference:refs[MaterialName]}));
  write(modelFile,doc);
  if(suffix==='_Optics') meta(original,modelFile,'dc09351e-a09a-4498-86b4-7acb4b1f307e');
  else if(suffix==='_Yoke') meta(original,modelFile,'75cf95d3-bc7c-46c8-a422-34379e23ee31');
  else meta(modelFile+'.meta',modelFile,read(modelFile+'.meta').$Value.AssetID);
}

const tx = read(path.join(source,asset,'TX/LaserPowerTX_BlockModelDefinition.partialdef'));
const terminal = tx.$Value.Manipulator.Dummies.Changed.find(item=>item.Value?.Name==='TerminalRight').Value;
// Model geometry and the block definition share the SDK's 0.125 m offset.
terminal.Transform.Transform.Position={X:1.987,Y:.125,Z:1.165};
terminal.Scale={X:.15,Y:.3,Z:.05};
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

