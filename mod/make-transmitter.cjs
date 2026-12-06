const fs = require('node:fs');
const path = require('node:path');
const {createHash} = require('node:crypto');
const assert = require('node:assert/strict');

// Run with a staging directory and optionally the path to the SDK project.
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
for (const name of ['PaintedMetalColorable','PaintedMetalGrey','PaintedMetalDarker','Chrome','Rubber','EmissiveOff','Terminal','PaintedMetalYellow','WarningStripes']) {
  refs[name] = read(path.join(vanilla, 'BlockMaterials', name + '.def')).$Value.Guid;
}
const shell = 'PaintedMetalColorable', grey = 'PaintedMetalGrey', dark = 'PaintedMetalDarker';
const chrome = 'Chrome', rubber = 'Rubber', yellow = 'PaintedMetalYellow', stripes = 'WarningStripes';
const cyan = 'LaserPowerCyanLens';
refs[cyan] = read(path.join(source,asset,'TX',cyan+'.def')).$Value.Guid;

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
  const faces = [];
  const emit = (points, material, normals) => faces.push({points, material, normals, stage});
  function beveledBox([x,y,z], [width,depth,height], bevel, material) {
    const w=width/2, d=depth/2, h=height/2;
    const tiers = [[-h,bevel],[-h+bevel,0],[h-bevel,0],[h,bevel]]
      .map(([level,inset])=>{
        const a=w-inset, b=d-inset, c=Math.max(.001,bevel-inset);
        return [[a,b-c],[a-c,b],[-a+c,b],[-a,b-c],[-a,-b+c],[-a+c,-b],[a-c,-b],[a,-b+c]]
          .map(([u,v])=>[x+u,y+v,z+level]);
      });
    emit([...tiers[0]].reverse(),material);
    for(let i=1;i<tiers.length;i++) {
      for(let j=0;j<8;j++){
        const k=(j+1)%8;
        emit([tiers[i-1][j],tiers[i-1][k],tiers[i][k],tiers[i][j]],material);
      }
    }
    emit(tiers[3],material);
  }
  function box(center, size, material, u=xAxis, v=[0,1,0]) {
    const w = cross(u,v);
    const corners = [[-1,-1,-1],[1,-1,-1],[-1,1,-1],[1,1,-1],[-1,-1,1],[1,-1,1],[-1,1,1],[1,1,1]]
      .map(([a,b,c])=>add(center,add(mul(u,a*size[0]/2),add(mul(v,b*size[1]/2),mul(w,c*size[2]/2)))));
    for (const indices of [[0,2,3,1],[4,5,7,6],[0,1,5,4],[2,6,7,3],[0,4,6,2],[1,3,7,5]]) {
      emit(indices.map(i=>corners[i]),material);
    }
  }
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
  function cylinder(center, axis, length, radius, material, segments=32, u=xAxis) {
    const h=length/2, edge=Math.min(.035,h/3,radius/3);
    profile(center,axis,[[-h,0],[-h,radius-edge],[-h+edge,radius],[h-edge,radius],[h,radius-edge],[h,0]],material,segments,0,tau,u);
  }
  function rod(a,b,r,material,segments=8) {
    const axis=unit(sub(b,a));
    const u=unit(cross(Math.abs(axis[2])>.9?xAxis:up,axis));
    cylinder(lerp(a,b,.5),axis,Math.hypot(...sub(b,a))+.01,r,material,segments,u);
  }
  // Convex prism: xz polygon extruded between y0 and y1, faces oriented outward.
  function hull(poly,y0,y1,material,axis='y'){
    const pt=(i,y)=>axis==='x'?[y,poly[i][0],poly[i][1]]:[poly[i][0],y,poly[i][1]];
    const all=poly.flatMap((_,i)=>[pt(i,y0),pt(i,y1)]);
    const c=mul(all.reduce((a,b)=>add(a,b)),1/all.length);
    const put=points=>{
      const n=cross(sub(points[1],points[0]),sub(points[2],points[0]));
      const m=mul(points.reduce((a,b)=>add(a,b)),1/points.length);
      emit(n.reduce((t,v,i)=>t+v*(m[i]-c[i]),0)<0?[...points].reverse():points,material);
    };
    put(poly.map((_,i)=>pt(i,y0))); put(poly.map((_,i)=>pt(i,y1)));
    for(let i=0;i<poly.length;i++){const k=(i+1)%poly.length; put([pt(i,y0),pt(k,y0),pt(k,y1),pt(i,y1)]);}
  }
  return {faces,box,beveledBox,profile,cylinder,rod,hull};
}

