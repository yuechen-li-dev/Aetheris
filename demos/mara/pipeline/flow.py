# which way the hair lies, read from the photos and carried onto the scalp
import numpy as np,cv2
from ov import *
from scipy.spatial import cKDTree
Z=np.load('l_head.npz');V=Z['v'];F=Z['f'];VN=Z['vn'];N5=np.load('fit5.npz')
cams={i+1:Z['cams'][i] for i in range(6)};cams.update({7:N5['h7'],8:N5['h8'],9:N5['h9'],10:N5['h10'],11:N5['h11']})
sc=scene(V,F)
def hit(c,px):
    o,d=rays(c,np.array(px,float));t=sc.run(o.astype(np.float32),d.astype(np.float32),query='DISTANCE');return o+d*t[:,None]
W=[hit(cams[k],[p])[0] for k,p in((9,(452,165)),(10,(745,180)),(7,(578,112)))];print('whorl from three photos',np.round(W,2));whorl=np.mean(W,0)
for k,p in((9,[(445,795),(372,775),(600,790),(690,600)]),(10,[(655,775),(745,770),(540,760),(440,600)]),(7,[(566,478),(490,470),(640,470)])): print('nape',k,hit(cams[k],p).round(1).tolist())
# scalp samples
c=V[F].mean(1);ok=(c[:,1]>151)&((c[:,1]>164)|(c[:,2]<7.5));S=np.nonzero(ok)[0];tr=V[F[S]];ar=np.linalg.norm(np.cross(tr[:,1]-tr[:,0],tr[:,2]-tr[:,0]),axis=1);rng=np.random.default_rng(1)
i=rng.choice(len(S),30000,p=ar/ar.sum());a=rng.random((30000,2));a=np.where(a.sum(1)[:,None]>1,1-a,a);X=tr[i,0]+(tr[i,1]-tr[i,0])*a[:,:1]+(tr[i,2]-tr[i,0])*a[:,1:]
N=VN[F[S[i]]].mean(1);N/=np.linalg.norm(N,axis=1)[:,None];X=X+N*.0
e1=np.cross(N,[.13,.2,.97]);e1/=np.linalg.norm(e1,axis=1)[:,None];e2=np.cross(N,e1)
T=np.zeros((len(X),2,2));dark=np.zeros(len(X));dw=np.zeros(len(X))+1e-6
for k,cm in cams.items():
    if k in(8,): continue
    g=cv2.imread(f'ref/{k}.jpg').astype(np.float32).mean(2)/255;lum=cv2.GaussianBlur(g,(0,0),9)
    h=g-cv2.GaussianBlur(g,(0,0),6);gx,gy=cv2.Sobel(h,5,1,0,ksize=3),cv2.Sobel(h,5,0,1,ksize=3);b=lambda q:cv2.GaussianBlur(q,(0,0),12);J=np.stack([b(gx*gx),b(gx*gy),b(gy*gy)],2)
    R=Ro.from_rotvec(cm[:3]);eye=R.inv().apply([0,0,1/cm[6]])+C0;d=eye-X;d/=np.linalg.norm(d,axis=1)[:,None];cz=(N*d).sum(1);P=X+N*.5;p=cam(cm,P);o=X+N*.08
    v=(cz>.25)&(p[:,0]>8)&(p[:,0]<1114)&(p[:,1]>8)&(p[:,1]<1394);occ=sc.run(o[v].astype(np.float32),d[v].astype(np.float32),query='OCCLUDED');v[v]=(occ==-1) if occ.min()<0 else occ==0
    ii=np.nonzero(v)[0];q=p[ii].astype(int);j=J[q[:,1],q[:,0]];l=lum[q[:,1],q[:,0]]
    tr_=j[:,0]+j[:,2];an=.5*np.arctan2(2*j[:,1],j[:,0]-j[:,2])+np.pi/2;coh=np.sqrt((j[:,0]-j[:,2])**2+4*j[:,1]**2)/(tr_+1e-9)
    E=1e-3;Ja=np.stack([(cam(cm,P[ii]+E*e[ii])-p[ii])/E for e in(e1,e2)],2);t=np.linalg.solve(Ja,np.stack([np.cos(an),np.sin(an)],1)[:,:,None])[:,:,0];t/=np.linalg.norm(t,axis=1)[:,None]
    w=coh**2*(l<.30)*(cz[ii]-.25)**1.5*(2. if k>6 else 1.);T[ii]+=t[:,:,None]*t[:,None,:]*w[:,None,None]
    wd=cz[ii]**3;dark[ii]+=np.clip((.42-lum[q[:,1],q[:,0]])/.14,0,1)*wd;dw[ii]+=wd
