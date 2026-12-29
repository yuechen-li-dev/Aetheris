import re,sys
from ov import *
from scipy.optimize import least_squares
from scipy.interpolate import RBFInterpolator
from scipy.spatial import cKDTree
A0='external/mhr/assets0/lod0.npz';L=np.load(A0,allow_pickle=False);base=L['base_shape'].astype(float);SH=L['shape_vectors'];F=L['faces']
E=re.findall(r'^\s+"(\w+)",',open('external/mhr/repo/mhr/face_expression.py').read(),re.M)[:72]
z=np.load('fit1.npz');TI,BC,ok=z['TI'],z['BC'],z['ok'];LM=np.load('lm.npz')
sL,sR=np.load('side-90.npy'),np.load('side90.npy')
v1=z['v']
def pick(tri,y,uv):
    p=np.array([0,np.radians(y),0,450,450,np.log(36),1e-6]);return tri[uv[1],uv[0]]
man=[] # tri, bary, view, px, weight
def add(t,view,px,w=1.): man.append((t,view,np.array(px,float),w))
for uv,obs in {(318,384):{3:(690,428),0:(880,472)},(315,545):{3:(640,636),0:(818,676)},(366,455):{3:(736,500),0:(890,525)},(287,480):{3:(618,560)}}.items():
    for vw,px in obs.items(): add(sL[uv[1],uv[0]],vw,px)
for uv,obs in {(580,384):{4:(378,452),0:(228,472),1:(262,455),2:(262,455)},(590,545):{4:(435,660),0:(290,673),1:(322,656),2:(320,658)},(543,455):{4:(326,520),0:(209,525),1:(228,500),2:(226,500)},(618,480):{4:(455,575),1:(330,598),2:(328,600)}}.items():
    for vw,px in obs.items(): add(sR[uv[1],uv[0]],vw,px)
man=[m for m in man if m[0]>=0];print('manual',len(man))
MT=np.array([m[0] for m in man]);MV=np.array([m[1] for m in man]);MP=np.array([m[2] for m in man])
# reference outlines
ref=[]
for i in range(5):
    im=cv2.GaussianBlur(cv2.imread(f'ref/{i+1}.jpg'),(5,5),0).astype(int);b,g,r=im[...,0],im[...,1],im[...,2];lum=im.mean(2)
    m=((r-b>14)|(lum<72)).astype(np.uint8);m=cv2.morphologyEx(m,cv2.MORPH_OPEN,np.ones((5,5)));m=cv2.morphologyEx(m,cv2.MORPH_CLOSE,np.ones((15,15)))
    cs=max(cv2.findContours(m,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_NONE)[0],key=len)[:,0].astype(float);k=(cs[:,0]>4)&(cs[:,0]<1117)&(cs[:,1]<1397);cs=cs[k][::2]
    n=np.zeros_like(cs);a=np.roll(cs,-6,0)-np.roll(cs,6,0);n=np.stack([a[:,1],-a[:,0]],1);n/=np.linalg.norm(n,axis=1)[:,None]+1e-9
    # inward normal points to mask
    q=(cs+8*n).round().astype(int);q[:,0]=q[:,0].clip(0,1121);q[:,1]=q[:,1].clip(0,1401);fl=m[q[:,1],q[:,0]]==0;n[fl]*=-1
    q=(cs+14*n).round().astype(int);q[:,0]=q[:,0].clip(0,1121);q[:,1]=q[:,1].clip(0,1401);hair=lum[q[:,1],q[:,0]]<75
    ref.append((cs,n,hair,m))
def tn(V,T):
    n=np.cross(V[F[T]][:,1]-V[F[T]][:,0],V[F[T]][:,2]-V[F[T]][:,0]);return n/(np.linalg.norm(n,axis=1)[:,None]+1e-12)
HAIR=.8
def links(V,cs,maxpx):
    out=[]
    for i in range(5):
        st=3;_,h,r=shade(V,F,cs[i],st);h=h.astype(np.uint8);r=r.reshape(h.shape)
        cc=max(cv2.findContours(h,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_NONE)[0],key=len)[:,0];cc=cc[(cc[:,0]>1)&(cc[:,0]<h.shape[1]-2)&(cc[:,1]<h.shape[0]-3)][::3]
        T=r[cc[:,1],cc[:,0]];k=T>=0;cc,T=cc[k],T[k];c3=V[F[T]].mean(1);k=c3[:,1]>Ylow;T=T[k];p=cam(cs[i],V[F[T]].mean(1))
        c,n,hr,_=ref[i];tgt=c+n*(hr*HAIR*np.exp(cs[i][5]))[:,None]
        a=np.roll(p,-3,0)-np.roll(p,3,0);pn=np.stack([a[:,1],-a[:,0]],1);pn/=np.linalg.norm(pn,axis=1)[:,None]+1e-9
        d,j=cKDTree(tgt).query(p);good=(d<maxpx)&(abs((pn*n[j]).sum(1))>.7)
        out.append((T[good],tgt[j[good]],n[j[good]]))
    return out
