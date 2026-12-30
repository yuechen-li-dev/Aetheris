# long hair: grow each lock's spine out of the scalp, let it fall over head, neck and shoulders, then wrap outlines round it
import numpy as np,json,sys
from sit import sit
from scipy.spatial import cKDTree
from scipy.interpolate import CubicSpline,BSpline
Z=np.load('body/l_head_body.npz');V=Z['v'];VN=Z['vn'];s0=np.load('scalp.npz');X,N,p0=sit(s0['X']),s0['N'],s0['p'];rng=np.random.default_rng(21)
wh=np.load('flow.npz')['whorl'];st=lambda a,b,x:np.clip((x-a)/(b-a),0,1)**2*(3-2*np.clip((x-a)/(b-a),0,1));nrm=lambda a:a/(np.linalg.norm(a,axis=-1,keepdims=True)+1e-9)
earv=(abs(V[:,0])>6.75)&(V[:,1]>156.5)&(V[:,1]<167)&(V[:,2]>-1.8)&(V[:,2]<5.6);bk=(V[:,1]>116)&~earv;BV,BN=V[bk],VN[bk];bt=cKDTree(BV)
def near_(P):
    d,i=bt.query(P,k=6);w=np.exp(-(d-d[:,:1])**2/.25);w/=w.sum(1)[:,None];n=nrm((BN[i]*w[...,None]).sum(1));return (((P[:,None]-BV[i])*BN[i]).sum(2)*w).sum(1),n
# below the temples: a smooth stand-in, one radius per direction and height, without ears or folds
from scipy.ndimage import gaussian_filter,maximum_filter
from scipy.interpolate import RegularGridInterpolator
ZC=.5;gy=np.arange(116,172,.5);gt=np.linspace(-np.pi,np.pi,145);tq=np.arctan2(BV[:,0],BV[:,2]-ZC);rq=np.hypot(BV[:,0],BV[:,2]-ZC);H=np.zeros((len(gy),len(gt)))
ky=cKDTree(np.c_[BV[:,1]/.7,np.cos(tq)/.07,np.sin(tq)/.07])
for iy,y in enumerate(gy):
    q=np.c_[np.full(len(gt),y/.7),np.cos(gt)/.07,np.sin(gt)/.07];H[iy]=np.percentile(rq[ky.query(q,k=12)[1]],80,axis=1)
Hp=np.pad(H,((0,0),(12,12)),'wrap');Hp=gaussian_filter(Hp,(2.0,3.2));H=Hp[:,12:-12];Rf=RegularGridInterpolator((gy,gt),H,bounds_error=False,fill_value=None)
def proxy(P):
    y=np.clip(P[:,1],116.2,171);t=np.arctan2(P[:,0],P[:,2]-ZC);r=np.hypot(P[:,0],P[:,2]-ZC);f=lambda y,t:Rf(np.c_[y,(t+np.pi)%(2*np.pi)-np.pi]);R0=f(y,t);dy=(f(y+.3,t)-f(y-.3,t))/.6;dt=(f(y,t+.03)-f(y,t-.03))/.06/np.maximum(r,1)
    er=np.stack([np.sin(t),0*t,np.cos(t)],1);et=np.stack([np.cos(t),0*t,-np.sin(t)],1);g=er-et*dt[:,None]-np.array([0,1.,0])*dy[:,None];l=np.linalg.norm(g,axis=1);return (r-R0)/l,g/l[:,None]
def dist(P):
    a,n=near_(P);b_,m=proxy(P);w=st(162.5,166,P[:,1]);return a*w+b_*(1-w),nrm(n*w[:,None]+m*(1-w)[:,None])
kd=cKDTree(X);PX,PZ=1.7,9.5                                                                     # parting: starts left of centre at the hairline, runs back to the crown swirl
part=lambda z:np.interp(z,[wh[2],PZ],[wh[0],PX])
# --- roots in rows: wide across the hair, thin along it
side=np.where(X[:,0]>part(X[:,2]),1.,-1.);back=st(wh[2]+2.0,wh[2]-2.0,X[:,2])
def comb(P,Nn,sd,bck):
    front=st(2,8,P[:,2]);lat=np.stack([sd,np.full(len(P),-.15),np.where(sd>0,-1.15,-.35)*front-.25],1);rad=nrm(P-wh)*[1.,1.,1.]+[0,-.5,-.25]
    d=lat*(1-bck[:,None])+rad*bck[:,None];d=d-(d*Nn).sum(1)[:,None]*Nn;return nrm(d)
D=comb(X,N,side,back);cand=np.nonzero((p0>.55)&~((X[:,0]>0)&(((X[:,2]>1.2)&(X[:,1]<164.3))|((X[:,0]>6.8)&(X[:,2]>-1.)&(X[:,1]<166)))))[0];S=[];dead=np.zeros(len(X),bool);ALONG,ACROSS=1.05,2.3
for i in rng.permutation(cand):
    if dead[i]: continue
    S.append(i);j=np.array(kd.query_ball_point(X[i],ACROSS));q=X[j]-X[i];a=q@D[i];b=q@np.cross(N[i],D[i]);dead[j[(a/ALONG)**2+(b/ACROSS)**2<.62]]=True
