from ov import *
from scipy.interpolate import RBFInterpolator
from scipy.optimize import brentq
z=dict(np.load('l_head.npz'));v=z['v'].copy();F=z['f'];p=z['cams'][0];lm=np.load('lm.npz')['1'][:,:2]
R0=1.205;RL=R0+.045
up={1:[263,466,388,387,386,385,384,398,362],-1:[33,246,161,160,159,158,157,173,133]};lo={1:[263,249,390,373,374,380,381,382,362],-1:[33,7,163,144,145,153,154,155,133]}
for s,key,rk,ir in((1,'e0','r0',(697,560)),(-1,'e1','r1',(438,560))):
    r=z[rk];R=v[r];o,d=rays(p,np.array([ir],float));o,d=o[0],d[0]
    # which rim side: order loop by angle, split at the corners
    x=R[:,0]*s;ci,co=x.argmin(),x.argmax();a,b=R[ci],R[co];t=((R-a)@(b-a))/((b-a)@(b-a));yl=a[1]+t*(b[1]-a[1]);U=R[:,1]>yl
    def poly(ix,t):
        q=lm[ix][::-1];l=np.r_[0,np.cumsum(np.abs(np.diff(q[:,0])))];l/=l[-1];return np.stack([np.interp(t,l,q[:,k]) for k in(0,1)],1)
    tt=t.clip(0,1);px=np.where(U[:,None],poly(up[s],tt)+np.stack([0*tt,7*np.sin(np.pi*tt)],1),poly(lo[s],tt))
    O,Dd=rays(p,px)
    def tgt(k): # eye centre at distance k along the iris ray
        c=o+d*k;w=O-c;bq=(w*Dd).sum(1);disc=bq**2-((w**2).sum(1)-RL**2);h=-bq-np.sqrt(np.maximum(disc,0));return c,O+Dd*h[:,None],disc
    k0=((R.mean(0)-o)@d);f=lambda k:(tgt(k)[1][:,2]-R[:,2]).mean();k=brentq(f,k0-1.5,k0+3);c,T,disc=tgt(k);dz=T[:,2]-R[:,2];tz=np.maximum(dz,-.22);al=(tz-dz)/Dd[:,2];T=T+Dd*al[:,None];z[key+'c']=T[ci];print('centre',c.round(2),'miss',(disc<0).sum(),'rim move max',np.linalg.norm(T-R,axis=1).max().round(2),'z err',(T[:,2]-R[:,2]).min().round(2),(T[:,2]-R[:,2]).max().round(2))
    near=np.nonzero(np.linalg.norm(v-R.mean(0),axis=1)<4.5)[0];dist=np.linalg.norm(v[near][:,None]-R[None],axis=2).min(1);far=near[dist>1.15][::9]
    _,q=np.unique(R.round(3),axis=0,return_index=True)
    rb=RBFInterpolator(np.vstack([R[q],v[far]]),np.vstack([(T-R)[q],np.zeros((len(far),3))]),kernel='linear',smoothing=1e-4)
    go=near[dist<1.25];fade=np.clip((1.25-dist[dist<1.25])/.3,0,1)[:,None];v[go]+=rb(v[go])*fade;v[r]=T
    w=v[go]-c;l=np.linalg.norm(w,axis=1);m=(l<RL+.01)&(w[:,2]>-.2);v[go[m]]=c+w[m]/l[m][:,None]*(RL+.01)
    z[key]=c
SH=np.load('external/mhr/assets0/lod0.npz')['shape_vectors'];import re
E=re.findall(r'^\s+"(\w+)",',open('external/mhr/repo/mhr/face_expression.py').read(),re.M)[:72]
for n_,a_ in(('lipCornerPuller_L',.16),('lipCornerPuller_R',.10),('browLowerer_L',-.30),('browLowerer_R',-.22),('outerBrowRaiser_L',.12)): 
    d_=SH[45+E.index(n_)].astype(float);k_=np.ones(len(v))
    for q_ in('e0','e1'): k_*=np.clip((np.linalg.norm(v-z[q_],axis=1)-1.7)/.9,0,1)
    v+=a_*d_*k_[:,None]
nz=np.exp(-((v[:,1]-158.6)/2.3)**2)*np.clip((v[:,2]-11.6)/1.2,0,1)*np.exp(-(v[:,0]/2.6)**4);v[:,0]*=1-.07*nz
for q_ in('e0','e1'):
    w_=v-z[q_];l_=np.linalg.norm(w_*[.8,1,1],axis=1);t_=np.clip((l_-1.6)/1.5,0,1);v+=w_*(.05*(1-t_*t_*(3-2*t_)))[:,None];z[q_+'c']=z[q_]+(z[q_+'c']-z[q_])*1.05
F2=F;pn=np.cross(v[F][:,1]-v[F][:,0],v[F][:,2]-v[F][:,0]);vn=np.zeros_like(v)
for k in range(3): np.add.at(vn,F[:,k],pn)
z['v']=v;z['vn']=vn/(np.linalg.norm(vn,axis=1)[:,None]+1e-12);np.savez('l_head2.npz',**z)
