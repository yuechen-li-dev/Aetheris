from ov import *
rng=np.random.default_rng(7)
z=np.load('l_head2.npz');v,F,cap,uf,uv,cs,vn=[z[k] for k in('v','f','cap','uf','uv','cams','vn')]
tex=cv2.imread('l_skin.png').astype(np.float32)/255;H,W=tex.shape[:2];lum=cv2.GaussianBlur(tex.mean(2),(0,0),5)
hp=tex.mean(2)-cv2.GaussianBlur(tex.mean(2),(0,0),14);cv2.imwrite('l_bump.png',(np.clip(.5+hp*2.2,0,1)*255).astype(np.uint8))
def samp(im,u): return im[((1-u[:,1])*H).astype(int).clip(0,H-1),(u[:,0]*W).astype(int).clip(0,W-1)]
def scatter(tri,n,wt=None):
    t=v[F[tri]];a=np.linalg.norm(np.cross(t[:,1]-t[:,0],t[:,2]-t[:,0]),axis=1)
    if wt is not None:a=a*wt
    i=rng.choice(len(tri),n,p=a/a.sum());r=rng.random((n,2));s=np.sqrt(r[:,0]);B=np.stack([1-s,s*(1-r[:,1]),s*r[:,1]],1);k=tri[i]
    N=(vn[F[k]]*B[...,None]).sum(1);N/=np.linalg.norm(N,axis=1)[:,None];return (v[F[k]]*B[...,None]).sum(1),N,(uv[uf[k]]*B[...,None]).sum(1)
c=v[F].mean(1);okuv=uv[uf][:,:,0].max(1)<1.001
# --- scalp hair
reg=np.nonzero(okuv&(c[:,1]>146.5)&((c[:,1]>166.8)|(c[:,2]<6.6)|((abs(c[:,0])>5.3)&(c[:,2]<9.5)&(c[:,1]>157)))&~((abs(c[:,0])>6.95)&(c[:,1]<166.6)&(c[:,2]<4.2)&(c[:,2]>-1.6)&(c[:,1]>154)))[0]
reg0=reg;P,N,U=scatter(reg,300000);d=samp(lum,U);p=np.clip((.38-d)/.2,0,1)**1.3;p=np.maximum(p,np.clip((3.5-P[:,2])/1.5,0,1)*np.clip((P[:,1]-157.5)/1.5,0,1));k=rng.random(len(P))<p;P,N,U=P[k][:110000],N[k][:110000],U[k][:110000];sk=np.clip((.33-lum)/.12,0,1)*0;print('hairs',len(P),P.min(0),P.max(0))
top=v[:,1].max();crown=np.array([-.6,top-1.0,-5.5])
D=P-crown;D-=(D*N).sum(1)[:,None]*N;D/=np.linalg.norm(D,axis=1)[:,None]+1e-9
side=np.clip((np.abs(P[:,0])-4)/3,0,1)*np.clip((170-P[:,1])/6,0,1);dn=np.array([0,-1,-.25])-0;Dn=dn-(N@dn)[:,None]*N;Dn/=np.linalg.norm(Dn,axis=1)[:,None]+1e-9
D=D*(1-side[:,None])+Dn*side[:,None]
low=rng.normal(size=(24,3));fq=rng.normal(size=(24,3))*.55;ph=rng.random(24)*6.28;wob=np.sin(P@fq.T+ph)@low/5
D+=.28*wob+rng.normal(size=P.shape)*.24;D-=(D*N).sum(1)[:,None]*N;D/=np.linalg.norm(D,axis=1)[:,None]
edge=np.clip((.33-samp(cv2.GaussianBlur(tex.mean(2),(0,0),22),U))/.17,.22,1)
nape=np.clip((160-P[:,1])/9,0,1)*(P[:,2]<0)
up_=np.clip((P[:,1]-163.2)/7.,0,1);up_=up_*up_*(3-2*up_);Ln=((.5+1.6*up_)*(1-.3*nape)*np.maximum(edge,.4)*rng.uniform(.72,1.08,len(P)))[:,None]
lift=(.5+.42*up_+rng.normal(size=len(P))*.13)[:,None]
def curve(P,D,N,L,lift,curl,m=5):
    o=[P-N*.03];d=D*np.cos(lift)+N*np.sin(lift)
    for i in range(1,m): o.append(o[-1]+d*L/(m-1));d=d*(1-curl)+D*curl;d/=np.linalg.norm(d,axis=1)[:,None]
    return np.stack(o,1)
