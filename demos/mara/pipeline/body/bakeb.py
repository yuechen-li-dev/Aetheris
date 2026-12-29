from fitb import *
B=np.load('bodyA.npz');V=B['V'];cs=B['cs'];S=lambda X:(B['sc']*(X-B['tr']))@B['Rb'].T;X_=S(V);N0=4096;UVp=uv*[N0,N0]-.5;UVp[:,1]=N0-1-UVp[:,1]
st=lambda a,b,t:np.clip((t-a)/(b-a),0,1)**2*(3-2*np.clip((t-a)/(b-a),0,1))
idm=np.full((N0,N0),-1,np.int32)
for i in range(len(uvf)): cv2.fillConvexPoly(idm,(UVp[uvf[i]]*16).round().astype(np.int32),int(i),shift=4)
ys,xs=np.nonzero(idm>=0);ti=idm[ys,xs];a=UVp[uvf[ti]];q=np.stack([xs,ys],1).astype(float)
v0,v1,v2=a[:,1]-a[:,0],a[:,2]-a[:,0],q-a[:,0];den=v0[:,0]*v1[:,1]-v1[:,0]*v0[:,1];den[den==0]=1e-9;w1=(v2[:,0]*v1[:,1]-v1[:,0]*v2[:,1])/den;w2=(v0[:,0]*v2[:,1]-v2[:,0]*v0[:,1])/den;BC=np.stack([1-w1-w2,w1,w2],1).clip(0,1).astype(np.float32);BC/=BC.sum(1)[:,None];del v0,v1,v2,a,q,w1,w2,den
vn=np.zeros_like(X_);pn=np.cross(X_[faces][:,1]-X_[faces][:,0],X_[faces][:,2]-X_[faces][:,0])
for k in range(3): np.add.at(vn,faces[:,k],pn)
vn/=np.linalg.norm(vn,axis=1)[:,None]+1e-9
yv=(V[faces[ti]][:,:,1]*BC).sum(1).astype(np.float32);sel=np.nonzero(yv<149.5)[0];print('body texels',len(sel))
ysel,xsel,tsel=ys[sel],xs[sel],ti[sel];bc=BC[sel];del BC
Xp=(X_[faces[tsel]]*bc[...,None]).sum(1).astype(np.float32);Nn=(vn[faces[tsel]]*bc[...,None]).sum(1);Nn/=np.linalg.norm(Nn,axis=1)[:,None]+1e-9;Nn=Nn.astype(np.float32);yb=yv[sel]
hand=np.isin(dom,list(range(42,65))+list(range(78,101)));arm=ARMV;isarm=arm[faces[tsel]].any(1);ishand=hand[faces[tsel]].any(1)
sA,sT=scene(X_,faces),scene(X_,faces[FNA]);num=np.zeros((len(sel),3),np.float32);dn=np.zeros(len(sel),np.float32);best=np.zeros(len(sel),np.float32)
def look(i):
    im=cv2.imread(f'b{i+1}.jpg').astype(np.float32)/255;p=camB(cs[i],Xp).astype(np.float32);r=Ro.from_euler('YXZ',[-cs[i][0],cs[i][1],cs[i][2]]).as_matrix();eye=np.array([0,0,1/PS])@r+C0;dv=(eye-Xp).astype(np.float32);dv/=np.linalg.norm(dv,axis=1)[:,None];cz=(Nn*dv).sum(1)
    k=(cz>.1)&(p[:,1]>4)&(p[:,1]<1531);
    if i in TP: k&=~isarm&(yb<136)
    oc=(sT if i in TP else sA).run((Xp+Nn*.25)[k],dv[k],query='OCCLUDED');vis=k.copy();vis[k]=(oc==-1) if oc.min()<0 else oc==0
    m=cv2.erode(CT[i][2],np.ones((7,7)));dt=np.clip(cv2.distanceTransform(m,cv2.DIST_L2,5)/14,0,1).astype(np.float32);smp=lambda I:cv2.remap(I,np.resize(p[:,0],(len(p)//4096+1,4096)),np.resize(p[:,1],(len(p)//4096+1,4096)),cv2.INTER_CUBIC if I.ndim==3 else cv2.INTER_LINEAR).reshape((-1,)+I.shape[2:])[:len(p)]
    return smp(im),np.where(vis,np.clip(cz-.1,0,1)**6*np.clip(smp(dt),0,1),0).astype(np.float32)
cloth=lambda c:np.clip((.50-c.max(1))/.08,0,1)*np.clip((.075-(c[:,2]-c[:,0]))/.03,0,1)
P0=(V[faces[tsel]]*bc[...,None]).sum(1).astype(np.float32);leg=yb<88+0*yb;SV={}
for i in(6,8,0,3): c,w=look(i);w=np.where(isarm,0,w)*(.35 if i in TP else 1);num[:,0]+=cloth(c)*w;dn+=w
vote=np.where(dn>1e-3,num[:,0]/np.maximum(dn,1e-6),np.nan);num[:]=0;dn[:]=0;ok=np.isfinite(vote)&~isarm
# one clean line per hem: height as a function of direction round the body
from scipy.ndimage import gaussian_filter1d,median_filter
NBn=120;zc=np.median(P0[(yb>95)&(yb<120)&~isarm,2]);th=np.arctan2(P0[:,0],P0[:,2]-zc);tb=((th+np.pi)/(2*np.pi)*NBn).astype(int)%NBn;gy=np.arange(60,146,.25);pr=np.full((NBn,len(gy)),np.nan)
yi=np.clip(((yb-60)/.25).round().astype(int),0,len(gy)-1);sm=np.bincount(tb[ok]*len(gy)+yi[ok],vote[ok],minlength=NBn*len(gy)).reshape(NBn,-1);ct=np.bincount(tb[ok]*len(gy)+yi[ok],minlength=NBn*len(gy)).reshape(NBn,-1)
sm=gaussian_filter1d(gaussian_filter1d(sm,1.2,axis=1),1.2,axis=0,mode='wrap')/np.maximum(gaussian_filter1d(gaussian_filter1d(ct.astype(float),1.2,axis=1),1.2,axis=0,mode='wrap'),1e-6);prof=np.nanmean(sm,0);on=prof>.5;ed=np.nonzero(np.diff(on.astype(int)))[0];print('hem heights',gy[ed].round(1))
seg=[(gy[a_],gy[b_]) for a_,b_ in zip(ed[:-1],ed[1:]) if on[a_+1] and gy[b_]-gy[a_]>5];(s0,s1),(t0,t1)=seg[0],seg[-1];lines={}
def line(y0,above,rng=7):   # height with fewest wrong votes either side
    k=(gy>y0-rng)&(gy<y0+rng);g=gy[k];q=sm[:,k];n=np.where(np.isfinite(q),q,.5);cum=lambda z:np.concatenate([np.zeros((NBn,1)),np.cumsum(z,1)],1)
    c1=cum(n if above else 1-n);c2=cum(1-n if above else n);cost=c1[:,:-1]+(c2[:,-1:]-c2[:,:-1]);y=g[cost.argmin(1)];y=median_filter(y,9,mode='wrap');y=gaussian_filter1d(y,3.,mode='wrap');f=y[(-np.arange(NBn)-1)%NBn];return (y+f)/2
LS=dict(shorts_top=line(s1,False),top_bottom=line(t0,True),top_top=line(t1,False))
# legs: hem round each thigh
hem={}
for sg in(1,-1):
    k0=(np.sign(P0[:,0])==sg)&ok&(yb<s0+9)&(yb>s0-9);cx,cz=np.median(P0[k0,0]),np.median(P0[k0,2]);t_=np.arctan2(sg*(P0[:,0]-cx),P0[:,2]-cz);b_=((t_+np.pi)/(2*np.pi)*48).astype(int)%48;y=np.full(48,np.nan)
    for q in range(48):
        k=k0&(b_==q)
        if k.sum()<200: continue
        g=np.arange(s0-8,s0+8,.25);h1=np.histogram(yb[k],bins=g,weights=vote[k])[0];h0=np.histogram(yb[k],bins=g,weights=1-vote[k])[0];y[q]=g[(np.r_[0,np.cumsum(h1)]+np.r_[h0.sum()-np.r_[0,np.cumsum(h0)]]).argmin()]
    g_=np.isfinite(y);y=np.interp(np.arange(48),np.nonzero(g_)[0],y[g_],period=48);hem[sg]=(cx,cz,gaussian_filter1d(median_filter(y,7,mode='wrap'),2.,mode='wrap'))
hy=(hem[1][2]+hem[-1][2])/2;print({k:(v.min().round(1),v.max().round(1)) for k,v in LS.items()},'thigh hem',hy.min().round(1),hy.max().round(1))
APY=np.percentile(yb[isarm&(abs(P0[:,0])<13.5)&(yb>118)],.5)
CRY=yb[(abs(P0[:,0])<.7)&(yb>75)].min();print('crotch',CRY)
def signed(X,new=True):   # >0 inside cloth, in cm from the nearest hem
    t=np.arctan2(X[:,0],X[:,2]-zc);u=(t+np.pi)/(2*np.pi)*NBn-.5;L=lambda n:np.interp(u,np.arange(-1,NBn+1),np.r_[LS[n][-1],LS[n],LS[n][0]]);y=X[:,1];sg=np.where(X[:,0]>=0,1.,-1.);cx=abs(hem[1][0]);cz=hem[1][1];tl=(np.arctan2(abs(X[:,0])-cx,X[:,2]-cz)+np.pi)/(2*np.pi)*48-.5;H_=np.interp(tl,np.arange(-1,49),np.r_[hy[-1],hy,hy[0]])
    wi=(np.exp(-((tl/48*2*np.pi-np.pi+np.pi/2)/1.1)**4) if new else 0*tl);H_=H_ if not new else 0*H_+CRY-1.6;sidew=np.exp(-((abs(t)-np.pi/2)/.55)**4);TT=L('top_top');TT=TT if not new else TT*(1-sidew)+np.minimum(TT,APY-.8)*sidew
    a_=np.minimum(TT-y,y-L('top_bottom'));b_=np.minimum(L('shorts_top')-y,y-H_);return np.maximum(a_,b_)
def near(i,grow):   # cloth in the photo, grown or shrunk by a few pixels
    im=cv2.imread(f'b{i+1}.jpg').astype(np.float32)/255;m=(cloth(im.reshape(-1,3)).reshape(im.shape[:2])>.5).astype(np.uint8);m=cv2.morphologyEx(m,cv2.MORPH_CLOSE,np.ones((7,7)));m=(cv2.dilate if grow else cv2.erode)(m,np.ones((9,9) if grow else (5,5))).astype(np.float32);p=camB(cs[i],Xp).astype(np.float32);R_=(len(p)//4096+1,4096);return cv2.remap(m,np.resize(p[:,0],R_),np.resize(p[:,1],R_),cv2.INTER_LINEAR).ravel()[:len(p)]
ax=isarm&(abs(P0[:,0])<13.5)&(yb>118);apy=np.percentile(yb[ax],.5);print('armpit',apy)
sd=np.where(isarm,-9.,signed(P0)).astype(np.float32);sd0=np.where(isarm,-9.,signed(P0,False));hiS=np.maximum(sd,sd0)<-.9;hiC=(sd>.1)&(sd0>np.where(yb<98,1.9,.1));isc=sd>0
ORD=[6,8,0,3,4,5,1,2,7,9];gain={6:np.ones(3)};W0={6:1.,8:1.,7:.5,9:.5,0:1.,3:1.,4:.35,5:.35,1:.35,2:.35}
for i in ORD:
    c,w=look(i);cl=cloth(c);w=w*np.where(isc,(cl>.6)&(near(i,False)>.6)&hiC,(cl<.15)&(near(i,True)<.1)&hiS&(c[:,2]-c[:,0]>.05))            # cloth colours cloth, skin colours skin
    if i in(7,9): w=np.where(isarm,w,0)
    if i in(4,5,1,2): w=np.where(isarm&(yb<118),w*1.2,w)
    if i!=6:
        k=(w>.02)&(dn>.02)&~ishand&~isc;gain[i]=np.clip(np.median((num[k]/dn[k,None])/np.maximum(c[k],.05),0),.9,1.08) if k.sum()>3000 else np.ones(3)
    c=c*gain[i].astype(np.float32);w=w*W0[i];num+=c*w[:,None];dn+=w;print(i+1,'seen',(w>0).mean().round(2),'gain',np.round(gain[i],2),flush=True)
pit=isarm|((abs(P0[:,0])>8.5)&(yb>124)&(yb<141));have=dn>np.where(pit,.006,1e-4);col=np.where(have[:,None],num/np.maximum(dn,1e-6)[:,None],0).astype(np.float32);print('covered',have.mean().round(3))
# --- atlas: spread, borrow the mirrored side, add pores, take out broad shading
img=np.zeros((N0,N0,3),np.float32);img[ysel,xsel]=col;mk=np.zeros((N0,N0),np.float32);mk[ysel,xsel]=have&~ishand;C=np.zeros((N0,N0),np.float32);C[ysel,xsel]=isc;A_=np.zeros((N0,N0),bool);A_[ysel,xsel]=True;Hd=np.zeros((N0,N0),bool);Hd[ysel,xsel]=ishand
np.savez('bake1.npz',sd=sd,LS=LS['shorts_top'],TB=LS['top_bottom'],TT=LS['top_top'],hy=hy,hx=abs(hem[1][0]),hz=hem[1][1],zc=zc)
def fill(im,m,it=10):
    pyr=[(im*m[...,None],m)]
    for _ in range(it): a,w=pyr[-1];pyr.append((cv2.resize(a,None,fx=.5,fy=.5,interpolation=3),cv2.resize(w,None,fx=.5,fy=.5,interpolation=3)))
    o=pyr[-1][0]/np.maximum(pyr[-1][1],1e-6)[...,None]
    for a,w in pyr[-2::-1]: o=cv2.resize(o,(a.shape[1],a.shape[0]));w1=np.clip(w,0,1)[...,None];o=o*(1-w1)+a/np.maximum(w,1e-6)[...,None]*w1
    return o
# mirrored partner by position on the body
from scipy.spatial import cKDTree
t3=cKDTree(P0[::7]);miss=np.nonzero(~have&~ishand)[0];cs_=np.arange(len(P0))[::7]
if 0: d,j=t3.query(P0[miss]*np.array([-1,1,1],np.float32),distance_upper_bound=.6);g=np.isfinite(d);j=cs_[np.where(g,j,0)];g&=have[j]&(isc[j]==isc[miss]);img[ysel[miss[g]],xsel[miss[g]]]=col[j[g]];mk[ysel[miss[g]],xsel[miss[g]]]=.6;print('mirrored',g.mean().round(2),'of',len(miss))
sk=mk*(1-C);ck=mk*C;dk=cv2.distanceTransform((cv2.GaussianBlur((sk>0).astype(np.float32),(0,0),2)>.5).astype(np.uint8),cv2.DIST_L2,5);SK=fill(img,np.where(dk>42,sk,0));CK=fill(img,ck)
f1_=cv2.GaussianBlur((sk>0).astype(np.float32),(0,0),6);f1_=np.clip(f1_*2-1,0,1);f1_=np.minimum(f1_,np.clip(cv2.distanceTransform((G9:=(cv2.GaussianBlur((sk>0).astype(np.float32),(0,0),2)>.5)).astype(np.uint8),cv2.DIST_L2,5)/45,0,1))[...,None];wr=np.clip(cv2.distanceTransform((~Hd).astype(np.uint8),cv2.DIST_L2,5)/110,0,1)[...,None];out=np.where((sk>0)[...,None],img*(f1_*wr)+SK*(1-f1_*wr),SK)
f2_=np.clip(cv2.GaussianBlur((ck>0).astype(np.float32),(0,0),6)*2-1,0,1)[...,None];oc=np.where((ck>0)[...,None],img*f2_+CK*(1-f2_),CK)
np.savez('bake2.npz',P0=P0.astype(np.float32),N=(Nn@B['Rb']).astype(np.float16),ys=ysel.astype(np.int16),xs=xsel.astype(np.int16),out=out.astype(np.float16),oc=oc.astype(np.float16),C=C.astype(np.uint8),A=A_,Hd=Hd,sk=(sk>0),ck=(ck>0))
v_=np.where(C[...,None]>0,oc,out)*A_[...,None];cv2.imwrite('atlas1.png',(v_.clip(0,1)*255).astype(np.uint8));cv2.imwrite('../p.png',cv2.resize((v_.clip(0,1)*255).astype(np.uint8),(1400,1400),interpolation=3))
