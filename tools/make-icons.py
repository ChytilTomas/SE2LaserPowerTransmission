# Renders the approved TX/RX models (Fractured FBX = whole block at parking pose) to 200x200 transparent build-menu icons.
# Usage: python tools/make-icons.py [outdir]   (default: mod/LaserPowerEndpoints/Assets/<role>/LaserPower<role>_Icon.png)
import re,sys,os,zlib,struct,numpy as np
root=os.path.join(os.path.dirname(os.path.abspath(__file__)),'..','mod','LaserPowerEndpoints','Assets')
COL={'PaintedMetalColorable':(176,180,190),'PaintedMetalDarker':(84,88,98),'PaintedMetalGrey':(128,132,140),'Chrome':(215,220,228),
 'Rubber':(36,36,40),'PaintedMetalYellow':(218,172,42),'LaserPowerCyanLens':(70,225,240),'EmissiveOff':(55,75,68),'Terminal':(28,44,56),
 'LaserPowerCollectorGold':(205,165,60),'WarningStripes':(220,180,40)}
EMIS={'LaserPowerCyanLens':.55}
def png(path,a):
    h,w,_=a.shape; raw=b''.join(b'\0'+a[y].tobytes() for y in range(h))
    ck=lambda t,d:struct.pack('>I',len(d))+t+d+struct.pack('>I',zlib.crc32(t+d))
    open(path,'wb').write(b'\x89PNG\r\n\x1a\n'+ck(b'IHDR',struct.pack('>IIBBBBB',w,h,8,6,0,0,0))+ck(b'IDAT',zlib.compress(raw,9))+ck(b'IEND',b''))
def load(role):
    t=open(os.path.join(root,role,f'LaserPower{role}_Fractured.fbx'),encoding='utf-8').read()
    mats=[m[1] for m in re.findall(r'Material: (\d+), "Material::(\w+)"',t)]
    tris=[];tm=[]
    for g in t.split('Geometry: ')[1:]:
        arr=lambda k:np.array(re.search(k+r': \*\d+ \{ a: ([^}]*) \}',g)[1].split(','),float)
        v=arr('Vertices').reshape(-1,3); p=arr('PolygonVertexIndex').astype(int).reshape(-1,3); s=arr('Materials').astype(int)
        p[:,2]=-p[:,2]-1
        tris.append(v[p]); tm+= [mats[i] for i in s]
    return np.concatenate(tris),tm
def render(role,S=1000,out=200,yaw=-38,pitch=24):
    T,tm=load(role)
    T=T[:,:,[0,1,2]]*np.array([1,1,-1.])               # game z is down: make +z up
    a,b=np.radians(yaw),np.radians(pitch)
    Rz=np.array([[np.cos(a),-np.sin(a),0],[np.sin(a),np.cos(a),0],[0,0,1]]); Rx=np.array([[1,0,0],[0,np.cos(b),-np.sin(b)],[0,np.sin(b),np.cos(b)]])
    P=T@Rz.T@Rx.T                                       # view space: x right, z up, y depth (away)
    n=np.cross(P[:,1]-P[:,0],P[:,2]-P[:,0]); nl=np.linalg.norm(n,axis=1); ok=nl>1e-12; n[ok]/=nl[ok,None]
    n[~ok]=0
    sx,sy,sz=P[:,:,0],P[:,:,2],P[:,:,1]
    lo=np.array([sx.min(),sy.min()]);hi=np.array([sx.max(),sy.max()]);sc=S*.92/max(hi-lo); off=(S-(hi+lo)*sc)/2
    X=sx*sc+off[0]; Y=S-(sy*sc+off[1])
    img=np.zeros((S,S,3));al=np.zeros((S,S));zb=np.full((S,S),1e9)
    light=np.array([-.5,-.55,.65]);light/=np.linalg.norm(light)   # view space: from upper left, toward the viewer
    for i in range(len(P)):
        if not ok[i]: continue
        nn=n[i] if n[i][1]<0 else -n[i]                 # two-sided
        x0,x1=int(max(0,np.floor(X[i].min()))),int(min(S-1,np.ceil(X[i].max())))
        y0,y1=int(max(0,np.floor(Y[i].min()))),int(min(S-1,np.ceil(Y[i].max())))
        if x1<x0 or y1<y0: continue
        gx,gy=np.meshgrid(np.arange(x0,x1+1)+.5,np.arange(y0,y1+1)+.5)
        d=(Y[i,1]-Y[i,2])*(X[i,0]-X[i,2])+(X[i,2]-X[i,1])*(Y[i,0]-Y[i,2])
        if abs(d)<1e-9: continue
        l0=((Y[i,1]-Y[i,2])*(gx-X[i,2])+(X[i,2]-X[i,1])*(gy-Y[i,2]))/d
        l1=((Y[i,2]-Y[i,0])*(gx-X[i,2])+(X[i,0]-X[i,2])*(gy-Y[i,2]))/d
        l2=1-l0-l1
        m=(l0>=0)&(l1>=0)&(l2>=0)
        z=l0*sz[i,0]+l1*sz[i,1]+l2*sz[i,2]
        sub=zb[y0:y1+1,x0:x1+1]; w=m&(z<sub)
        if not w.any(): continue
        name=tm[i]; base=np.array(COL.get(name,(150,150,150)),float)/255
        dif=max(0,float(nn@light)); spec=max(0,float(nn@light))**12*(.5 if name=='Chrome' else .12)
        shade=.38+.72*dif+spec+EMIS.get(name,0)
        c=np.clip(base*shade,0,1)
        sub[w]=z[w]; img[y0:y1+1,x0:x1+1][w]=c; al[y0:y1+1,x0:x1+1][w]=1
    # downsample (premultiplied)
    k=S//out; pm=(img*al[...,None]).reshape(out,k,out,k,3).mean((1,3)); aa=al.reshape(out,k,out,k).mean((1,3))
    rgb=np.where(aa[...,None]>0,pm/np.maximum(aa[...,None],1e-6),0)
    return np.dstack([(np.clip(rgb,0,1)**(1/1.0)*255).astype(np.uint8),(aa*255).astype(np.uint8)])
if __name__=='__main__':
    for role in ('TX','RX'):
        im=render(role); d=sys.argv[1] if len(sys.argv)>1 else os.path.join(root,role)
        os.makedirs(d,exist_ok=True); png(os.path.join(d,f'LaserPower{role}_Icon.png'),im); print(role,im.shape)
