from ov import *
import re,json,scipy.sparse as sp
from scipy.sparse.csgraph import connected_components as CC
from scipy.spatial import cKDTree
from scipy.optimize import least_squares
L=np.load('external/mhr/assets0/lod0.npz');SH=L['shape_vectors'];E=re.findall(r'^\s+"(\w+)",',open('external/mhr/repo/mhr/face_expression.py').read(),re.M)[:72];uv0,uf=L['texcoords'],L['texcoord_faces']
z=dict(np.load('l_head2.npz'));V=z['v'];F=z['f'];uv=z['uv'];S0=dict(np.load('l_scene.npz'))
def D(**k):
    o=np.zeros_like(V)
    for n,a in k.items():
        h=[i for i,e in enumerate(E) if e==n or e.startswith(n+'_')];assert h,n
        for i in h:o+=a*SH[45+i]
    return o
okuv=uv[uf][:,:,0].max(1)<1.001;keep=(~z['cap'])&(V[F][:,:,1].min(1)>120)&okuv
# ---- mouth: drop MHR's flat sheet
jd=D(jawDrop=1.);t0=V[F];t1=(V+jd)[F];el=lambda t:np.linalg.norm(t-np.roll(t,1,1),axis=2).max(1)
c=t0.mean(1);seed=(el(t1)>1.0)&(el(t1)>3*el(t0))&(abs(c[:,0])<3.5)&(c[:,1]>150)&(c[:,1]<159);vs=np.zeros(len(V),bool);vs[F[seed]]=True;mc=vs[F].all(1);print('mouth sheet',seed.sum(),mc.sum(),V[F[mc]].reshape(-1,3).min(0).round(2),V[F[mc]].reshape(-1,3).max(0).round(2))
keep&=~mc
def loop(fc): # ordered boundary of a patch
    e={}
    for a in F[fc]:
        for i in range(3):
            p,q=int(a[i]),int(a[(i+1)%3])
            if (q,p) in e: del e[(q,p)]
            else: e[(p,q)]=1
    nx=dict(e.keys());s=next(iter(nx));o=[s];
    while nx[o[-1]]!=s and len(o)<2000:o.append(nx[o[-1]])
    return np.array(o),len(nx)
rim,nr=loop(np.nonzero(mc)[0]);print('rim',len(rim),nr)
# ---- fit the ICT mouth by matching lips, nose base and chin
I=np.load('ict.npz');iv,ifc,ij=I['v'],I['f'],I['j'];lm68=json.load(open('external/ict/FaceXModel/vertex_indices.json'))['idx_to_landmark_verts']
f1=np.load('fit1.npz');TI,BC=f1['TI'],f1['BC'];mp=lambda i:(V[F[TI[i]]]*BC[i][:,None]).sum(0)
pairs=[(48,61,3),(54,291,3),(51,0,2),(57,17,2),(62,13,4),(66,14,4),(8,152,1),(33,2,1.5),(30,1,.5),(36,33,.6),(45,263,.6),(39,133,.6),(42,362,.6)]
A=np.array([iv[lm68[a]] for a,_,_ in pairs]);B=np.array([mp(b) for _,b,_ in pairs]);w=np.array([x[2] for x in pairs])[:,None]
T=lambda q,x:Ro.from_euler('x',q[0]).apply(x)*np.exp(q[1])+q[2:5]
q=least_squares(lambda q:((T(q,A)-B)*w).ravel(),[0,0,0,160,3]).x;print('fit pitch',np.degrees(q[0]).round(1),'scale',np.exp(q[1]).round(3),'residuals',np.linalg.norm(T(q,A)-B,axis=1).round(2))
M=(ifc>=14062)&(ifc<21451);fm=ifc[M.all(1)];mv=T(q,iv);mj=T(q,ij)-mv
nT=TI[152];chin=V[F[nT]].mean(0);cd=jd[F[nT]].mean(0);ic=(T(q,ij)-mv)[lm68[8]];k=np.linalg.norm(cd)/np.linalg.norm(ic);print('chin moves',cd.round(2),'ICT',ic.round(2),'ratio',k.round(2))
# how far are the front teeth behind the lips?
sc=scene(V,F[~z['cap']]);tv=np.arange(17039,21451)
def tuck(off):
    P=mv[tv]+off;d=np.tile([0,0,1.],(len(P),1));r=sc.run(P.astype(np.float32),d.astype(np.float32),query='DISTANCE');return np.where(r>50,-1,r)
for off in (0,-.2,-.4): 
    d=tuck(np.array([0,0,off]));fr=mv[tv][:,2]>np.percentile(mv[tv][:,2],92);print('z',off,'poking',(d[mv[tv][:,2]>8]<0).sum(),'front gap',np.percentile(d[fr],[0,10,50]).round(2))
np.savez('rig0.npz',rim=rim,keep=keep,mv=mv,mj=mj*k,fm=fm)
Q=lambda P:np.stack([(P[...,2]-6)*110,(163-P[...,1])*90],-1).round().astype(np.int32)
ims=[]
for a in(0,1):
    im=np.zeros((900,1000,3),np.uint8);v=V+a*jd;m=(v[F][:,:,0].min(1)<.05)&(v[F][:,:,0].max(1)>.05)&(V[F][:,:,1].min(1)>150)&keep
    for t in v[F[m]]: cv2.polylines(im,[Q(t)],True,(0,220,255),1)
    y=mv+a*mj*k;m=(y[fm][:,:,0].min(1)<.35)&(y[fm][:,:,0].max(1)>.35)
    for t,i in zip(y[fm[m]],fm[m]): cv2.polylines(im,[Q(t)],True,(255,255,255) if i[0]>=17039 else (120,120,255),1)
    ims.append(im)
cv2.imwrite('cut.png',np.hstack(ims))
