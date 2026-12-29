# divide the scalp into locks and write each one as a chain of closed outlines for Aetheris to loft
import numpy as np,json
from scipy.spatial import cKDTree
from scipy.interpolate import CubicSpline,BSpline
f=np.load('flow.npz');X,N,D,dark,wh=f['X'],f['N'],f['D'],f['dark'],f['whorl'];kd=cKDTree(X);rng=np.random.default_rng(5)
mir=dark[kd.query(X*[-1,1,1])[1]];dk=np.maximum(dark,mir)
import sys
from ov import scene
Zh=np.load('l_head.npz')
cy_,ry,cz_,rz=160.7,2.85,4.1,1.65     # the ear, seen from the side
sd_=np.stack([np.sign(X[:,0]),0*X[:,0],0*X[:,0]],1);oc=scene(Zh['v'],Zh['f']).run((X+N*.05).astype(np.float32),sd_.astype(np.float32),query='OCCLUDED');vis=(oc==-1) if oc.min()<0 else oc==0
earface=(abs(X[:,0])>5)&vis&(((X[:,1]-cy_)/ry)**2+((X[:,2]-cz_)/rz)**2<1);print('ear samples',earface.sum())
ear=earface|((abs(X[:,0])>7.1)&(X[:,1]<168)&(X[:,2]<4.8)&(X[:,2]>-1.8)&(X[:,1]>154))|(abs(X[:,0])>6.95)&(X[:,1]<166.6)&(X[:,2]<4.2)&(X[:,2]>-1.6)&(X[:,1]>154)
dk=np.where(ear,0,dk);dk=np.where((X[:,1]>169)|((X[:,1]>159.5)&(X[:,2]<1.0)&~ear),1,dk)
st=lambda a,b,x:np.clip((x-a)/(b-a),0,1)**2*(3-2*np.clip((x-a)/(b-a),0,1))
ds,nb=kd.query(X,k=40);w=np.exp(-(ds/.3)**2);p=(dk[nb]*w).sum(1)/w.sum(1);p=st(.22,.75,p)
ax=abs(X[:,0]);line=154.0+1.1*np.exp(-((ax-1.75)/.8)**2)+.25*np.sin(X[:,0]*5.1)*.3+np.where(ax>3.4,(ax-3.4)*1.6,0);bk=st(2.2,.8,X[:,2])*st(4.9,4.2,ax)   # nape: a V in the middle, a tuft either side
p=p*(1-bk)+bk*st(-.55,1.0,X[:,1]-line)
# forehead: one smooth line, read from the photos and evened out left to right
fr=(X[:,2]>4)&(ax<5.2)&(X[:,1]>163);bx=np.linspace(-5.2,5.2,53);hl=[]
for b_ in bx:
    k=fr&(abs(X[:,0]-b_)<.35);yy=X[k,1];pp=dk[k];g_=np.linspace(164,172,81);hl.append(g_[np.argmin([((yy>g)&(pp<.5)).sum()+((yy<=g)&(pp>=.5)).sum() for g in g_])] if k.sum()>8 else np.nan)
hl=np.array(hl);k=np.isfinite(hl);hl=np.interp(bx,bx[k],hl[k]);hl=(hl+hl[::-1])/2;from scipy.ndimage import gaussian_filter1d,median_filter;hl=gaussian_filter1d(median_filter(hl,11,mode='nearest'),3,mode='nearest');np.save('hl.npy',np.stack([bx,hl]));print('forehead line',hl[::6].round(1))
fk=st(3.5,5.0,X[:,2])*st(5.2,4.2,ax)*(X[:,1]>163);p=p*(1-fk)+fk*st(-.35,.75,X[:,1]-np.interp(X[:,0],bx,hl)+.10*np.sin(X[:,0]*7.3)+.07*np.sin(X[:,0]*17.1))
p=np.where(earface,0,p)
inside=np.clip((p[nb]*np.exp(-(ds/.6)**2)).sum(1)/np.exp(-(ds/.6)**2).sum(1),0,1)      # 1 well inside the hair, falling toward the hairline
st=lambda a,b,x:np.clip((x-a)/(b-a),0,1)**2*(3-2*np.clip((x-a)/(b-a),0,1))
up=st(164.5,170,X[:,1]);nape=st(160,154.5,X[:,1])*(X[:,2]<3)
L=(.95+.55*up-.30*nape)*(.38+.62*st(.30,.97,inside));lift=np.radians(17+17*up)*(1-.35*nape)
fz=st(6,8,X[:,2])*st(169.8,168.2,X[:,1]);L=L*(1-.30*fz);lift=lift*(1-.65*fz)
np.savez('scalp.npz',X=X,N=N,D=D,p=p,L=L,lift=lift,inside=inside)
# lock centres: even spacing, tighter near the hairline and crown swirl
cand=np.nonzero(p>.30)[0];gap=1.25-.35*st(.95,.5,inside)-.25*st(2.5,.8,np.linalg.norm(X-wh,axis=1));gap=gap*rng.uniform(.72,1.25,len(X));dead=np.zeros(len(X),bool);S=[]
for i in rng.permutation(cand):
    if not dead[i]: S.append(i);dead[kd.query_ball_point(X[i],gap[i])]=True
