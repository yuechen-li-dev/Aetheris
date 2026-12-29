import sys;sys.path.insert(0,'../');sys.path.insert(0,'../')
from mhr import *
from ov import scene
import cv2,time
from scipy.optimize import least_squares
from scipy.spatial import cKDTree
from scipy.spatial.transform import Rotation as Ro
O=np.load('obs.npz');NV=10;C0=np.array([0,85.,0]);PS=1/550
IDS=list(range(20))+list(range(40,45));SHP=shapes[IDS].astype(np.float32);PT=R['parameter_transform'].astype(float)
SY=['upleg_twist','upleg_ry','upleg_rz','knee_bend','lowleg_twist','foot_bend','foot_lean0'];AR=['clavicle_ry','clavicle_rz','uparm_twist','uparm_ry','uparm_rz','elbow_bend','lowarm_twist','wrist_ry','wrist_rz'];HD=['index1_rz','middle1_rz','ring1_rz','pinky1_rz'];TH=['thumb0_ry','thumb0_rz','thumb1_ry','thumb1_rz'];CE=['spine_bend0','spine_bend1','neck_bend','head_bend','root_rx']
SC=['scale_spine_length','scale_neck_length','scale_shoulder_width','scale_uparms','scale_lowarms','scale_hip_width','scale_hip_height','scale_hip_depth','scale_uplegs','scale_lowlegs','scale_ankle_height','scale_foot_length']
nI,nS,nA,nC,nZ=len(IDS),len(SY),len(AR)+1+len(TH),len(CE),len(SC);NB=nI+nS+2*nA+nC+nZ;AI={n:i for i,n in enumerate(P)}
par=R['joint_parents'];JO=R['joint_offsets'].astype(float);PQ=Ro.from_quat(R['joint_prerotations']);PQm=PQ.as_matrix();IB=R['inverse_bind_pose'].astype(float);IBm=Ro.from_quat(IB[:,3:7]).as_matrix()
def fk(x,t):
    m=np.zeros(321);k=nI
    for i,n in enumerate(SY): m[AI['l_'+n]]=m[AI['r_'+n]]=x[k+i]
    k+=nS+(nA if t else 0)
    for i,n in enumerate(AR): m[AI['l_'+n]]=m[AI['r_'+n]]=x[k+i]
    for n in HD: m[AI['l_'+n]]=m[AI['r_'+n]]=x[k+len(AR)]
    for i,n in enumerate(TH): m[AI['l_'+n]]=m[AI['r_'+n]]=x[k+len(AR)+1+i]
    k=nI+nS+2*nA
    for i,n in enumerate(CE): m[AI[n]]=x[k+i]
    for i,n in enumerate(SC): m[AI[n]]=x[k+nC+i]
    return fkm(m)
def fkm(m):
    jp=(PT@m).reshape(-1,7);e=jp[:,3:6];c,s=np.cos(e),np.sin(e);cx,cy,cz=c.T;sx,sy,sz=s.T
    Rl=np.stack([cy*cz,sx*sy*cz-cx*sz,cx*sy*cz+sx*sz,cy*sz,sx*sy*sz+cx*cz,cx*sy*sz-sx*cz,-sy,sx*cy,cx*cy],1).reshape(-1,3,3);Rl=PQm@Rl;t=jp[:,:3]+JO;s_=2.**jp[:,6]
    M=np.zeros((127,3,3));T=np.zeros((127,3));S=np.ones(127)
    for i,p in enumerate(par):
        if p<0: M[i],T[i],S[i]=Rl[i],t[i],s_[i]
        else: M[i]=M[p]@Rl[i];T[i]=T[p]+S[p]*(M[p]@t[i]);S[i]=S[p]*s_[i]
    # full 3x4 per joint, from rest to posed
    A=(M*S[:,None,None])@(IBm*IB[:,7,None,None]);b=T+np.einsum('nij,nj->ni',M*S[:,None,None],IB[:,:3]);return A,b,T
W8=sw*(sw>1e-5)
def rest(x,k=slice(None)): return base[k].astype(float)+np.tensordot(x[:nI],SHP[:,k].astype(float),1)
def skin(v,A,b,k=slice(None)):
    i=si[k];w=W8[k];return np.einsum('vj,vjab,vb->va',w,A[i],v)+np.einsum('vj,vja->va',w,b[i])
def camB(p,X):   # yaw, tilt, roll, cx, cy, log px/cm
    r=Ro.from_euler('YXZ',[-p[0],p[1],p[2]]).as_matrix();q=(X-C0)@r.T;w=1/(1-q[:,2]*PS);s=np.exp(p[5]);return np.stack([p[3]+s*q[:,0]*w,p[4]-s*q[:,1]*w],1)
def raysB(p,uv):
    r=Ro.from_euler('YXZ',[-p[0],p[1],p[2]]).as_matrix();s=np.exp(p[5]);d=1/PS;t=np.stack([(uv[:,0]-p[3])/s,-(uv[:,1]-p[4])/s,np.zeros(len(uv))],1);o=np.array([0,0,d]);dr=t-o;dr/=np.linalg.norm(dr,axis=1)[:,None];return np.tile(o@r+C0,(len(uv),1)),dr@r
