from posem import *
import json
O=dict(np.load('poses.npz'));O_=json.load(open('../../web/data/mara.json'));F=faces;H=np.load('../l_head.npz');SEAT=37;W8=(sw*(sw>1e-5)).astype(float)
st=lambda a,b,t:np.clip((t-a)/(b-a),0,1)**2*(3-2*np.clip((t-a)/(b-a),0,1))
import os
Y0=B['Y0'] if 'Y0' in B.files else V[:,1]                  # heights before the neck was seated: the cuts below follow points, not places
# Mara plus the grafted hands and feet, as one mesh
g=np.load('graft.npz');NM=len(V);VM=V;keepf=~g['drop'];zp=g['zip'];zf=np.where(zp[:,:,0]==0,zp[:,:,1]+NM,zp[:,:,1]);zt=np.array([[c if c>=0 else max(t[:,2]) for c in t[:,2]] for t in zp])
V=np.vstack([V,g['v']]);F=np.vstack([faces[keepf],g['f']+NM,zf]);UVV=np.vstack([uv,g['uvn']]);UVF=np.vstack([uvf[keepf],g['t']+len(uv),zt+len(uv)]);Y0=np.r_[Y0,g['v'][:,1]-B['off'][1]]
n=np.zeros_like(V);pn=np.cross(V[F][:,1]-V[F][:,0],V[F][:,2]-V[F][:,0])
for k in range(3): np.add.at(n,F[:,k],pn)
n/=np.linalg.norm(n,axis=1)[:,None]+1e-12
if not os.path.exists('ao.npy') or len(np.load('ao.npy'))!=len(V):
    s_=scene(V,F);rng=np.random.default_rng(3);ao=np.zeros(len(V))
    for _ in range(96):
        d=rng.normal(size=V.shape);d/=np.linalg.norm(d,axis=1)[:,None];d=n+d*.999;d/=np.linalg.norm(d,axis=1)[:,None]+1e-9;r=s_.run((V+n*.04).astype(np.float32),d.astype(np.float32),query='DISTANCE');ao+=np.where(r<14,np.clip(r/14,0,1)**.7,1)
    np.save('ao.npy',ao/96)
