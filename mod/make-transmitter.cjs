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
for (const name of ['PaintedMetalColorable','PaintedMetalGrey','PaintedMetalDarker','Chrome','Rubber','EmissiveGreen','Terminal']) {
  refs[name] = read(path.join(vanilla, 'BlockMaterials', name + '.def')).$Value.Guid;
}
const shell = 'PaintedMetalColorable', grey = 'PaintedMetalGrey', dark = 'PaintedMetalDarker';
const chrome = 'Chrome', rubber = 'Rubber';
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
  return {faces,box,beveledBox,profile,cylinder,rod};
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
  for(const x of [-1,1]){
    stage=2;
    optics.cylinder([x*1.03,.86,.27],barrel,1.68,.37,shell);
    optics.cylinder([x*1.03,.002,.27],barrel,.085,.29,grey);
    optics.cylinder([x*1.03,-.05,.27],barrel,.035,.09,'EmissiveGreen',16);
    stage=1;
    const axis=[x,0,0], u=[0,1,0], joint=[x*1.26,0,.63];
    optics.profile(joint,axis,[[-.125,0],[-.125,.38],[-.092,.44],[.056,.44],[.097,.41],[.097,.35]],grey,32,0,tau,u);
    optics.profile(joint,axis,[[.097,.35],[.118,.332],[.118,.272],[.071,.254]],chrome,32,0,tau,u);
    optics.cylinder(add(joint,mul(axis,.073)),axis,.05,.251,dark,28,u);
    optics.cylinder(add(joint,mul(axis,.104)),axis,.037,.14,chrome,12,u);
    for(let i=0;i<8;i++){
      const a=i*tau/8;
      optics.cylinder([x*1.36,.372*Math.cos(a),.63+.372*Math.sin(a)],axis,.035,.034,dark,6,u);
    }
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
  yoke.beveledBox([side*1.535,0,-1.23],[.17,.54,2.54],.035,shell);
  yoke.cylinder([side*1.56,0,0],[side,0,0],.22,.291,grey,32,[0,1,0]);
  yoke.cylinder([side*1.426,0,0],[side,0,0],.15,.117,chrome,24,[0,1,0]);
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
    model.CollisionShapesAsset={AssetReference:null,GroupsByFracture:[],GeneratePreciseCollider:true};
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