S=np.array(S);L=len(S);R,RN,sd,bc=X[S],N[S],side[S],back[S];print('locks',L)
# --- fall
top=st(160,170.5,R[:,1]);near=np.exp(-np.abs(R[:,0]-part(R[:,2]))/3.0)*(1-bc)
frontlock=(R[:,2]>6.5)&(sd<0)
length=30+3.5*top+rng.normal(size=L)*1.3-6.5*st(158,154.5,R[:,1]);fr=frontlock&(rng.random(L)<.35);length[fr]*=rng.uniform(.62,.8,fr.sum());print('face pieces',fr.sum())
layer=.25+1.0*top+rng.uniform(-.15,.25,L);M=66;ds=length/M;P=np.zeros((L,M+1,3));P[:,0]=R-RN*.1;low=st(164,160,R[:,1]);d=nrm(RN*(.95-.6*low)[:,None]+comb(R,RN,sd,bc)*.55+np.array([0,-.6,0])*low[:,None]);tuck=(sd>0)&(R[:,2]>.3)
for k in range(M):
    c=P[:,k];sl=(k*ds);dd,n=dist(c);cb=comb(c,n,sd,bc);g=np.array([0,-1.,0]);t=st(0,7,sl)[:,None]
    want=nrm(cb*(1-t)*1.2+g*(.25+1.0*t))
    hold=(tuck&(c[:,2]>-.6)&(c[:,1]>160))[:,None];want=np.where(hold,nrm(np.array([.05,-.10,-1.])[None]),want)       # her left side goes back behind the ear
    keep=((c[:,2]>4.)&(abs(c[:,0])<6.6)&(c[:,1]<167.5)&(c[:,1]>150))[:,None];want=np.where(keep&~hold,nrm(want+np.stack([sd*1.0,0*sd,-.45+0*sd],1)*.9),want)       # stay off the face
    want=np.where(((c[:,1]<152)&(sl>14))[:,None],nrm(want+np.stack([-.10*np.sign(c[:,0]),0*sd,.10*np.sign(c[:,2]-1.5)],1)),want)
    d=nrm(d*(1-.17*ds[:,None]/.5)+want*.17*ds[:,None]/.5);q=c+d*ds[:,None]
    bump=.75*np.exp(-((c[:,1]-161.)/4.5)**2-((c[:,2]-2.6)/3.6)**2)*(c[:,0]<0)*(R[:,2]>1.)*(top>.02)      # over the ear on her right
    d[:,1]=np.where((low>.3)&(sl>1.2),np.minimum(d[:,1],-.45),d[:,1]);d=nrm(d);q=c+d*ds[:,None]
    off=bump+.05+layer*st(0,4.5,sl)*(1-.45*st(20,32,sl))
    for _ in range(2):
        dd,n=dist(q);push=np.clip(off-dd,0,.6);q=q+n*push[:,None];pull=np.clip(dd-off-.5,0,1)*st(3,8,sl)*(1-st(14,20,sl))*.10;q=q-n*pull[:,None]
    over=tuck&(q[:,2]>-1.)&(q[:,2]<7.5)&(sl<16);q[:,1]+=np.where(over,np.clip(164.4-q[:,1],0,.35)*(q[:,2]>.4)*(R[:,1]>163.5),0)      # clear the top of the ear
    face=(q[:,2]>4.8)&(q[:,1]<166.3)&(q[:,1]>150)&(abs(q[:,0])<6.7);q[:,0]+=np.where(face,sd*np.clip(6.7-abs(q[:,0]),0,.35),0);q[:,2]-=np.where(face,.12,0)
    q=c+nrm(q-c)*ds[:,None];d=nrm(q-c);P[:,k+1]=q
# --- wave: neighbours nearly in step, amplitude grows down the lock
tt=np.linspace(0,1,M+1)[None]*length[:,None];T=nrm(np.gradient(P,axis=1));_,nn=dist(P.reshape(-1,3));nn=nn.reshape(P.shape);nn=nrm(nn-(nn*T).sum(2)[...,None]*T);bb=np.cross(T,nn)
ph=2.2*np.sin(R[:,0]*.33+1.)+1.7*np.sin(R[:,2]*.41)+rng.normal(size=L)*.45;wl=13.5+rng.normal(size=L)*.9;am=(1.65+rng.normal(size=L)*.25)[:,None]*st(5,17,tt)
arg=2*np.pi*tt/wl[:,None]+ph[:,None];P=P+(bb*np.sin(arg)[...,None]+nn*(.55*np.cos(arg)+.35)[...,None])*am[...,None]
for _ in range(3):
    dd,n=dist(P.reshape(-1,3));dd=dd.reshape(P.shape[:2]);n=n.reshape(P.shape);P+=n*np.clip(.30*st(1,4,tt)-dd,0,1)[...,None]
