from fitb import *
from scipy.interpolate import RBFInterpolator
import scipy.sparse as sp
z=np.load('fitb.npz')['z'];z[nI+nS+len(AR)+1:nI+nS+len(AR)+1+len(TH)]*=.45;x,cs=z[:NB],z[NB:].reshape(NV,6);A,b,J0=fk(x,0);VB=skin(rest(x),A,b);H=np.load('../l_head.npz')['v'].astype(float);f1=np.load('../fit1.npz');TI,BC,ok=f1['TI'],f1['BC'],f1['ok']
bary=lambda V:(V[faces[TI]]*BC[:,:,None]).sum(1);L0=bary(H);c7=np.load('../fit4.npz')['cams'];n=np.cross(H[faces[TI]][:,1]-H[faces[TI]][:,0],H[faces[TI]][:,2]-H[faces[TI]][:,0]);n/=np.linalg.norm(n,axis=1)[:,None]+1e-12
LM=np.load('../lm.npz')
from ov import cam as camh
use=ok&(np.linalg.norm(camh(c7[0],L0)-LM['1'][:468,:2],axis=1)<14);ears=np.array([faces[np.load('../side-90.npy')[480,287]],faces[np.load('../side90.npy')[480,618]]]);E0=H[ears].mean(1)
def S(q,X): return np.exp(q[0])*((X-[0,155,0])@Ro.from_euler('x',q[1]).as_matrix().T)+[0,155,0]+np.array([0,q[2],q[3]])
prof=np.nonzero((abs(H[:,0])<.25)&(H[:,2]>9)&(H[:,1]>149.5)&(H[:,1]<166))[0]
def f(q):
    o=[]
    for i in(4,5,6):
        r=Ro.from_euler('YXZ',[-cs[i][0],cs[i][1],cs[i][2]]).as_matrix();k=use&((n@r.T)[:,2]>.35);o.append((camB(cs[i],S(q,L0))-O[f'f{i+1}'][:468])[k].ravel()/8/np.sqrt(k.sum()/60))
    for i in(0,3,7,9):
        sd=1 if i in(0,9) else -1;p=camB(cs[i],S(q,H[prof]));C,N,_,tr=CT[i];d,j=tr.query(p);o.append(((p-C[j])*N[j]).sum(1)/3/np.sqrt(len(prof)/60))
        o.append((camB(cs[i],S(q,E0[[0 if sd>0 else 1]]))-O[f'p{i+1}'][[7 if sd>0 else 8],:2]).ravel()/10)
    return np.concatenate(o)
q=least_squares(f,[0,0,0,0],loss='soft_l1').x;print('head: scale',np.exp(q[0]).round(3),'pitch',np.degrees(q[1]).round(1),'shift',q[2:].round(2),'rms',np.sqrt((f(q)**2).mean()).round(2))
up=np.mean([Ro.from_euler('YXZ',[-cs[i][0],cs[i][1],cs[i][2]]).as_matrix().T@[0,1,0] for i in(0,3,7,9)],0);ab=np.arctan2(up[2],up[1]);print('body lean taken out, deg',np.degrees(ab).round(1))
qh=q.copy();sc_=np.exp(q[0]);Rb=Ro.from_euler('x',ab).as_matrix();Wb=(VB@Rb)/sc_                     # upright, in head units
bandk=(H[:,1]>146.5)&(H[:,1]<150.5)&(np.hypot(H[:,0],H[:,2])<8.5);tr_=(H-Wb)[bandk].mean(0);tr_[0]=0
S=lambda q,X: (sc_*(X-tr_))@Rb.T
Si=lambda X:(X@Rb)/sc_+tr_
W=Si(VB);JW=Si(J0);print('body in head units: height',np.ptp(np.r_[W[:,1].min(),H[:,1].max()]).round(1),'foot y',W[:,1].min().round(1),'heads tall',((H[:,1].max()-W[:,1].min())/(H[:,1].max()-H[faces[TI[152]],1].mean())).round(2))
st=lambda a,b,t:np.clip((t-a)/(b-a),0,1)**2*(3-2*np.clip((t-a)/(b-a),0,1))
rad=np.hypot(H[:,0],H[:,2]-0);armb=ARMV|(dom<34);w=st(143.5,151.5,H[:,1]-.35*np.maximum(rad-7,0))*(~armb);print('neck gap cm at y 148-150',np.linalg.norm((H-W)[(H[:,1]>148)&(H[:,1]<150)],axis=1).mean().round(2))
V=W*(1-w[:,None])+H*w[:,None]
e=np.vstack([faces[:,[0,1]],faces[:,[1,2]],faces[:,[2,0]]]);M=sp.coo_matrix((np.ones(len(e)),(e[:,0],e[:,1])),(len(H),)*2).tocsr();M=((M+M.T)>0).astype(float);M=sp.diags(1/np.asarray(M.sum(1)).ravel())@M
y_=H[:,1]-.35*np.maximum(rad-7,0);top=(y_>151.5)&~armb;free=~top&(H[:,1]>132)&~np.isin(dom,list(range(40,69))+list(range(76,105)));d=np.where(top[:,None],H-W,0.)
for _ in range(900): d[free]=(M@d)[free]*.998                      # neck and upper chest ease from the head into the body
V=W+d;w=np.where(top,1,np.clip(np.linalg.norm(d,axis=1)/np.maximum(np.linalg.norm((H-W)[top].mean(0)),.3),0,.9)*0)
# --- sculpt to the outlines (page coordinates; cameras see S(V))
lock=np.clip(w*1.5,0,1);fing=np.isin(dom,list(range(43,65))+list(range(79,101)));foot=np.isin(dom,[4,5,6,7,8,20,21,22,23,24])
use_=[1,2,4,5,6,7,8,9,0,3];r0=Ro.from_euler('x',q[1]).as_matrix()
def mt(V,i,mx,ang):
    X=S(q,V);T,C,N=match(X,cs[i],i,mx,ang);
    if i in TP: k=(X[faces[T]].mean(1)[:,1]<130)&(X[faces[T]].mean(1)[:,1]>75);T,C,N=T[k],C[k],N[k]
    k=~(fing|foot)[faces[T]].any(1);return T[k],C[k],N[k]