dark/=dw
# in 3D, smoothed along the scalp
E3=np.einsum('nia,nab,njb->nij',np.stack([e1,e2],2),T,np.stack([e1,e2],2));kd=cKDTree(X);ds,nb=kd.query(X,k=60);sw=np.exp(-(ds/.55)**2);E3=(E3[nb]*sw[...,None,None]).sum(1);wgt=np.trace(E3,axis1=1,axis2=2)
ev,evec=np.linalg.eigh(E3);D=evec[:,:,2];conf=(ev[:,2]-ev[:,1])/(ev[:,2]+1e-9)*np.clip(wgt/np.percentile(wgt,40),0,1)
# sign: away from the whorl, and downward low on the sides and back
pr=X-whorl;pr-=(pr*N).sum(1)[:,None]*N;pr/=np.linalg.norm(pr,axis=1)[:,None]+1e-9;dn=np.array([0,-1.,0])-(-N[:,1])[:,None]*N;dn/=np.linalg.norm(dn,axis=1)[:,None]+1e-9;lo=np.clip((165-X[:,1])/5,0,1)[:,None];pr=pr*(1-lo)+dn*lo
sg=np.sign((D*pr).sum(1));al=abs((D*pr).sum(1));D*=sg[:,None];print('agrees with simple guess (cos) median',np.median(al).round(2),'confident share',(conf>.4).mean().round(2))
# final field: photo direction where confident, simple guess elsewhere, then smooth
w=(conf*np.clip((al-.15)/.35,0,1))[:,None];sd=np.clip((abs(X[:,0])-4.8)/1.2,0,1)*np.clip((169-X[:,1])/3,0,1);sw_=.12+.75*sd   # sides: photos disagree, combing down and slightly back wins
bk_=dn+.25*(np.array([0,0,-1.])-(-N[:,2])[:,None]*N);pr=pr*(1-sd[:,None])+bk_*sd[:,None]
Q=D*w*(1-.55*sd[:,None])+pr*sw_[:,None]
for _ in range(5): Q=(Q[nb]*np.exp(-(ds/.45)**2)[...,None]).sum(1);Q-=(Q*N).sum(1)[:,None]*N;Q/=np.linalg.norm(Q,axis=1)[:,None]+1e-9
np.savez('flow.npz',X=X,N=N,D=Q,dark=dark,conf=conf,whorl=whorl)
# picture: combing lines over each photo
rows=[]
for k in(9,7,10,4,1,11):
    im=(cv2.imread(f'ref/{k}.jpg')*1.6).clip(0,255).astype(np.uint8);cm=cams[k];R=Ro.from_rotvec(cm[:3]);eye=R.inv().apply([0,0,1/cm[6]])+C0;d=eye-X;d/=np.linalg.norm(d,axis=1)[:,None];o=X+N*.08;v=((N*d).sum(1)>.15)&(dark>.4);occ=sc.run(o.astype(np.float32),d.astype(np.float32),query='OCCLUDED');v&=(occ==-1) if occ.min()<0 else occ==0
    s=np.nonzero(v)[0][::9 if k!=7 else 14];a=cam(cm,X[s]+N[s]*.5);b=cam(cm,X[s]+N[s]*.5+Q[s]*.55)
    for p,q in zip(a,b): cv2.line(im,tuple(p.astype(int)),tuple(q.astype(int)),(60,220,255),2);cv2.circle(im,tuple(p.astype(int)),3,(60,60,255),-1)
    if k==7: im=cv2.resize(im[0:560,330:790],(1122,1366));im=cv2.copyMakeBorder(im,0,36,0,0,0)
    rows.append(im[:1100])
cv2.imwrite('p.png',cv2.resize(np.vstack([np.hstack(rows[:3]),np.hstack(rows[3:])]),None,fx=.6,fy=.6,interpolation=3))