S=np.array(S)
for _ in range(2):   # relax toward cell centres
    own=cKDTree(X[S]).query(X[cand])[1];ce=np.stack([np.bincount(own,X[cand][:,a],minlength=len(S)) for a in range(3)],1)/np.maximum(np.bincount(own,minlength=len(S)),1)[:,None];S=np.unique(cand[cKDTree(X[cand]).query(ce)[1]])
print('locks',len(S),'mean spacing cm',cKDTree(X[S]).query(X[S],k=2)[0][:,1].mean().round(2))
nS=16;u=np.linspace(0,1,5);kn=np.r_[[0]*4,.25,.5,.75,[1]*4];du=np.linspace(0,1,40);BM=BSpline.design_matrix(du,kn,3).toarray();out=[];T=cKDTree(X[S])
SC=np.array([1.04,1.02,.94,.74]);TT=np.array([0,.34,.68,1.])
for n,i in enumerate(S):
    n_,x=N[i],D[i];y=np.cross(n_,x);r=np.full(nS,1.35)
    a=np.arange(nS)/nS*2*np.pi-np.pi/4;dirs=np.stack([np.cos(a),np.sin(a)],1)
    for j in T.query(X[i],k=13)[1][1:]:
        q=X[S[j]]-X[i];q=np.array([q@x,q@y])*1.;l=np.linalg.norm(q);h=dirs@(q/l);k=h>1e-3;r[k]=np.minimum(r[k],l/2/h[k])
    r=np.minimum(r,1.0+.35*abs(np.cos(a)));r=.5*r+.25*np.roll(r,1)+.25*np.roll(r,-1)
    le,li=L[i]*rng.uniform(.84,1.16),lift[i]*rng.uniform(.75,1.25);tw=rng.normal()*.14;c=X[i]-n_*.12;secs=[];cur=c.copy();tp=0
    for t,s in zip(TT,SC):
        ti=li*(1-.55*t);j=kd.query(cur)[1];F=D[j]-(D[j]@n_)*n_;F/=np.linalg.norm(F)+1e-9     # follow the flow, not a straight line
        cur=cur+(F*np.cos(ti)+N[j]*np.sin(ti))*le*(t-tp)+n_*(.12*(t-tp));tp=t
        fx=x*np.cos(tw*t)+y*np.sin(tw*t);nn=n_*(1-.35*t)+N[j]*.35*t;nn/=np.linalg.norm(nn);fx-=(fx@nn)*nn;fx/=np.linalg.norm(fx);fy=np.cross(nn,fx)
        pts=dirs*(r*s)[:,None];cs=CubicSpline(np.r_[a,a[0]+2*np.pi],np.vstack([pts,pts[:1]]),bc_type='periodic');sp=[]
        for m in range(4):
            aa=a[4*m]+du*np.pi/2;cp=np.linalg.lstsq(BM,cs(aa),rcond=None)[0];cp[0]=cs(aa[0]);cp[-1]=cs(aa[-1]);sp.append((cp*10).round(5).tolist())
        for m in range(4): sp[m][-1]=sp[(m+1)%4][0]
        secs.append(dict(o=(cur*10).round(5).tolist(),x=fx.round(9).tolist(),y=fy.round(9).tolist(),spans=sp))
    out.append(dict(id=f'Lock{n:03d}',sections=secs))
json.dump(out,open('locks.json','w'));np.savez('locks.npz',S=S,X=X[S],N=N[S],D=D[S])