def err(V):
    o=[]
    for i in use_: T,C,N=mt(V,i,60,.6);e=abs(((camB(cs[i],S(q,V)[faces[T]].mean(1))-C)*N).sum(1))/np.exp(cs[i][5]);o.append([np.median(e),np.percentile(e,90)])
    return np.array(o).round(2).tolist()
print('before cm [median,p90]',err(V));Vs=V.copy()
for it in range(16):
    Ps,Ds,Ws=[],[],[]
    for i in use_:
        T,C,N=mt(V,i,[40,40,35,35,30,30,25,25,22,22,20,20,18,18,16,16][it],.6);X=S(q,V)[faces[T]].mean(1);p=camB(cs[i],X);h=1e-3;Jc=np.stack([(camB(cs[i],S(q,V[faces[T]].mean(1)+h*np.eye(3)[a]))-p)/h for a in range(3)],2);e_=((C-p)*N).sum(1);j=np.einsum('nij,ni->nj',Jc,N);Ps.append(V[faces[T]].mean(1));Ds.append(j*(e_/((j**2).sum(1)+4))[:,None]);Ws.append(np.full(len(T),1.))
    # keep left and right alike
    Pp,Dd=np.concatenate(Ps),np.concatenate(Ds);Pp=np.concatenate([Pp,Pp*[-1,1,1]]);Dd=np.concatenate([Dd,Dd*[-1,1,1]]);g=np.round(Pp/1.6);_,inv,cnt=np.unique(g,axis=0,return_inverse=True,return_counts=True);inv=inv.ravel();Pq=np.stack([np.bincount(inv,Pp[:,a])/cnt for a in range(3)],1);Dq=np.stack([np.bincount(inv,Dd[:,a])/cnt for a in range(3)],1)
    lk=np.nonzero(lock>.95)[0][::40];Pq=np.concatenate([Pq,V[lk]]);Dq=np.concatenate([Dq,0*V[lk]])
    rb=RBFInterpolator(Pq,Dq*.7,kernel='linear',smoothing=8.,degree=0,neighbors=60);k=np.nonzero(lock<1)[0];V[k]+=rb(V[k])*(1-lock[k])[:,None]
    if it%4==3:
        d=V-Vs
        for _ in range(30): d=.5*d+.5*(M@d)
        V=Vs+d
print('after ',err(V),'biggest move',np.linalg.norm(V-Vs,axis=1).max().round(1))
np.savez('bodyA.npz',V=V,J=JW,Rb=Rb,sc=sc_,tr=tr_,q=q,cs=cs,x=x,A=A,b=b,w=w,Vfit=W)