from scipy.spatial import cKDTree
hair=curve(P,D,N,Ln,lift,.2,7);sd=rng.choice(len(P),5200,replace=False);own=sd[cKDTree(P[sd]).query(P)[1]];tt=np.linspace(0,1,7)[None,:,None]
ctr=hair[own];off=(P-P[own])[:,None];am=(.72*(.25+.75*up_))[:,None,None]*tt**1.2;hair=hair*(1-am)+(ctr+off*.35)*am
# --- brows
reg=np.nonzero(okuv&(c[:,1]>162.6)&(c[:,1]<167)&(abs(c[:,0])>1)&(abs(c[:,0])<6.6)&(c[:,2]>7))[0]
P,N,U=scatter(reg,60000);d=samp(cv2.GaussianBlur(tex.mean(2),(0,0),3),U);e=np.zeros(len(P))
q=np.ones(len(P),bool)
for ce,r in((z['e0'],z['r0']),(z['e1'],z['r1'])):
    s=np.sign(ce[0]);m=P[:,0]*s>0;yl=v[r][:,1].max();q[m]&=P[m,1]>yl+.75
nick=(P[:,0]>3.61+.25*(P[:,1]-164.8))&(P[:,0]<3.75+.25*(P[:,1]-164.8));q&=~nick;k=q&(rng.random(len(P))<np.clip((.36-d)/.14,0,1));P,N=P[k][:2600],N[k][:2600];print('brow',len(P))
s=np.sign(P[:,:1]);t=np.clip((np.abs(P[:,:1])-1.6)/3.6,0,1);D=np.concatenate([s*(.35+.75*t),1-1.15*t,0*t],1)+rng.normal(size=P.shape)*.12;D-=(D*N).sum(1)[:,None]*N;D/=np.linalg.norm(D,axis=1)[:,None]
brow=curve(P,D,N,rng.uniform(.4,.75,len(P))[:,None]*(1-.25*t),np.full((len(P),1),.28),.3)
# --- lashes along the lid rim
la=[]
for ce,r in((z['e0'],z['r0']),(z['e1'],z['r1'])):
    R_=v[r];x=R_[:,0];o=np.argsort(x);R_=R_[o];x=x[o];mid=np.interp(x,[x[0],x[-1]],[R_[0,1],R_[-1,1]]);S=np.sign(ce[0])
    for up in(1,0):
        q=R_[(R_[:,1]>mid)==bool(up)];q=np.vstack([R_[:1],q,R_[-1:]]) ;q=q[np.argsort(q[:,0])];ln=np.r_[0,np.cumsum(np.linalg.norm(np.diff(q,axis=0),axis=1))]
        n=300 if up else 120;tt=rng.random(n)*.84;tt=tt+.15 if S>0 else tt+.01;pt=np.stack([np.interp(tt*ln[-1],ln,q[:,a]) for a in range(3)],1)
        lat=np.clip((tt if S>0 else 1-tt),0,1)[:,None];out=pt-ce;out/=np.linalg.norm(out,axis=1)[:,None];pt=pt+out*.05
        d0=out*1.+np.array([S*.0,-.25 if up else -.2,0])+np.array([S,0,0])*(lat-.35)*1.0+rng.normal(size=pt.shape)*.09;d0/=np.linalg.norm(d0,axis=1)[:,None]
        L=(rng.uniform(.65,1.,n)*(.75+.5*lat[:,0]) if up else rng.uniform(.3,.5,n))[:,None];bend=np.array([0,1.25 if up else -.5,0])
        cu=[pt];d_=d0
        for i in range(1,6): cu.append(cu[-1]+d_*L/5);d_=d_+bend*.26;d_/=np.linalg.norm(d_,axis=1)[:,None]
        la.append(np.stack(cu,1))
lash=np.concatenate(la)
# --- eyes: aim each iris through the iris seen in the front picture
eyes=[]
for ce,px in((z['e0'],(697,560)),(z['e1'],(438,560))):
    o,d=rays(cs[0],np.array([px],float));o,d=o[0]-ce,d[0];b=o@d;disc=b*b-(o@o-1.21**2);eyes.append(np.r_[ce,-d])
# iris texture, polar: rows = angle from the pupil axis (0..180 deg), cols = around
TH,PH=1024,2048;th=np.linspace(0,180,TH)[:,None]*np.ones((1,PH));ph=np.linspace(0,2*np.pi,PH)
def noise(k,s): 
    n=rng.normal(size=(1,PH)).astype(np.float32);n=cv2.GaussianBlur(np.tile(n,(3,3)),(0,0),s)[1,PH:2*PH];return n/n.std()