from scipy.ndimage import gaussian_filter1d
face=(P[...,2]>4.8)&(P[...,1]<165)&(P[...,1]>150);P[...,0]=np.where(face&(abs(P[...,0])<6.4),np.sign(P[...,0]+1e-9)*0+sd[:,None]*6.4,P[...,0])
P=np.concatenate([P[:,:3],gaussian_filter1d(P,1.6,axis=1,mode='nearest')[:,3:]],1)
iy=np.nonzero((gy>=118)&(gy<=152))[0][::2];np.savez('long_spines.npz',body=H[iy][:,::3],P=P,R=R,RN=RN,length=length,sd=sd,top=top,tt=tt)
# --- outlines for Aetheris: eleven per lock, wide and flat
T=nrm(np.gradient(P,axis=1));_,nn=dist(P.reshape(-1,3));nn=gaussian_filter1d(nn.reshape(P.shape),3,axis=1,mode='nearest');nn=nrm(nn-(nn*T).sum(2)[...,None]*T)
for k in range(1,M+1): f=np.sign((nn[:,k]*nn[:,k-1]).sum(1));nn[:,k]*=np.where(f==0,1,f)[:,None]
B=np.cross(T,nn);sta=np.array([0,1.2,3.0,5.5,8.5,12,16,20,24,28,99.]);nS=16;a=np.arange(nS)/nS*2*np.pi-np.pi/4;u40=np.linspace(0,1,40);kn=np.r_[[0]*4,.25,.5,.75,[1]*4];BM=BSpline.design_matrix(u40,kn,3).toarray();out=[]
wid=rng.uniform(.85,1.2,L);thk=rng.uniform(.8,1.2,L)
for l in range(L):
    secs=[];ss=np.minimum(sta/32.*length[l],length[l])
    for q in ss:
        i=q/ds[l];j=min(int(i),M-1);f=i-j;e=q/length[l];w=wid[l]*np.interp(e,[0,.1,.3,.7,1],[1.30,1.30,1.15,.85,.16]);h=thk[l]*np.interp(e,[0,.1,.3,.7,1],[.42,.42,.52,.48,.12]);o=P[l,j]*(1-f)+P[l,j+1]*f;x=B[l,j]*(1-f)+B[l,j+1]*f;y=nn[l,j]*(1-f)+nn[l,j+1]*f;x=x/np.linalg.norm(x);y=y-(y@x)*x;y/=np.linalg.norm(y)
        ca,sa=np.cos(a),np.sin(a);pts=np.stack([np.sign(ca)*abs(ca)**.85*w,np.sign(sa)*abs(sa)**.85*h],1);cs=CubicSpline(np.r_[a,a[0]+2*np.pi],np.vstack([pts,pts[:1]]),bc_type='periodic');sp=[]
        for m in range(4):
            aa=a[4*m]+u40*np.pi/2;cp=np.linalg.lstsq(BM,cs(aa),rcond=None)[0];cp[0]=cs(aa[0]);cp[-1]=cs(aa[-1]);sp.append((cp*10).round(5).tolist())
        for m in range(4): sp[m][-1]=sp[(m+1)%4][0]
        secs.append(dict(o=(o*10).round(5).tolist(),x=x.round(9).tolist(),y=y.round(9).tolist(),spans=sp))
    out.append(dict(id=f'Long{l:03d}',sections=secs))
json.dump(out,open('long_locks.json','w'))
ni=near_(P[:,6:].reshape(-1,3))[0];print('true skin: deepest',ni.min().round(2),'share under',(ni<0).mean().round(4));print('tip height',np.percentile(P[:,-1,1],[5,50,95]).round(1),'deepest inside skin',dist(P[:,4:].reshape(-1,3))[0].min().round(2))
if len(sys.argv)>1:
    from ov import *
    F=Z['f'];rows=[]
    for y in(0,45,90,180,-90,-45):
        cm=np.r_[Ro.from_euler('y',np.radians(-y)).as_rotvec(),420,560,np.log(19),1/150];g,h,r=shade(V,F,cm,2,840,1000);im=cv2.resize(cv2.cvtColor((g*.6).astype(np.uint8),8),(840,1000));R_=Ro.from_rotvec(cm[:3])
        z_=R_.apply(P.reshape(-1,3)-C0)[:,2].reshape(P.shape[:2]);uv=cam(cm,P.reshape(-1,3)).reshape(L,M+1,2);o_,d_=rays(cm,uv.reshape(-1,2));t_=scene(V,F).run(o_.astype(np.float32),d_.astype(np.float32),query='DISTANCE').reshape(L,M+1);ze=np.linalg.norm(P-o_[0],axis=2)
        for l in np.argsort(z_.mean(1)):
            c=tuple(int(q) for q in np.array([90,150,230])*(.55+.45*rng.random())) if not fr[l] else (120,230,120)
            for k in range(M):
                if ze[l,k]<t_[l,k]+.3: cv2.line(im,tuple(uv[l,k].astype(int)),tuple(uv[l,k+1].astype(int)),c,3)
        rows.append(im)
    cv2.imwrite('p.png',np.vstack([np.hstack(rows[:3]),np.hstack(rows[3:])]))