UV=None
def outline(V,p,st=3,F=faces):
    global UV
    if UV is None or UV[0]!=st: u,w=np.meshgrid(np.arange(0,1024,st),np.arange(0,1536,st));UV=(st,np.stack([u.ravel(),w.ravel()],1).astype(float),u.shape)
    o,d=raysB(p,UV[1]);h=scene(V,F).run(o.astype(np.float32),d.astype(np.float32),query='INTERSECT').reshape(UV[2]);m=(h>=0).astype(np.uint8);T=[]
    for c in cv2.findContours(m,cv2.RETR_CCOMP,cv2.CHAIN_APPROX_NONE)[0]:
        if len(c)<40: continue
        c=c[:,0];T.append(h[c[:,1],c[:,0]])
    return np.concatenate(T),m,h
CT=[]
for i in range(1,NV+1):
    m=O[f'm{i}'].copy();im=cv2.imread(f'b{i}.jpg').astype(int);m[1420:]&=((im[...,2]-im[...,0])>14)[1420:];m=cv2.morphologyEx(m,cv2.MORPH_CLOSE,np.ones((7,7)));m=cv2.morphologyEx(m,cv2.MORPH_OPEN,np.ones((3,3)));C,N=[],[]
    sm=cv2.GaussianBlur(m.astype(np.float32),(0,0),2.5);gx,gy=cv2.Sobel(sm,5,1,0),cv2.Sobel(sm,5,0,1)
    for c in cv2.findContours(m,cv2.RETR_CCOMP,cv2.CHAIN_APPROX_NONE)[0]:
        if len(c)<60: continue
        c=c[:,0];n=np.stack([gx[c[:,1],c[:,0]],gy[c[:,1],c[:,0]]],1);n/=np.linalg.norm(n,axis=1)[:,None]+1e-9;C.append(c.astype(float));N.append(n)
    C,N=np.concatenate(C),np.concatenate(N);CT.append((C,N,m,cKDTree(C)))
TP=[0,3];KP={11:75,12:39,13:76,14:40,15:78,16:42,23:2,24:18,25:3,26:19,27:4,28:20}
dom=si[np.arange(len(si)),sw.argmax(1)];HEAD=np.isin(dom,list(range(111,127)));ARMV=np.isin(dom,list(range(39,74))+list(range(75,110)));FNA=~ARMV[faces].any(1);FI=np.nonzero(FNA)[0]
def proj_n(p,V,T):
    a=V[faces[T]];n=np.cross(a[:,1]-a[:,0],a[:,2]-a[:,0]);r=Ro.from_euler('YXZ',[-p[0],p[1],p[2]]).as_matrix();q=n@r.T;q=np.stack([q[:,0],-q[:,1]],1);return q/(np.linalg.norm(q,axis=1)[:,None]+1e-9)
def match(V,p,i,mx,ang=.6):
    if i in TP: T,m,h=outline(V,p,3,faces[FNA]);T=T[T>=0];T=FI[T]
    else: T,m,h=outline(V,p);T=T[T>=0]
    T=np.unique(T);T=T[~HEAD[faces[T]].any(1)];q=camB(p,V[faces[T]].mean(1));C,N,_,tr=CT[i];pn=-proj_n(p,V,T)
    d,j=tr.query(q,k=12,distance_upper_bound=mx);ok=np.isfinite(d);jj=np.where(ok,j,0);al=(N[jj]*pn[:,None]).sum(2);sc=np.where(ok&(al>ang),d,1e9);b=sc.argmin(1);k=sc[np.arange(len(T)),b]<1e8;J_=jj[np.arange(len(T)),b][k];return T[k],C[J_],N[J_]
