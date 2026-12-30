"""Paint the grafted hands and feet. Both sides share one chart, in the part of the atlas the body never used."""
import numpy as np,cv2,sys
from posem import *
from graft import closest
N0=4096;st=lambda a,b,t:np.clip((t-a)/(b-a),0,1)**2*(3-2*np.clip((t-a)/(b-a),0,1));G=lambda a,s:cv2.GaussianBlur(a,(0,0),s)
g=dict(np.load('graft.npz'));gu=g['uv'].astype(float);nt=np.zeros(len(gu),bool);nt[g['t'][g['nail']].ravel()]=1;kt=np.zeros(len(gu),int);kt[g['t'].ravel()]=g['kind'][g['f'].ravel()]
new=np.zeros_like(gu);y0=2384;box={}
for kind,(x0,y_,w_) in {0:(10,y0,1330),2:(1370,y0,660)}.items():      # left side's chart; the right side uses the same pixels
    for nail in(0,1):
        k=(kt==kind)&(nt==nail);lo,hi=gu[k].min(0),gu[k].max(0);s=min(w_/(hi[0]-lo[0]),((1690 if kind==0 else 900)-(150 if kind==0 else 0))/(hi[1]-lo[1])) if not nail else (640/(hi[0]-lo[0]) if kind==0 else 640/(hi[0]-lo[0]));o=(x0,y_) if not nail else ((1370,y0+1010) if kind==0 else (1370,y0+1010+230))
        for side in(0,1): q=(kt==kind+side)&(nt==nail);new[q]=np.stack([o[0]+(gu[q,0]-lo[0])*s,o[1]+(hi[1]-gu[q,1])*s],1)
        box[kind,nail]=(new[k].min(0).round(),new[k].max(0).round(),round(s))
print(box);assert new[:,0].max()<2046 and new[:,1].max()<4092
X=g['v'];F=g['f'];n=np.zeros_like(X);pn=np.cross(X[F][:,1]-X[F][:,0],X[F][:,2]-X[F][:,0])
for a in range(3): np.add.at(n,F[:,a],pn)
n/=np.linalg.norm(n,axis=1)[:,None]+1e-12
import scipy.sparse as sp
e=np.vstack([F[:,[0,1]],F[:,[1,2]],F[:,[2,0]]]);K=sp.coo_matrix((np.ones(2*len(e)),(np.r_[e[:,0],e[:,1]],np.r_[e[:,1],e[:,0]])),(len(X),)*2).tocsr();K.data[:]=1;K=sp.diags(1/np.asarray(K.sum(1)).ravel())@K
def dome(it):
    Y=X.copy()
    for _ in range(it): Y=K@Y
    return ((X-Y)*n).sum(1)
c1,c2=dome(6),dome(40);c1/=np.percentile(abs(c1),95);c2/=np.percentile(abs(c2),95)
sk=cv2.imread('body_skin.png').astype(np.float32)/255;bp=cv2.imread('body_bump.png').astype(np.float32)/255;low=G(sk,14)
def bodycolor(P_):
    kf=faces[~g['drop']];f_,b=closest(V,kf,P_);idx=np.nonzero(~g['drop'])[0];mp={tuple(t):i for t,i in zip(kf,idx)};u=np.array([uvf[mp[tuple(t)]] for t in f_]);q=(uv[u]*b[:,:,None]).sum(1);return low[(N0-1-q[:,1]*N0).round().astype(int).clip(0,N0-1),(q[:,0]*N0).round().astype(int).clip(0,N0-1)]
L=np.isin(g['kind'],[0,2]);near=L&(g['u']>-5.5);col=np.zeros((len(X),3),np.float32);k=np.nonzero(near)[0];col[k]=(bodycolor(X[k])+bodycolor(X[k]*[-1,1,1]))/2
for kind in(0,2):
    q=near&(g['kind']==kind);rim=q&(g['u']>-1.5);m=np.median(col[rim],0);a=st(-5.5,-1.,g['u'])[:,None];z=g['kind']==kind;col[z]=col[z]*a[z]+m*(1-a[z]);print('tone at rim',kind,m.round(2))
col=col.astype(np.float32);mul=np.ones((len(X),3),np.float32);bgr=lambda b,g_,r:np.array([b,g_,r],np.float32)
conc=np.clip(-c1,0,1.6)[:,None];conv=np.clip(c2,0,1.5)[:,None];z=(~near|(g['u']<-3))[:,None];fade=st(-3,-6,g['u'])[:,None].astype(np.float32)
mul*=1-fade*conc*bgr(.17,.15,.07);mul*=1-fade*conv*bgr(.055,.05,-.005)
hand=g['kind']==0;w=lambda j:Jp[j];dor=np.cross(w(92)-w(80),w(88)-w(78));dor/=np.linalg.norm(dor);palmside=n@dor
if np.median(palmside[hand&(np.linalg.norm(X-w(88),axis=1)<1.5)&(c2>0)])<0: dor=-dor;palmside=-palmside
P1=st(.0,.65,-palmside)*hand;mul*=1+(P1[:,None]*fade)*bgr(.01,.0,.045)
CH=((92,93,94,95),(88,89,90,91),(84,85,86,87),(80,81,82,83),(97,98,99,100))
def folds(X,side):      # knuckle wrinkles on the back, flexion creases on the palm side, and how red the skin is there
    wr=np.zeros(len(X));red=np.zeros(len(X))
    for q in CH:
        red+=np.exp(-(np.linalg.norm(X-w(q[3]),axis=1)/1.0)**2)*.8
        for i,am,wd in((1,1.,.42),(2,.75,.30),(0,.0,.8)):
            ax=w(q[i+1])-w(q[i]);ax/=np.linalg.norm(ax);r=X-w(q[i]);t=r@ax;d=np.linalg.norm(r-t[:,None]*ax,axis=1);b=np.cross(ax,dor);x=r@b;near_=np.exp(-(t/wd)**2)*(d<1.35);dd=st(.2,.8,side) if q[0]!=97 else np.full(len(X),.6)
            wr-=near_*am*dd*np.clip(np.sin((t+.05*np.sin(5*x+q[0]))*2*np.pi/.19),-.2,1);red+=np.exp(-(t/.7)**2)*(d<1.5)*(am if am else .35)*.5*dd;wr-=1.5*np.exp(-((t+.02*np.sin(4*x))/.045)**2)*(d<1.3)*st(.1,.6,-side)*(i>0)
    return wr,red