rI,rP=27.,7.5;t=((th-rP)/(rI-rP)).clip(0,1);fib=sum(noise(0,s)[None]*a for s,a in((1.2,.35),(3,.4),(9,.35)));fib2=noise(0,2.)[None];
iris=np.stack([.47+0*t,.55+0*t,.56+0*t],2)*(1+.26*(fib*np.sin(np.pi*t.clip(.05,1))+fib2*.4*t))[...,None]
iris=iris*(1-.80*np.clip((t-.74)/.26,0,1)**1.6)[...,None];col=np.clip(1-np.abs(t-.2)/.2,0,1)[...,None];iris=iris*(1-.35*col)+np.array([.42,.40,.33])*.35*col
scl=np.array([.80,.765,.745])*np.ones((TH,PH,1));ve=cv2.GaussianBlur(rng.normal(size=(TH,PH)).astype(np.float32),(0,0),6);ve2=cv2.GaussianBlur(rng.normal(size=(TH,PH)).astype(np.float32),(0,0),40);w=np.clip((th-38)/50,0,1)[...,None]
rd=np.exp(-(ve/ve.std()/.09)**2)[...,None]*np.clip(ve2/ve2.std()+.3,0,1)[...,None];scl=scl*(1-w*.25*np.array([.2,1,1]))-rd*w*np.array([.05,.30,.28])
a=1/(1+np.exp(-(th-rI)/.7))[...,None];tx=iris*(1-a)+scl*a;pu=1/(1+np.exp(-(th-rP)/.35))[...,None];tx=tx*pu+.004
cv2.imwrite('l_eye.png',(tx.clip(0,1)[...,::-1]*255).astype(np.uint8))
# darken the painted hair under the real hair
yy=np.zeros((H,W),np.float32);sel=reg0
for i in sel: cv2.fillConvexPoly(yy,np.round(np.stack([uv[uf[i]][:,0]*W,(1-uv[uf[i]][:,1])*H],1)).astype(np.int32),1.)
# freckles over the nose and cheeks, and the bare skin of the brow nick
def upx(u): return np.stack([u[:,0]*W,(1-u[:,1])*H],1)
fr=np.nonzero(okuv&(c[:,1]>157.2)&(c[:,1]<161.6)&(abs(c[:,0])<6)&(c[:,2]>8.5))[0];fp,_,fu=scatter(fr,420,np.exp(-((c[fr,1]-159.9)/1.5)**2-(c[fr,0]/4.)**2))
fm=np.zeros((H,W),np.float32)
for q_ in upx(fu): cv2.circle(fm,(int(q_[0]),int(q_[1])),int(rng.choice([2,2,3,3,4,6])),float(rng.beta(1.3,4)*.62),-1)
tex=tex*(1-cv2.GaussianBlur(fm,(0,0),1.6)[...,None]*np.array([.75,.52,.32],np.float32))
br=np.nonzero(okuv&(c[:,1]>162.4)&(c[:,1]<166.4)&(c[:,0]>2.6)&(c[:,0]<4.8)&(c[:,2]>7))[0];bp,_,bu=scatter(br,60000);ins=(bp[:,0]>3.61+.25*(bp[:,1]-164.8))&(bp[:,0]<3.75+.25*(bp[:,1]-164.8))&(samp(lum,bu)<.34)&(bp[:,1]<164.6)&(bp[:,1]>163.08);sk_=np.median(samp(tex,bu)[samp(lum,bu)>.5],0);nm=np.zeros((H,W),np.float32)
for q_ in upx(bu[ins]): cv2.circle(nm,(int(q_[0]),int(q_[1])),3,1.,-1)
nm=cv2.GaussianBlur(nm,(0,0),3.5)[...,None];nm=nm*.8;tex=tex*(1-nm)+(sk_*.86)*nm
yy=cv2.GaussianBlur(yy,(0,0),6)*np.clip((.36-lum)/.14,0,1);cv2.imwrite('l_skin2.png',((tex*(1-.3*yy[...,None])).clip(0,1)*255).astype(np.uint8))
used=np.nonzero((~cap)&(v[F][:,:,1].min(1)>120)&okuv)[0];print('faces',len(used))
np.savez_compressed('l_scene.npz',car=np.array([z['e0c'],z['e1c']]),v=v,f=F[used],uv=uv[uf[used]],hair=hair.astype(np.float32),brow=brow.astype(np.float32),lash=lash.astype(np.float32),eyes=np.array(eyes),cams=cs)
