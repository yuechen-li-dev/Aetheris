exec(open('rig.py').read().split("# ---- fit the ICT")[0])
g=np.load('rig0.npz');mv,mj,fm=g['mv'],g['mj'],g['fm'];R0=1.205*1.05
eyes=S0['eyes'];ey=[eyes[0],eyes[1]]
def outer(t): return R0+.012+.09*np.cos(np.radians(np.clip(t/30,0,1)*90))**1.4
def clear(P,mg=.03):
    for e in ey:
        w=P-e[:3];l=np.linalg.norm(w,axis=1);n=w/(l[:,None]+1e-9);t=np.degrees(np.arccos((n@e[3:]).clip(-1,1)));r=outer(t)+mg;m=(l<r)&(l>.75*r)&(w[:,2]>.15);P[m]=e[:3]+n[m]*r[m][:,None]
    return P
def blink(s):
    e=ey[0] if s>0 else ey[1];r=z['r0'] if s>0 else z['r1'];d=SH[45+E.index('eyesClosed_L' if s>0 else 'eyesClosed_R')].astype(float);R=V[r]
    if np.abs(d[r]).max()<.05: d=SH[45+E.index('eyesClosed_R' if s>0 else 'eyesClosed_L')].astype(float)
    a,b=R[R[:,0].argmin()],R[R[:,0].argmax()];ax=lambda P:((P-a)@(b-a))/((b-a)@(b-a));t=ax(R);mid=a[1]+t*(b[1]-a[1]);up=R[:,1]>mid
    X=np.linspace(0,1,41);f=lambda m:np.interp(X,np.sort(t[m]),R[m][np.argsort(t[m]),1]);fy=lambda m:np.interp(X,np.sort(t[m]),d[r][m][np.argsort(t[m]),1])
    gap=f(up)-f(~up);clo=fy(~up)-fy(up);sc=np.clip((gap+.015)/np.maximum(clo,.08),0,3);sc=np.convolve(np.pad(sc,3,'edge'),np.ones(7)/7,'valid');print('blink',s,'gap',gap.max().round(2),'native closes',clo.max().round(2),'scale',sc[[5,20,35]].round(2))
    tt=ax(V).clip(0,1);o=d*np.interp(tt,X,sc)[:,None]*(V[:,0]*s>0)[:,None]
    # leave lids meeting exactly on the lower lid line
    n=V+o;ni=n[r][up];ln=np.interp(t[up],np.sort(t[~up]),n[r][~up][np.argsort(t[~up]),1]);fix=ln-ni[:,1];rb=cKDTree(V[r][up]);q,i=rb.query(V);w=np.clip(1-q/.7,0,1)*(V[:,0]*s>0)*(d[:,1]<-.02);o[:,1]+=w*fix[i];return o
half=lambda s:(np.clip(.5+s*V[:,0]/1.2,0,1))[:,None]
sm=D(lipCornerPuller=1.,cheekRaiser=.45,nasolabialFurrow=.35)
K={'JawOpen':D(jawDrop=1.),'Smile_L':sm*half(1),'Smile_R':sm*half(-1),'UpperLipUp':D(upperLipRaiser=1.),'LowerLipDown':D(lowerLipDepressor=1.),'Stretch':D(lipStretcher=1.),'Funnel':D(lipFunneler=1.),'Pucker':D(lipPucker=1.),'Press':D(lipPressor=1.),'LipSuck':D(lipSuck=1.),'Frown':D(lipCornerDepressor=1.),'Sneer':D(noseWrinkler=1.,nasolabialFurrow=.5),'CheekPuff':D(cheekPuff=1.),'ChinRaise':D(chinRaiser=1.),
 'BrowInnerUp':D(innerBrowRaiser=1.),'BrowOuterUp':D(outerBrowRaiser=1.),'BrowDown':D(browLowerer=1.),'Squint':D(lidTightener=1.,cheekRaiser=.4),'EyesWide':D(upperLidRaiser=1.),'Blink_L':blink(1),'Blink_R':blink(-1)}