wr,red=folds(X,palmside);wr*=hand;red*=hand
foot=g['kind']==2;fl=X[foot,1].min();sole=st(-.3,-.9,n[:,1])*foot*(X[:,1]<fl+3);toes=st(17.5,20.5,X[:,2])*foot;heel=np.exp(-((X[:,2]-X[foot,2].min())/2.6)**2)*foot*(X[:,1]<fl+4);red+=toes*.7+heel*.55+sole*.35
mul*=1-fade*np.clip(red,0,1.3)[:,None]*bgr(.10,.095,.012)
nv=np.zeros(len(X),bool);nv[F[g['nail']].ravel()]=1
# rasterise the left charts
sel=np.nonzero(np.isin(g['kind'][F[:,0]],[0,2]))[0];tex=np.zeros((N0,N0,3),np.float32);bmp=np.full((N0,N0),.5,np.float32);cov=np.zeros((N0,N0),np.float32);nail=np.zeros((N0,N0),np.float32)
vc=col*mul;at=np.zeros((N0,N0,4),np.float32);ish=np.zeros((N0,N0),bool);AT=np.hstack([X,palmside[:,None]]).astype(np.float32)
for f in sel:
    p=new[g['t'][f]];lo=np.floor(p.min(0)-1).astype(int);hi=np.ceil(p.max(0)+1).astype(int);xx,yy=np.meshgrid(np.arange(lo[0],hi[0]+1),np.arange(lo[1],hi[1]+1));a,b,c=p;D_=(b[0]-a[0])*(c[1]-a[1])-(c[0]-a[0])*(b[1]-a[1])
    if abs(D_)<1e-9: continue
    u=((xx-a[0])*(c[1]-a[1])-(c[0]-a[0])*(yy-a[1]))/D_;v=((b[0]-a[0])*(yy-a[1])-(xx-a[0])*(b[1]-a[1]))/D_;ok=(u>-.03)&(v>-.03)&(u+v<1.03)
    if not ok.any(): continue
    B_=np.stack([1-u-v,u,v],2)[ok];i=F[f];tex[yy[ok],xx[ok]]=B_@vc[i];bmp[yy[ok],xx[ok]]=.5-.05*(B_@np.clip(-c1[i],0,1.5));at[yy[ok],xx[ok]]=B_@AT[i];ish[yy[ok],xx[ok]]=hand[i[0]];cov[yy[ok],xx[ok]]=1;nail[yy[ok],xx[ok]]=g['nail'][f]
ym,xm=np.nonzero(ish&(nail==0));wt=np.concatenate([folds(q[:,:3].astype(float),q[:,3])[0] for q in np.array_split(at[ym,xm],20)]);bmp[ym,xm]+=wt*.12
rng=np.random.default_rng(5);nz=rng.normal(size=(1720,2048)).astype(np.float32);pore=G(nz,1.1);pore/=pore.std();mott=G(nz,16);mott/=mott.std();mott2=G(rng.normal(size=nz.shape).astype(np.float32),45);mott2/=mott2.std();R=slice(2376,2376+1720),slice(0,2048)
sknail=nail[...,None];tx=tex[R];tx*=1+(pore*.012+mott*.012)[...,None];tx*=1+mott2[...,None]*np.array([-.012,-.010,.004],np.float32);tex[R]=tx
wrp=(bmp-.5)[...,None];tex*=1+np.clip(wrp*1.1,-.12,.08)*(1-sknail)
nc=tex*.50+np.array([.66,.70,.88],np.float32)*.44;tex=tex*(1-sknail)+nc*sknail;bmp[R]+=pore*.022*(1-nail[R])
m=(cov>0).astype(np.uint8);d,l=cv2.distanceTransformWithLabels(1-m,cv2.DIST_L2,3,labelType=cv2.DIST_LABEL_PIXEL);yy,xy=np.nonzero(m);lut=np.zeros((l.max()+1,2),np.int32);lut[l[yy,xy]]=np.stack([yy,xy],1);b=(d>0)&(d<9);q=lut[l[b]]
for a in(tex,bmp,nail): a[b]=a[q[:,0],q[:,1]]
al=(d<9)[...,None];sk=sk*(1-al)+tex.clip(0,1)*al;lay=np.dstack([np.zeros_like(nail),nail,bmp.clip(0,1)]);bp=bp*(1-al)+lay*al
cv2.imwrite('body_skin_g.png',(sk*255).astype(np.uint8));cv2.imwrite('body_bump_g.png',(bp*255).astype(np.uint8));g['uvn']=np.stack([(new[:,0]+.5)/N0,1-(new[:,1]+.5)/N0],1);np.savez_compressed('graft.npz',**g);cv2.imwrite('../p.png',np.hstack([(sk[2376:4096,:2048]*255),(bp[2376:4096,:2048]*255)]).astype(np.uint8)[::2,::2])