f1=np.load('../fit1.npz');HV=np.concatenate([faces[f1['TI'][1]],faces[np.load('../side-90.npy')[480,287]],faces[np.load('../side90.npy')[480,618]],faces[f1['TI'][152]]])
def headp(x,K): return skin(rest(x,HV),K[0],K[1],HV).reshape(4,3,3).mean(1)
if __name__=='__main__':
    x=np.zeros(NB);cams=np.zeros((NV,6));yaw=[90,-140,140,-90,-35,35,0,-90,180,90]
    # photo 1 shows her left side (faces image left) etc.
    for i in range(NV): cams[i]=[np.radians(yaw[i]),0,0,512,760,np.log(8.7)]
    reg=np.r_[np.full(nI,1.5),np.full(nS,2.),np.full(nA,1.2),np.full(nA,.7),np.array([5.,5.,1.5,1.5,.5]),np.full(nZ,3.)];kw0=30.
    # first: joints only
    vk=np.array(list(KP));jk=np.array([KP[a] for a in vk])
    def rk(z,wk):
        x=z[:NB];cs=z[NB:].reshape(NV,6);o=[]
        J2=[fk(x,t)[2][jk] for t in(0,1)]
        for i in range(NV): p=O[f'p{i+1}'][vk];w=np.clip(p[:,2],.05,1);w=w*(1 if i not in TP else np.r_[np.full(6,.15),np.ones(6)]);o.append(((camB(cs[i],J2[i in TP])-p[:,:2])*w[:,None]/wk).ravel())
        KK=[fk(x,t) for t in(0,1)];HP=[headp(x,K) for K in KK]
        for i in range(NV):
            q=camB(cs[i],HP[i in TP]);p=O[f'p{i+1}'];ob=np.array([p[0,:2],p[7,:2],p[8,:2]]);ww=np.array([1.,1.,1.])
            if f'f{i+1}' in O and i in(4,5,6): fl=O[f'f{i+1}'];o.append((q[[0,3]]-fl[[1,152]]).ravel()/6)
            if i in(8,1,2): ww[0]=.25
            if i in(0,3,7,9): ww[:]=2.5
            o.append(((q[:3]-ob)*ww[:,None]).ravel()/wk*1.5)
        Jt=KK[1][2];o.append(np.concatenate([(Jt[[76,78,88]]-Jt[75])[:,1:].ravel()/1.5,(Jt[[40,42,52]]-Jt[39])[:,1:].ravel()/1.5]))
        return np.concatenate(o+[x*reg,(cs[:,1:3]*90).ravel(),((cs[:,1]-cs[:,1].mean())*90),(cs[:,5]-cs[:,5].mean())*30,((cs[:,0]-np.radians(yaw))*3)])
    z=np.r_[x,cams.ravel()];t0=time.time();x0=z.copy();
    k=nI+nS+nA+AR.index('uparm_rz')
    r=least_squares(rk,z,args=(12.,),loss='soft_l1',max_nfev=25);z=r.x;print('joints only: cost',r.cost.round(1),round(time.time()-t0),'s','yaw',np.degrees(z[NB:].reshape(NV,6)[:,0]).round())
    np.save('z0.npy',z)
    for it,mx in enumerate([90,70,50,40,32,26,22,18]):
        x,cs=z[:NB],z[NB:].reshape(NV,6);Vs=[skin(rest(x),*fk(x,t)[:2]) for t in(0,1)];L=[match(Vs[i in TP],cs[i],i,mx) for i in range(NV)]
        rng=np.random.default_rng(it);LL=[]
        for T,c,n in L: q=rng.permutation(len(T))[:420];LL.append((T[q],c[q],n[q]))
        ids=np.unique(np.concatenate([faces[T].ravel() for T,_,_ in LL]));lk=np.zeros(len(base),int);lk[ids]=np.arange(len(ids));FF=[lk[faces[T]] for T,_,_ in LL];wk=[20,25,30,40,50,60,70,80,90,100][it]
        def rs(z):
            x=z[:NB];cs=z[NB:].reshape(NV,6);v=rest(x,ids);K=[fk(x,t) for t in(0,1)];V=[skin(v,A,b,ids) for A,b,_ in K];o=[rk(z,wk)]
            for i in range(NV): T,c,n=LL[i];q=camB(cs[i],V[i in TP][FF[i]].mean(1));o.append(((q-c)*n).sum(1)/5)
            return np.concatenate(o)
        lam=1e-2
        for gn in range(3):
            f=rs(z);w=1/np.sqrt(1+f*f);w=np.sqrt(w);Jc=np.empty((len(f),len(z)));h=1e-4
            for q in range(len(z)):
                zz=z.copy();hh=h*(100 if q>=NB and (q-NB)%6 in(3,4) else 1);zz[q]+=hh;Jc[:,q]=(rs(zz)-f)/hh
            Jw=Jc*w[:,None];Hm=Jw.T@Jw;gr=Jw.T@(f*w);c0=(2*(np.sqrt(1+f*f)-1)).sum()
            for _ in range(8):
                dz=-np.linalg.solve(Hm+lam*np.diag(np.diag(Hm)+1e-9),gr);fn=rs(z+dz);c1=(2*(np.sqrt(1+fn*fn)-1)).sum()
                if c1<c0: z=z+dz;lam=max(lam/5,1e-6);break
                lam*=6
        print('   cost',round(c0),'->',round(min(c0,c1)))
        x,cs=z[:NB],z[NB:].reshape(NV,6);Vs=[skin(rest(x),*fk(x,t)[:2]) for t in(0,1)];e=[]
        for i in range(NV): m=outline(Vs[i in TP],cs[i])[1];g=cv2.resize(CT[i][2],(m.shape[1],m.shape[0]),interpolation=0);yy=int(260/3);e.append((m[yy:]&g[yy:]).sum()/(m[yy:]|g[yy:]).sum())
        print(it,'overlap per photo',np.round(e,3),round(time.time()-t0),'s',flush=True);np.savez('fitb.npz',z=z)