ids=[0]+list(range(20,40));ex=[E.index(n)+45 for n in E if n.startswith(('browLow','lipPress','lidTight','upperLidR','jawDrop','chinRaiser','outerBrow'))];cols=ids+ex;A=len(ids)
lowb=np.clip((150-base[:,1])/11,0,1);lowb=lowb*lowb*(3-2*lowb);nk=np.zeros_like(base);nk[:,1]=-lowb
B=np.concatenate([SH[cols].astype(float),nk[None]])
def make(k): return base+np.tensordot(k,B,1)
k=np.zeros(len(cols)+1);k[-1]=2.5;cs=z['cams'].copy();cs[1][1]=np.radians(38);cs[2][1]=np.radians(44);cs[3][1]=np.radians(-80);cs[4][1]=np.radians(78)
P2=[LM[str(i+1)][:468,:2] for i in range(5)]
Ylow=142
nt=F[TI];mt=F[MT]
for it in range(9):
    V=make(k);N=tn(V,TI);cl=links(V,cs,[120,90,70,50,40,35,30,30,30][it]) if it else [(np.zeros(0,int),np.zeros((0,2)),np.zeros((0,2)))]*5
    vis=[ok*np.clip((Ro.from_rotvec(cs[i][:3]).apply(N)[:,2]-(.15 if i<3 else .45))/.3,0,1)*(1 if i<3 else .5) for i in range(5)]
    g=lambda t,w:((base[F[t]]*w[...,None]).sum(1),np.stack([(b[F[t]]*w[...,None]).sum(1) for b in B]))
    b1,D1=g(TI,BC);b2,D2=g(MT,np.full((len(MT),3),1/3));cg=[g(c[0],np.full((len(c[0]),3),1/3)) if len(c[0]) else None for c in cl]
    def res(x):
        c=x[:35].reshape(5,7);q=x[35:];X=b1+np.tensordot(q,D1,1);Y=b2+np.tensordot(q,D2,1);o=[]
        for i in range(5):
            o.append(((cam(c[i],X)-P2[i])*vis[i][:,None]/6).ravel());m=MV==i;o.append(((cam(c[i],Y[m])-MP[m])/6*2.5).ravel())
            if cg[i]: C=cg[i][0]+np.tensordot(q,cg[i][1],1);o.append(((cam(c[i],C)-cl[i][1])*cl[i][2]).sum(1)/6*1.2)
        return np.concatenate(o+[q[:1]*2,q[1:A]*1.0,q[A:-1]*6,(c[:,6]-1/150)*3000,c[:,2]*3])
    r=least_squares(res,np.r_[cs.ravel(),k],loss='soft_l1',max_nfev=25);cs=r.x[:35].reshape(5,7);k=r.x[35:]
    print(it,round(r.cost),'yaw',np.degrees(cs[:,1]).round(1),'neck',k[-1].round(2),flush=True)
V=make(k);np.savez('fit2.npz',v=V,cams=cs,k=k)
# free-form: triangulated point moves, spread smoothly
Ylow=139
for it in range(6):
    N=tn(V,TI);cl=links(V,cs,30);Ps,Ds,Ws=[],[],[]
    def solve(Xs,obs,lam): # each point: list of (view, jac rows, residual, w)
        pass
    X=(V[nt]*BC[...,None]).sum(1);H=np.zeros((468,3,3));G=np.zeros((468,3))
    def jac(c,X):
        e=1e-3;f0=cam(c,X);return f0,np.stack([(cam(c,X+e*np.eye(3)[a])-f0)/e for a in range(3)],2)
    for i in range(5):
        w=ok*np.clip((Ro.from_rotvec(cs[i][:3]).apply(N)[:,2]-(.2 if i<3 else .5))/.3,0,1)*(1 if i<3 else .5)
        f0,Jc=jac(cs[i],X);e=P2[i]-f0;en=np.linalg.norm(e,axis=1);w=w/(1+(en/14)**2);H+=np.einsum('n,nij,nik->njk',w,Jc,Jc);G+=np.einsum('n,nij,ni->nj',w,Jc,e)
    d=np.linalg.solve(H+np.eye(3)*350,G[...,None])[...,0];Ps.append(X[ok]);Ds.append(d[ok]);Ws.append(np.full(ok.sum(),.6))
    Y=V[mt].mean(1);H=np.zeros((len(Y),3,3));G=np.zeros((len(Y),3))
    for i in range(5):
        m=MV==i
        if m.any(): f0,Jc=jac(cs[i],Y[m]);H[m]+=np.einsum('nij,nik->njk',Jc,Jc);G[m]+=np.einsum('nij,ni->nj',Jc,MP[m]-f0)
    u,inv=np.unique(MT,return_inverse=True);HH=np.zeros((len(u),3,3));GG=np.zeros((len(u),3));np.add.at(HH,inv,H);np.add.at(GG,inv,G)
    Ps.append(V[F[u]].mean(1));Ds.append(np.linalg.solve(HH+np.eye(3)*200,GG[...,None])[...,0]);Ws.append(np.full(len(u),.2))
    for i in range(5):
        T,t,n=cl[i];C=V[F[T]].mean(1);f0,Jc=jac(cs[i],C);e=((t-f0)*n).sum(1);j=np.einsum('nij,ni->nj',Jc,n);Ps.append(C);Ds.append(j*(e/((j**2).sum(1)+300))[:,None]);Ws.append(np.full(len(C),1.2))
    yb=V[(V[:,1]<134)][::150];Ps.append(yb);Ds.append(np.zeros_like(yb));Ws.append(np.full(len(yb),.1))
    P=np.concatenate(Ps);D=np.concatenate(Ds);Wt=np.concatenate(Ws)
    _,q=np.unique((P/.25).round(),axis=0,return_index=True);P,D,Wt=P[q],D[q],Wt[q]
    rbf=RBFInterpolator(P,D*.8,kernel='linear',smoothing=Wt*4,degree=0);k_=V[:,1]>125;V[k_]+=rbf(V[k_])*np.clip((V[k_,1]-125)/8,0,1)[:,None]
    es=[np.median(np.linalg.norm(cam(cs[i],(V[nt]*BC[...,None]).sum(1))-P2[i],axis=1)[ok&(Ro.from_rotvec(cs[i][:3]).apply(N)[:,2]>.5)]).round(1) for i in range(5)];print('ff',it,len(P),'median px',es,flush=True)
np.savez('fit3.npz',v=V,cams=cs,k=k)
