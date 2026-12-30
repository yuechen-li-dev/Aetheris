from ov import *
import json,struct
z=np.load('rig.npz');names=[str(n) for n in z['names']];nk=len(names);O='../web/data/'
hv,hf,huv,hk=z['head'],z['headf'],z['headuv'],z['headk']
# --- render vertices split at UV seams
c=np.concatenate([hf.reshape(-1,1).astype(np.float64),huv.reshape(-1,2).round(5)],1);u,inv=np.unique(c,axis=0,return_inverse=True);vmax=u[:,2].max();print('render verts',len(u),'uv v max',vmax)
# caruncles
def ball(k,s):
    c0=k+np.array([s*.17,0,-.16]);a,b=np.meshgrid(np.linspace(0,np.pi,12),np.linspace(0,2*np.pi,16),indexing='ij');p=c0+.21*np.stack([np.sin(a)*np.cos(b),np.cos(a),np.sin(a)*np.sin(b)],-1).reshape(-1,3);I=np.arange(192).reshape(12,16);q=np.stack([I[:-1,:-1],I[1:,:-1],I[1:,1:],I[:-1,1:]],-1).reshape(-1,4);return p,np.vstack([q[:,[0,1,2]],q[:,[0,2,3]]])
cp=[ball(z['car'][0],1),ball(z['car'][1],-1)]
strands=[z['brow'].reshape(-1,3),z['lash'].reshape(-1,3)]
parts=[(hv,hk),(z['bag'],z['bagk']),(z['mouth'],np.stack([z['mouthj'] if n=='JawOpen' else np.zeros_like(z['mouthj']) for n in names]))]+[(p,None) for p,_ in cp]+[(strands[0],z['browk'].reshape(nk,-1,3)),(strands[1],z['lashk'].reshape(nk,-1,3))]
off=np.cumsum([0]+[len(p[0]) for p in parts]);P=np.vstack([p[0] for p in parts]);K=np.concatenate([p[1] if p[1] is not None else np.zeros((nk,len(p[0]),3)) for p in parts],1);print('pool',len(P),off)
tris=[hf,z['bagf']+off[1],z['mouthf']+off[2],cp[0][1]+off[3],cp[1][1]+off[4]];tooth=z['tooth']
# ambient occlusion on the skin, hair counted as a cap
sc=scene(hv,hf);n=np.zeros_like(hv);pn=np.cross(hv[hf][:,1]-hv[hf][:,0],hv[hf][:,2]-hv[hf][:,0])
for k in range(3): np.add.at(n,hf[:,k],pn)
n/=np.linalg.norm(n,axis=1)[:,None]+1e-9;rng=np.random.default_rng(3);ao=np.zeros(len(hv));m=96
for _ in range(m):
    d=rng.normal(size=hv.shape);d/=np.linalg.norm(d,axis=1)[:,None];d=n+d*.999;d/=np.linalg.norm(d,axis=1)[:,None]+1e-9;r=sc.run((hv+n*.04).astype(np.float32),d.astype(np.float32),query='DISTANCE');ao+=np.where(r<14,np.clip(r/14,0,1)**.7,1)
ao=ao/m;_i=np.load('body/headidx.npy');HY=np.load('body/bodyA.npz')['Y0'][_i];ab=np.load('body/ao.npy')[np.load('body/headidx.npy')];wb=np.clip((153-HY)/4,0,1);ao=(ao*(1-wb)+ab*wb)*m;A=np.ones(len(P));A[:len(hv)]=ao/m;print('ao',np.percentile(ao/m,[1,20,50,90]).round(2))
# render vertex list: pool index, uv, material (0 skin 1 gum 2 tooth 3 lining 4 caruncle)
rv=[np.stack([u[:,0],u[:,1],u[:,2]/vmax,np.zeros(len(u))],1)];ri=[inv.reshape(-1,3)];base=len(u)
def add(f,mat):
    global base
    q,i=np.unique(f,return_inverse=True);rv.append(np.stack([q,0*q,0*q,0*q+mat],1).astype(float));ri.append(i.reshape(-1,3)+base);base+=len(q)
add(tris[1],3);add(tris[2][tooth==0],1);add(tris[2][tooth==1],2);add(tris[3],4);add(tris[4],4)
RV=np.vstack(rv);RI=np.vstack(ri).astype(np.uint32)
# sculpting uses all pool triangles for normals
AT=np.vstack(tris).astype(np.uint32);nv=off[5];deg=np.bincount(AT.ravel(),minlength=nv);co=np.r_[0,np.cumsum(deg)].astype(np.uint32);cl=(np.argsort(AT.ravel(),kind='stable')//3).astype(np.uint32)
QP,QD=1/600,1/6000
bufs=[];man={}
def put(k,a):
    a=np.ascontiguousarray(a);o=sum(len(b) for b in bufs);man[k]=[a.dtype.name,o,int(a.size)];b=a.tobytes();bufs.append(b+bytes(-len(b)%4))
C=np.array([0,160,0.]);q=lambda x:np.clip(np.round((x-C)/QP),-32767,32767).astype(np.int16)
put('pos',q(P));put('ao',(A*255).astype(np.uint8));ks=[];
kr=[]
for a in range(nk):
    i=np.nonzero(np.linalg.norm(K[a],axis=1)>.004)[0].astype(np.uint16 if len(P)<65536 else np.uint32);put(f'ki{a}',i);put(f'kd{a}',np.round(K[a][i]/QD).clip(-32767,32767).astype(np.int16))
put('rvp',RV[:,0].astype(np.uint32));put('rvuv',(RV[:,1:3]*65535).round().clip(0,65535).astype(np.uint16));put('rvm',RV[:,3].astype(np.uint8));u_=RV[RI.astype(int),0].astype(int);HY=np.r_[HY,np.full(len(P)-len(HY),999.)];up=HY[u_].max(1)>=147.0   # where the body mesh takes over, by point and not by height
put('index',RI[up|(u_.min(1)>=len(hv))]);put('tris',AT);put('csro',co);put('csri',cl)
old=json.load(open('mara_old.json'))
json.dump(dict(long=old['long'],names=names,arrays=man,qp=QP,qd=QD,center=C.tolist(),pool=len(P),surf=int(nv),brow=[int(off[5]),len(z['brow']),5],lash=[int(off[6]),len(z['lash']),6],eyes=z['eyes'].tolist(),hair=old['hair']),open(O+'mara.json','w'))
open(O+'face.bin','wb').write(b'MARA face v1'.ljust(16,b'\n')+b''.join(bufs))
im=cv2.imread('l_skin2.png');bm=cv2.imread('l_bump.png',0);H=im.shape[0];top=int((1-vmax)*H);im,bm=im[top:],bm[top:];w=2048;hh=int(im.shape[0]*w/im.shape[1]);cv2.imwrite(O+'skin.jpg',cv2.resize(im,(w,hh),interpolation=cv2.INTER_AREA),[1,90]);cv2.imwrite(O+'detail.jpg',cv2.resize(bm,(w,hh),interpolation=cv2.INTER_AREA),[1,86]);cv2.imwrite(O+'eye.jpg',cv2.resize(cv2.imread('l_eye.png')[:640],(1024,640),interpolation=cv2.INTER_AREA),[1,92])
import os
for f in os.listdir(O): print(f,os.path.getsize(O+f)//1024,'KB')