used=np.nonzero(keep)[0];u,inv=np.unique(F[used],return_inverse=True);rin=np.searchsorted(u,rim);assert (u[rin]==rim).all()
base=V.copy();kd={}
for n,d in K.items():
    near=(np.linalg.norm(base-ey[0][:3],axis=1)<4)|(np.linalg.norm(base-ey[1][:3],axis=1)<4);P=base+d
    Q=clear(P[near].copy(),.035 if n[:5]=='Blink' else .10 if n in('Smile_L','Smile_R','Squint','Sneer','UpperLipUp','CheekPuff') else .03);P[near]=np.where(np.linalg.norm(d[near],axis=1)[:,None]>.03,Q,P[near])
    if n[:5]=='Blink':
        q_=0 if n[-1]=='L' else 1;r=z['r0'] if q_==0 else z['r1'];R=base[r];a_,b_=R[R[:,0].argmin()],R[R[:,0].argmax()];t=((R-a_)@(b_-a_))/((b_-a_)@(b_-a_));up_=R[:,1]>a_[1]+t*(b_[1]-a_[1])
        lo_=np.argsort(t[~up_]);tl=np.r_[0,t[~up_][lo_],1];Pl=np.vstack([P[r[R[:,0].argmin()]],P[r][~up_][lo_],P[r[R[:,0].argmax()]]]);T_=np.stack([np.interp(t[up_],tl,Pl[:,k]) for k in range(3)],1)+np.array([0,-.025,.03])
        mvv=T_-P[r][up_];rb=cKDTree(P[r][up_]);dd,ii=rb.query(P);w=np.clip(1-dd/.55,0,1)[:,None]**1.5*(d[:,1]<-.02)[:,None];P=P+w*mvv[ii];P[r[up_]]=T_
    kd[n]=P-base
# the smile folds the cheek into a pit beside the mouth: relax it there, leave the lips alone
import scipy.sparse as sp
nv_=len(base);e_=np.vstack([F[:,[0,1]],F[:,[1,2]],F[:,[2,0]]]);M_=sp.coo_matrix((np.ones(len(e_)),(e_[:,0],e_[:,1])),(nv_,nv_)).tocsr();M_=((M_+M_.T)>0).astype(float);M_=sp.diags(1/np.asarray(M_.sum(1)).ravel())@M_
cw=np.clip((cKDTree(base[rim]).query(base)[0]-1.0)/1.0,0,1)*np.clip((160.-base[:,1])/1.5,0,1)*np.clip((base[:,1]-150)/2,0,1)*(base[:,2]>4)
for m_ in('Smile_L','Smile_R'):
    d=kd[m_].copy();c0=np.linalg.norm(d-M_@d,axis=1)
    for _ in range(140): d=d+(M_@d-d)*.6*cw[:,None]
    kd[m_]=d;print(m_,'roughest spot',c0[cw>.5].max().round(3),'->',np.linalg.norm(d-M_@d,axis=1)[cw>.5].max().round(3))
# mouth lining
Rr=base[rim];a,b=Rr[:,0].argmin(),Rr[:,0].argmax();cx=(Rr[a,0]+Rr[b,0])/2;hw=np.ptp(Rr[:,0])/2
open_=(base+K['JawOpen'])[rim];ymid=np.interp(open_[:,0],[open_[open_[:,0].argmin(),0],open_[open_[:,0].argmax(),0]],[open_[open_[:,0].argmin(),1],open_[open_[:,0].argmax(),1]]);up=np.where(open_[:,1]>ymid,1.,-1.);xr=(Rr[:,0]-cx)/hw
dirn=np.stack([-xr*.25,up*np.clip(1-xr**2,0,1)**.8,0*xr],1);ns=14
TW=np.abs(mv[17039:21451]);sm3=lambda x,a,b:np.clip((x-a)/(b-a),0,1)**2*(3-2*np.clip((x-a)/(b-a),0,1))
def bag(P,j=0.):
    # leave the lips, then swing round OUTSIDE the teeth and gums before closing at the throat
    o=[];side=np.sign(xr)*np.abs(xr)**.7
    for s in np.linspace(0,1,ns):
        bk=6.6*s**1.05;ou=1.0*sm3(s,.03,.28)*(1-.3*s);wide=sm3(s,.04,.30);Q=P+dirn*np.array([0,1,0])*ou+np.array([0,0,-bk])-np.array([0,j*1.5*s,0])*(up<0)[:,None]
        Q[:,0]=Q[:,0]*(1-wide)+(cx+side*(3.25-.5*s))*wide;o.append(Q)
    return np.concatenate(o)