function transmitter(base, optics) {
  base.profile([0,.27,0],up,[[-2.5,0],[-2.5,1.82],[-2.44,1.98],[-2.22,1.98],[-2.15,1.85],[-2.15,0]],shell);
  base.cylinder([0,.27,-2.36],up,.07,2.0,dark);
  base.cylinder([0,.27,-2.07],up,.15,1.52,chrome);
  base.cylinder([0,.27,-1.62],up,.86,1.24,shell);
  base.cylinder([0,.27,-1.15],up,.12,1.29,dark);
  for(let i=0;i<16;i++) {
    const a=i*tau/16;
    base.cylinder([1.73*Math.cos(a),.27+1.73*Math.sin(a),-2.11],up,.11,.08,dark,6);
  }
  for(const x of [-1,1]) {
    stage=0;
    base.beveledBox([x*1.14,.28,-.52],[.42,1.35,1.35],.045,grey);
    base.beveledBox([x*1.58,.48,-.77],[1.16,1.57,.29],.04,dark);
    stage=2;
    base.beveledBox([x*1.65,.53,-.42],[.79,1.13,.58],.048,shell);
    base.beveledBox([x*1.65,.53,-.11],[.93,1.23,.12],.025,grey);
    base.cylinder([x*1.64,-.052,-.43],barrel,.07,.22,rubber);
    for(let i=-2;i<=2;i++) base.box([x*1.64,-.097,-.43+i*.065],[.34,.04,.021],chrome);
    base.box([x*1.76,-.028,-.90],[.11,.05,.22],cyan);
  }
  stage=2;
  // Static azimuth stator under the rotating yoke (rotor is in the Yoke model).
  stage=0;
  base.cylinder([0,0,-1.05],up,.08,.88,dark);
  base.cylinder([0,0,-.82],up,.46,.74,grey);
  base.cylinder([0,0,-.60],up,.05,.78,chrome);
  stage=2;
  for(let i=0;i<12;i++){
    const t=i*tau/12+tau/24;
    base.cylinder([.82*Math.cos(t),.82*Math.sin(t),-1.005],up,.03,.03,chrome,6);
  }
  for(let i=0;i<16;i++){
    const t=i*tau/16, cs=Math.cos(t), sn=Math.sin(t);
    base.box([.76*cs,.76*sn,-.82],[.07,.06,.36],dark,[cs,sn,0],[-sn,cs,0]);
  }
  for(const s of [-1,1]){
    base.beveledBox([0,s*.76,-.83],[.4,.03,.3],.008,shell);
    for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) base.cylinder([a*.16,s*.78,-.83+b*.11],[0,s,0],.02,.025,chrome,6);
    for(let i=0;i<4;i++) base.box([0,s*.775,-.9+i*.045],[.26,.012,.02],dark);
  }
  stage=2;
  // Column hatches: maintenance panel, bolts, handle, vent slots and warning decal on both Y faces.
  for(const s of [-1,1]){
    const y=.27+s*1.245, z=-1.62;
    base.beveledBox([0,y+s*.012,z],[.62,.03,.5],.01,grey);
    for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) base.cylinder([a*.26,y+s*.033,z+b*.2],[0,s,0],.02,.03,chrome,6);
    base.rod([-.14,y+s*.05,z+.02],[.14,y+s*.05,z+.02],.015,chrome);
    base.box([0,y+s*.034,z+.14],[.4,.02,.1],dark);
    base.box([0,y+s*.046,z+.14],[.34,.012,.05],'EmissiveOff'); // status light: recoloured by the plugin
    for(let i=0;i<4;i++) base.box([0,y+s*.03,z-.1-i*.035],[.36,.012,.014],dark);
  }
  // Buttress gussets under the outer support plates, saddle brackets tying the stator to the support blocks.
  for(const x of [-1,1]){
    stage=0;
    base.hull([[x*1.0,-.905],[x*2.0,-.905],[x*1.45,-1.55],[x*1.1,-1.55]],.04,.92,dark);
    base.beveledBox([x*.86,0,-.84],[.18,.56,.3],.025,dark);
    stage=2;
    const ux=-x*.55, uz=-.635, un=Math.hypot(ux,uz), u=[ux/un,0,uz/un];
    const out=[x*.635/un,0,-.55/un], mid=[x*1.725,.48,-1.2325], at=(k,d)=>add(add(mid,mul(u,k)),mul(out,d));
    for(const dy of [-.28,0,.28]) base.box(add(at(-.12,.012),[0,dy,0]),[.38,.1,.016],dark,u,[0,1,0]);
    for(const dy of [-.33,.33]) base.cylinder(add(at(.18,.03),[0,dy,0]),out,.03,.028,chrome,6);
    for(const dy of [-.18,.18]) base.cylinder([x*.85,dy,-.675],up,.02,.03,chrome,6);
  }
  // Rim guard bumpers around the lower dark ring.
  for(let i=0;i<8;i++){
    const a=i*tau/8+tau/16;
    base.cylinder([1.3*Math.cos(a),.27+1.3*Math.sin(a),-1.15],up,.1,.05,yellow,8);
  }
  for(const x of [-1,1]){
    // Housing service panels, vents, bolts and warning decals.
    base.beveledBox([x*1.65,1.105,-.42],[.62,.03,.42],.01,grey);
    for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) base.cylinder([x*1.65+a*.26,1.125,-.42+b*.16],[0,1,0],.02,.028,chrome,6);
    for(let i=0;i<4;i++) base.box([x*1.65,1.122,-.5+i*.05],[.4,.012,.02],dark);
    base.box([x*1.65,-.037,-.42],[.56,.026,.34],dark);
  }
  stage=3;
  // The face UVs map the stock Terminal texture to the entire display.
  base.beveledBox([2.075,.442,-.408],[.106,.29,.44],.026,dark);
  base.beveledBox([2.123,.442,-.408],[.060,.24,.39],.016,chrome);
  base.box([2.147,.442,-.408],[.022,.186,.336],dark);
  base.faces.push({
    material:'Terminal', stage,
    points:[[2.159,.367,-.558],[2.159,.517,-.558],[2.159,.517,-.258],[2.159,.367,-.258]],
    uv:[[0,1],[1,1],[1,0],[0,0]]
  });
  stage=1;
  const c=[0,0,.63];
  optics.profile(c,barrel,[[-2.15,0],[-2.15,.84],[-2.02,1.04],[-1.58,1.12],[-.42,1.12],[-.19,1.0],[.45,1.0],[.62,1.12],[1.03,1.12]],shell);
  for(let i=0;i<8;i++){
    const start=i*tau/8;
    optics.profile(c,barrel,[[1.03,1.12],[2.28,1.12],[2.32,1.105]],shell,6,start+.008,tau/8-.016);
  }
  optics.profile(c,barrel,[[1.03,1.112],[2.32,1.098]],dark);
  optics.profile(c,barrel,[[2.28,1.12],[2.47,1.05],[2.49,.94],[2.35,.884],[2.25,.857]],shell);
  optics.profile(c,barrel,[[2.35,.884],[2.30,.865],[2.22,.823],[2.14,.806],[2.055,.758],[1.93,.746]],dark);
  optics.profile(c,barrel,[[2.33,.878],[2.312,.860],[2.28,.850]],chrome);
  optics.profile(c,barrel,[[2.19,.817],[2.16,.800],[2.14,.773]],chrome);
  for(const [d,r,w] of [[-1.91,1.073,.10],[-.57,1.142,.11],[.36,1.029,.11],[.79,1.14,.14],[2.42,1.065,.09]]) {
    optics.profile(c,barrel,[[d-w/2,r-.05],[d-w/2,r],[d+w/2,r],[d+w/2,r-.05]],d<0?dark:chrome);
  }
  optics.profile(c,barrel,[[2.125,.785],[2.075,.750],[2.025,.716],[1.986,.667],[1.976,.620]],cyan);
  optics.profile(c,barrel,[[1.976,.620],[1.965,.552],[1.963,.500]],dark);
  optics.profile(c,barrel,[[1.995,.500],[1.982,.431],[1.971,.325],[1.964,0]],cyan);
  for(let i=0;i<12;i++){
    const a=i*tau/12;
    optics.cylinder([1.125*Math.cos(a),-.81,.63+1.125*Math.sin(a)],barrel,.035,.038,dark,6);
  }
  stage=2;
  optics.beveledBox([0,.7,1.8],[.9,1.37,.32],.042,dark);
  optics.beveledBox([0,.69,2.04],[1.12,1.46,.17],.035,shell);
  optics.box([0,-.055,1.89],[.17,.055,.10],cyan);
  // Rear circular cover: hub, hazard ring, cooling vents, bolted maintenance panels.
  {
    const rear = a => [0,-a,.63];
    optics.cylinder(rear(-2.168),barrel,.036,.26,chrome,24);
    optics.cylinder(rear(-2.176),barrel,.036,.17,dark,24);
    for(let i=0;i<12;i++){
      const t=i*tau/12;
      optics.cylinder([.215*Math.cos(t),2.19,.63+.215*Math.sin(t)],barrel,.03,.018,chrome,6);
    }
    for(let i=0;i<8;i++){
      const t=i*tau/8, cs=Math.cos(t), sn=Math.sin(t), u=[cs,0,sn], v=[-sn,0,cs], o=[.45*cs,2.162,.63+.45*sn];
      optics.box(o,[.3,.2,.024],grey,u,v);
      for(const k of [-1.5,-.5,.5,1.5]) optics.box(add(o,[...mul(v,k*.04)]).map((q,j)=>j===1?2.172:q),[.24,.02,.03],dark,u,v);
    }
    for(let i=0;i<8;i++){
      const t=i*tau/8+tau/16, cs=Math.cos(t), sn=Math.sin(t), u=[cs,0,sn], v=[-sn,0,cs], o=[.68*cs,2.166,.63+.68*sn];
      optics.box(o,[.17,.22,.032],i%2?dark:grey,u,v);
      for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) optics.cylinder([o[0]+u[0]*a*.065+v[0]*b*.09,2.185,o[2]+u[2]*a*.065+v[2]*b*.09],barrel,.03,.017,chrome,6);
    }
  }
  for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) optics.cylinder([a*.5,.69+b*.6,2.13],up,.03,.03,chrome,6);
  for(const x of [-1,1]){
    stage=2;
    optics.cylinder([x*1.03,.86,.27],barrel,1.68,.37,shell);
    optics.cylinder([x*1.03,.002,.27],barrel,.085,.29,grey);
    optics.cylinder([x*1.03,-.05,.27],barrel,.035,.09,'EmissiveOff',16);
    stage=1;
    const axis=[x,0,0], u=[0,1,0], joint=[x*1.26,0,.63];
    optics.profile(joint,axis,[[-.125,0],[-.125,.38],[-.092,.44],[.056,.44],[.097,.41],[.097,.35]],grey,32,0,tau,u);
    optics.profile(joint,axis,[[.097,.35],[.118,.332],[.118,.272],[.071,.254]],chrome,32,0,tau,u);
    optics.cylinder(add(joint,mul(axis,.073)),axis,.05,.251,dark,28,u);
    optics.cylinder(add(joint,mul(axis,.104)),axis,.037,.14,chrome,12,u);
    // Protective rubber boot around the joint and an exposed ball-bearing ring.
    optics.profile(joint,axis,[[-.07,.44],[-.07,.468],[-.02,.482],[.03,.468],[.03,.44]],rubber,32,0,tau,u);
    for(let i=0;i<12;i++){
      const a=i*tau/12;
      optics.cylinder(add(joint,add(mul(axis,.12),[0,.3*Math.cos(a),.3*Math.sin(a)])),axis,.03,.02,dark,6,u);
    }
    for(let i=0;i<8;i++){
      const a=i*tau/8;
      optics.cylinder([x*1.36,.372*Math.cos(a),.63+.372*Math.sin(a)],axis,.035,.034,dark,6,u);
    }
    stage=2;
    // Side housing service panel with bolts and vents.
    optics.beveledBox([x*1.405,.86,.27],[.03,.8,.42],.01,grey);
    for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) optics.cylinder([x*1.425,.86+a*.34,.27+b*.16],axis,.02,.026,chrome,6,u);
    for(let i=0;i<4;i++) optics.box([x*1.42,.86,.17+i*.045],[.012,.5,.02],dark);
    stage=1;
    optics.beveledBox([x*.79,.28,1.38],[.13,.51,.32],.023,grey);
    stage=2;
    for(let i=0;i<3;i++){
      const n=i*.095;
      const points=[[x*(.58+n),.85,2.04],[x*(.63+n),1.52,2.12],[x*(.73+n),2.02,1.73],[x*(.81+n),2.24,1.19],[x*(.81+n),2.26,.48],[x*(.73+n),2.10,.03]];
      for(let j=1;j<points.length;j++) optics.rod(points[j-1],points[j],.041,rubber);
    }
  }
  return c;
}