ao=np.load('ao.npy');pit=st(8,10.5,abs(V[:,0]))*st(108,120,Y0)*st(146,140,Y0);ao=ao*(1-pit)+np.maximum(ao,.35+.65*ao)*pit   # the arm moves, so its bind-pose shade is only half kept
ends=np.zeros(len(V),bool);ends[NM:]=g['kind']<2;ao=np.where(ends,.3+.7*ao,ao)
# weights: dense, head and neck joints ride on the chest, top four kept
WD=np.zeros((NM,127));np.add.at(WD,(np.arange(NM)[:,None],si),W8);WD=np.vstack([WD,g['w']]);ARMV=np.r_[ARMV,g['kind']<2];hd=list(range(110,127));WD[:,SEAT]+=WD[:,hd].sum(1);WD[:,hd]=0
t=st(141.5,146.5,Y0-.5*np.maximum(0,abs(V[:,0])-5.5));t[ARMV&(Y0<140)]=0;WD*=(1-t)[:,None];WD[:,SEAT]+=t
js=np.argsort(-WD,1)[:,:4];ws=np.take_along_axis(WD,js,1);ws/=ws.sum(1)[:,None];wq=np.round(ws*255).astype(int);wq[:,0]+=255-wq.sum(1)
keep=np.nonzero(Y0[F].max(1)<147.6)[0];key=F[keep].astype(np.int64)*200000+UVF[keep];u,inv=np.unique(key.ravel(),return_inverse=True);vi,ui=(u//200000).astype(int),(u%200000).astype(int);ix=inv.reshape(-1,3).astype(np.uint32);print('body verts',len(u),'faces',len(ix))
C=np.array([0,90,0.]);QP=1/230;q=lambda x:np.clip(np.round((x-C)/QP),-32767,32767).astype(np.int16)
rec=np.zeros(len(u),np.dtype([('p','<i2',3),('s','<i2'),('n','i1',4),('uv','<u2',2),('j','u1',4),('w','u1',4)]));rec['p']=q(V[vi]);rec['n'][:,:3]=np.round(n[vi]*127);rec['n'][:,3]=np.round(ao[vi]*127);rec['uv']=np.round(np.stack([UVV[ui][:,0],1-UVV[ui][:,1]],1).clip(0,1)*65535);rec['j']=js[vi];rec['w']=wq[vi]
bufs=[];man={}
def put(k,a): a=np.ascontiguousarray(a);o=sum(map(len,bufs));b=a.tobytes();man[k]=[o,int(a.size)];bufs.append(b+bytes(-len(b)%4))
put('verts',rec.view(np.uint8));put('index',ix)
# corrections Meta's rig applies to the resting shape in each pose, relative to the bind pose
WM_=WD[:NM];A0=np.einsum('vj,jab->vab',WM_,fkm(M0)[0])
rc=lambda m:corr((PT@m).reshape(-1,7)).astype(float)
if not os.path.exists('corr.npz'):
    c0=rc(M0);np.savez('corr.npz',**{k:(np.einsum('vab,vb->va',A0,rc(m)-c0)@Rb)/sc for k,m in O.items()})
CR=np.load('corr.npz');poses={}
from scipy.spatial import cKDTree                          # near the seam the graft takes the correction of the skin it meets
used=np.unique(faces[keepf]);dq,iq=cKDTree(VM[used]).query(g['v'],k=4);iq=used[iq];wq_=1/(dq+.05)**2;wq_/=wq_.sum(1)[:,None];wq_*=st(-6,-.6,g['u'])[:,None]
PN=[p for i,p in enumerate(P) if any(abs(m[i]-M0[i])>1e-6 for m in O.values())]
extra=['l_uparm_twist','r_uparm_twist','spine_twist0','spine_twist1','spine_lean0','spine_lean1','spine_bend0','spine_bend1','l_foot_bend','r_foot_bend','root_rx','root_ry','root_rz'];PN+=[p for p in extra if p not in PN]
for k,m in O.items():
    c=CR[k];c=np.vstack([c,(c[iq]*wq_[:,:,None]).sum(1)])*(1-t)[:,None]*np.where(Y0<147,1,0)[:,None];g=np.nonzero(np.linalg.norm(c[vi],axis=1)>.03)[0];print(k,'correction max',np.linalg.norm(c[vi],axis=1).max().round(2),'cm over',len(g));put('ci '+k,g.astype(np.uint16) if len(u)<65536 else g.astype(np.uint32));put('cd '+k,np.round(c[vi][g]*4000).clip(-32767,32767).astype(np.int16))
    poses[k]=[round(float(m[AI[p]]-M0[AI[p]]),4) for p in PN]
cols=PT[:,[AI[p] for p in PN]];r_,c_=np.nonzero(abs(cols)>1e-9)
sole=[]
for s in(-1,1):
    for a,b_ in((-9,3),(3,10.5),(10.5,17.5),(17.5,30)):
        k=np.nonzero((np.arange(len(V))>=NM)&(V[:,1]<V[:,1].min()+3.5)&(V[:,0]*s>0)&(V[:,2]>a)&(V[:,2]<b_))[0];
        if len(k): i=k[V[k,1].argmin()];sole.append([V[i].round(3).tolist(),int(js[i,0])])
D,tt=delta(O['Sit']);X=np.einsum('vj,vjab,vb->va',ws,D[js],V)+np.einsum('vj,vja->va',ws,tt[js]);bt=(Y0>80)&(Y0<102)&~ARMV&(V[:,2]<0);seaty=np.percentile(X[bt,1],4);fl=min((D[j]@np.array(p)+tt[j])[1] for p,j in sole);hz=X[bt][:,2];print('sole',sole,'seat height',seaty-fl,hz.min(),hz.max())
O_['body']=dict(arrays=man,count=len(u),center=C.tolist(),qp=QP,floor=float(V[:,1].min()),seat=SEAT,parents=[int(p) for p in par],pre=[[round(float(v),7) for v in r] for r in R['joint_prerotations']],offsets=(JO+(PT@M0).reshape(-1,7)[:,:3]).round(5).tolist(),eul=(PT@M0).reshape(-1,7)[:,3:6].round(6).tolist(),scale=(2.**(PT@M0).reshape(-1,7)[:,6]).round(7).tolist(),params=PN,rows=r_.tolist(),cols=c_.tolist(),vals=cols[r_,c_].round(6).tolist(),poses=poses,Rb=Rb.tolist(),sc=sc,tr=np.array(tr).tolist(),sole=sole,joints=Jp.round(3).tolist(),seatHeight=float(seaty-fl))
json.dump(O_,open('../../web/data/mara.json','w'),separators=(',',':'));open('../../web/data/body.bin','wb').write(b'MARA body v1'.ljust(16,b'\n')+b''.join(bufs))
np.savez('fkcheck.npz',**{k:np.concatenate([delta(m)[0].reshape(127,9),delta(m)[1]],1) for k,m in O.items()})
json.dump({k:np.concatenate([delta(m)[0].reshape(127,9),delta(m)[1]],1).round(5).tolist() for k,m in O.items()},open('fkcheck.json','w'))
for a,b_,w_,q_ in(('body_skin_g.png','bskin.jpg',4096,86),('body_bump_g.png','bdetail.jpg',2048,84)): im=cv2.imread(a);im is not None and cv2.imwrite('../../web/data/'+b_,cv2.resize(im,(w_,w_),interpolation=cv2.INTER_AREA) if w_<4096 else im,[1,q_]);print(b_,os.path.getsize('../../web/data/'+b_)//1024,'KB')
print('body.bin',os.path.getsize('../../web/data/body.bin')//1024,'KB')