n=len(rim);bf=[]
for i in range(ns-1):
    for k in range(n): p,q=i*n+k,i*n+(k+1)%n;bf+=[[p,q,q+n],[p,q+n,p+n]]
cen=(ns-1)*n;bf+=[[cen+k,cen+(k+1)%n,cen+n//2] for k in range(n)]
fr=F[keep]
def inside(Q,P):
    # keep the lining under the skin, whatever the jaw does
    fn=np.cross(P[fr[:,1]]-P[fr[:,0]],P[fr[:,2]]-P[fr[:,0]]);N_=np.zeros_like(P)
    for q in range(3): np.add.at(N_,fr[:,q],fn)
    N_/=np.linalg.norm(N_,axis=1)[:,None]+1e-12;T_=cKDTree(P[u]);hit=0
    ramp=np.clip(np.repeat(np.linspace(0,1,ns),n)/.18,0,1)
    for _ in range(6):
        i=u[T_.query(Q)[1]];d=((Q-P[i])*N_[i]).sum(1);k=(d>-.45*ramp)&(ramp>.4)&(cKDTree(P[rim]).query(P[i])[0]>1.4);hit=max(hit,k.sum());Q=Q-(N_[i]*(d+.45*ramp)[:,None])*k[:,None]
    return Q,hit,k.sum()
B0,h0,l0=inside(bag(Rr),base);print('lining outside skin at rest',h0,'->',l0);Bk={}
for m in K:
    Q,h1,l1=inside(bag(Rr+kd[m][rim],1. if m=='JawOpen' else 0),base+kd[m]);Bk[m]=Q-B0
    if h1>h0: print('  ',m,h1,'->',l1)
# inner mouth
uu,mi=np.unique(fm,return_inverse=True);M0=mv[uu];MJ=mj[uu];tooth=(fm[:,0]>=17039).astype(int)
# strands
tr=cKDTree(base[u])
def follow(C,turn=False):
    r=C[:,0];d,i=tr.query(r,k=4);w=1/(d+.02);w/=w.sum(1)[:,None];o={}
    for m in K:
        s=(kd[m][u][i]*w[...,None]).sum(1);X=C+s[:,None]
        if turn:
            for q,e in enumerate(ey):
                k=(np.sign(r[:,0])==np.sign(e[0]));A=r[k]-e[:3];Bv=A+s[k];A/=np.linalg.norm(A,axis=1)[:,None];Bv/=np.linalg.norm(Bv,axis=1)[:,None];cr=np.cross(A,Bv);sn=np.linalg.norm(cr,axis=1);an=np.arctan2(sn,(A*Bv).sum(1));rv=cr/(sn[:,None]+1e-9)*an[:,None];of=(C-C[:,:1])[k];X[k]=(r[k]+s[k])[:,None]+np.stack([Ro.from_rotvec(rv).apply(of[:,j]) for j in range(C.shape[1])],1)
        o[m]=X-C
    return o
out=dict(names=np.array(list(K)),head=base[u],headf=inv.reshape(-1,3),headuv=uv[uf[used]],headk=np.stack([kd[m][u] for m in K]).astype(np.float32),bag=B0,bagf=np.array(bf),bagk=np.stack([Bk[m] for m in K]).astype(np.float32),mouth=M0,mouthf=mi.reshape(-1,3),mouthj=MJ,tooth=tooth,tongue=0,hair=S0['hair'],eyes=eyes,car=S0['car'],cams=S0['cams'])
for nme,C,t in(('brow',S0['brow'].astype(float),False),('lash',S0['lash'].astype(float),True)): f=follow(C,t);out[nme]=C.astype(np.float32);out[nme+'k']=np.stack([f[m] for m in K]).astype(np.float32)
np.savez_compressed('rig.npz',**out);print('head',len(u),'mouth',len(uu),'keys',len(K),{m:float(np.linalg.norm(kd[m],axis=1).max().round(2)) for m in K})