function half(faces,right) {
  const inside = p => right ? p[0]>=0 : p[0]<=0;
  return faces.flatMap(face=>{
    if(face.points.every(inside)) return [face];
    const out=[];
    for(let i=0;i<face.points.length;i++){
      const a=face.points[i], b=face.points[(i+1)%face.points.length];
      if(inside(a)) out.push(a);
      if(a[0]*b[0]<0) out.push(lerp(a,b,-a[0]/(b[0]-a[0])));
    }
    return out.length>=3 ? [{points:out,material:face.material,stage:face.stage}] : [];
  });
}

function fbx(groups) {
  const header = fs.readFileSync(path.join(source,asset,'TX/LaserPowerTX.fbx'),'utf8').split('Objects:')[0];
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

const name='LaserPowerTX';
const stem=path.join(output,name);
const original=path.join(source,asset,'TX',name+'.fbx.meta');
const base=mesh(), optic=mesh(), yoke=mesh();
const pivot=transmitter(base,optic), raised=[0,0,2.70];
stage=0;
base.cylinder([0,0,.085],up,.21,.76,grey);
base.cylinder([0,0,.185],up,.070,.71,chrome);
yoke.beveledBox([0,0,-2.49],[3.18,.54,.17],.038,dark);
for(const side of [-1,1]){
  const X=(a,b)=>[side*a,side*b].sort((m,n)=>m-n);
  // Tapered main arm plate: wide foot, narrow neck at the pitch hub.
  stage=0;
  yoke.hull([[-.44,-2.41],[.44,-2.41],[.34,-1.7],[.27,-.9],[.22,.3],[-.22,.3],[-.27,-.9],[-.34,-1.7]],...X(1.45,1.62),shell,'x');
  yoke.hull([[1.5,-2.42],[1.88,-2.42],[1.88,-2.2],[1.64,-1.68],[1.5,-1.68]].map(([x,z])=>[side*x,z]),-.30,.30,dark);
  yoke.cylinder([side*1.56,0,0],[side,0,0],.22,.291,grey,32,[0,1,0]);
  yoke.cylinder([side*1.426,0,0],[side,0,0],.15,.117,chrome,24,[0,1,0]);
  stage=2;
  // Raised armour spine with side ribs.
  yoke.hull([[-.18,-2.1],[.18,-2.1],[.21,-1.5],[.17,-.85],[-.17,-.85],[-.21,-1.5]],...X(1.6,1.72),grey,'x');
  for(const y of [-1,1]) yoke.hull([[y*.3-.03,-2.3],[y*.3+.03,-2.3],[y*.3+.03,-1.2],[y*.3-.03,-1.2]],...X(1.6,1.7),dark,'x');
  for(const z of [-2.0,-1.7,-1.4,-1.1]) yoke.box([side*1.72,0,z],[.014,.3,.06],dark);
  for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) yoke.cylinder([side*1.73,a*.12,-1.47+b*.5],[side,0,0],.025,.03,chrome,6,[0,1,0]);
  // Pitch-drive pod: cylindrical motor with end cap, neck to the hub and cooling fins.
  yoke.box([side*1.66,0,-.36],[.24,.2,.3],dark);
  yoke.cylinder([side*1.8,0,-.62],[side,0,0],.34,.19,shell,28,[0,1,0]);
  yoke.cylinder([side*1.98,0,-.62],[side,0,0],.05,.15,chrome,24,[0,1,0]);
  for(let i=0;i<5;i++) yoke.cylinder([side*(1.68+i*.065),0,-.62],[side,0,0],.025,.2,dark,24,[0,1,0]);
  // Hub boss with bolt ring and cap.
  yoke.cylinder([side*1.7,0,0],[side,0,0],.08,.35,dark,32,[0,1,0]);
  yoke.cylinder([side*1.73,0,0],[side,0,0],.04,.22,chrome,24,[0,1,0]);
  for(let i=0;i<10;i++){const t=i*tau/10; yoke.cylinder([side*1.75,.29*Math.cos(t),.29*Math.sin(t)],[side,0,0],.03,.028,chrome,6,[0,1,0]);}
  yoke.cylinder([side*1.45,0,0],[side,0,0],.06,.2,rubber,24,[0,1,0]);
}
stage=0;
yoke.cylinder([0,0,-2.99],up,.52,.66,shell);
yoke.cylinder([0,0,-3.22],up,.06,.7,chrome);
yoke.cylinder([0,0,-3.265],up,.03,.69,dark);
stage=2;
for(let i=0;i<16;i++){
  const t=i*tau/16, cs=Math.cos(t), sn=Math.sin(t);
  yoke.box([.675*cs,.675*sn,-2.93],[.04,.07,.34],grey,[cs,sn,0],[-sn,cs,0]);
}
for(let i=0;i<12;i++){
  const t=i*tau/12+tau/24;
  yoke.cylinder([.62*Math.cos(t),.62*Math.sin(t),-3.2],up,.04,.03,chrome,6);
}
for(const s of [-1,1]){
  yoke.beveledBox([0,s*.68,-2.99],[.42,.03,.3],.008,grey);
  for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) yoke.cylinder([a*.18,s*.70,-2.99+b*.11],[0,s,0],.02,.025,chrome,6);
  for(let i=0;i<4;i++) yoke.box([0,s*.695,-3.06+i*.045],[.3,.012,.02],dark);
}
stage=2;
yoke.beveledBox([0,0,-2.3325],[2.0,.5,.165],.03,shell);
yoke.beveledBox([0,0,-2.255],[1.7,.4,.012],.004,dark);
for(let i=-4;i<=4;i++) yoke.box([i*.17,0,-2.25],[.1,.3,.012],i%2?dark:chrome);
for(const [a,b] of [[-1,-1],[1,-1],[-1,1],[1,1]]) yoke.cylinder([a*.93,b*.19,-2.248],up,.02,.03,chrome,6);
for(const x of [-1,1]){
  yoke.beveledBox([x*1.33,0,-2.185],[.26,.5,.46],.03,dark);
  yoke.beveledBox([x*1.33,0,-1.93],[.24,.5,.04],.01,grey);
  yoke.rod([x*1.0,0,-2.3325],[x*1.215,0,-2.3325],.06,rubber);
  for(const z of [-2.05,-2.31]) yoke.cylinder([x*1.33,.255,z],[0,1,0],.02,.03,chrome,6);
}
const move=(face,offset)=>({...face,points:face.points.map(point=>add(point,offset))});
const whole=[...base.faces,...optic.faces.map(face=>move(face,sub(raised,pivot))),...yoke.faces.map(face=>move(face,raised))];
assert(base.faces.every(f=>f.points.every(p=>p.every(v=>Number.isFinite(v)&&Math.abs(v)<=2.5+1e-7))), 'TX base envelope');
const groups=[
  ['',fbx([{name:name+'_Base',faces:base.faces.filter(f=>f.stage!==3)},{name:name+'_Terminal',section:'TerminalRight',faces:base.faces.filter(f=>f.stage===3)}])],
  ['_Optics',fbx([{name:name+'_Optics',faces:optic.faces,pivot}])],
  ['_Yoke',fbx([{name:name+'_Yoke',faces:yoke.faces}])],
  ['_Fractured',fbx([false,true].flatMap((right,i)=>[0,1,2,3].map(s=>({name:`Fracture_0${i+1}_S${s}`,group:'Fracture_0'+(i+1),section:s===3?'TerminalRight':undefined,faces:half(whole,right).filter(f=>f.stage===s),fracture:true})).filter(g=>g.faces.length)))]
];
for(const [suffix,geometry] of groups) {
  const file=stem+suffix+'.fbx';
  const id=suffix==='_Yoke'?'aec5b60a-b24f-4472-ad6d-f5e47265084f':read(file+'.meta').$Value.AssetID;
  fs.writeFileSync(file,geometry.contents);
  meta(original,file,id);

  const part=suffix==='_Optics'||suffix==='_Yoke';
  const modelFile=stem+suffix+'.model', doc=read(part?stem+'.model':modelFile);
  if(part){
    const model=doc.$Value;
    model.SuggestedModelSize=null;
    model.CollisionShapesAsset={AssetReference:'{G}'+read(path.join(source,asset,'TX',name+suffix+'_collision.gltf.meta')).$Value.AssetID,GroupsByFracture:[],GeneratePreciseCollider:true};
    model.GeometryAssets[0].AssetReference='{G}'+id;
    model.GeometryAssets[0].Transformations.Translation={X:0,Y:0,Z:0};
  }
  doc.$Value.GeometryAssets[0].UsedMaterials=geometry.materials;
  doc.$Value.MaterialAssignments=geometry.materials.map(MaterialName=>({MaterialName,MaterialReference:refs[MaterialName]}));
  write(modelFile,doc);
  if(suffix==='_Optics') meta(original,modelFile,'dc09351e-a09a-4498-86b4-7acb4b1f307f');
  else if(suffix==='_Yoke') meta(original,modelFile,'75cf95d3-bc7c-46c8-a422-34379e23ee30');
  else meta(modelFile+'.meta',modelFile,read(modelFile+'.meta').$Value.AssetID);
}

const battery = read(path.join(vanilla,'Blocks/Batteries/Battery/250/Battery250_BlockModelDefinition.partialdef'));
const terminal = battery.$Value.Manipulator.Dummies.Changed.find(item=>item.Value?.Name==='TerminalRight').Value;
// Model geometry and the block definition share the SDK's 0.125 m offset.
terminal.Transform.Transform.Position={X:2.284,Y:-.317,Z:.533};
terminal.Scale={X:.15,Y:.3,Z:.05};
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

