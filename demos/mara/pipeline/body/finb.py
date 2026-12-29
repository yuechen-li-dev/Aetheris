import numpy as np,cv2
from scipy.spatial import cKDTree
Z=np.load('bake2.npz');B=np.load('bodyA.npz');J=B['J'];out=Z['out'].astype(np.float32);oc=Z['oc'].astype(np.float32);C=Z['C'];A=Z['A'];Hd=Z['Hd'];ys,xs,P,N=Z['ys'].astype(int),Z['xs'].astype(int),Z['P0'],Z['N'].astype(np.float32);N0=4096
G=lambda a,s:cv2.GaussianBlur(a,(0,0),s);st=lambda a,b,t:np.clip((t-a)/(b-a),0,1)**2*(3-2*np.clip((t-a)/(b-a),0,1))
def img(v,d=0.): o=np.full((N0,N0)+v.shape[1:],d,np.float32);o[ys,xs]=v;return o
Y=img(P[:,1]);hd=cv2.imread('../l_skin.png').astype(np.float32)/255       # the bust's own bake: left half of the same layout
hv=np.zeros((N0,N0,3),np.float32);hv[:,:2048]=hd;xx=img(abs(P[:,0]));top=st(138.,143.5,Y-.0*xx)*A*(xx<15.5)*(1-Hd);top[:,2048:]=0
k=(top>.3)&(top<.9)&(hv.mean(2)>.4)&(out.mean(2)>.4);g=np.median(hv[k]/out[k],0);print('match to the head skin',g.round(2));out*=g
# broad shading out by half, skin only
S=(A&(C==0)).astype(np.float32);small=lambda a:cv2.resize(a,(1024,1024),interpolation=3);s4=small(S);L=G(small(out*S[...,None]),16)/np.maximum(G(s4,16),1e-3)[...,None];L=cv2.resize(L,(N0,N0));dm=sm_=None;arm_=img((abs(P[:,0])>9.5).astype(np.float32))*(Y>108);pw=cv2.resize(G(cv2.resize(arm_,(1024,1024),interpolation=3),12),(N0,N0));tg=np.median(out[(S>0)&(Y<128)],0);print('tone',tg.round(2));out*=np.clip((tg/np.maximum(L,.25))**(.5+.42*pw[...,None]),.72,1.45)
# hands: even tone, warmer knuckles, nails
idx=dict(index=(92,93,94,95),middle=(88,89,90,91),ring=(84,85,86,87),pinky=(80,81,82,83),thumb=(97,98,99,100));tint=np.ones((len(P),3),np.float32);nail=np.zeros(len(P),np.float32);h=Hd[ys,xs]
for sg,o_ in((1,0),(-1,-36)):
    j=lambda a:J[a+o_];w_=j(78);a=j(92)-j(80);m_=j(88)-w_;dor=np.cross(a,m_);dor/=np.linalg.norm(dor);dor*=np.sign(dor[0]*sg);k=np.nonzero(h&(np.sign(P[:,0])==sg))[0];X=P[k]
    for n_,q in idx.items():
        p3,p4=j(q[2]),j(q[3]);ax=p4-p3;ln=np.linalg.norm(ax);ax/=ln;dd=dor-(dor@ax)*ax
        if n_=='thumb': dd=np.cross(ax,dor)*sg;dd=dd*np.sign(dd@(j(92)-j(97)))*-1+dor*.6;dd-=(dd@ax)*ax
        dd/=np.linalg.norm(dd);sd=np.cross(ax,dd);r=X-p3;t=r@ax/ln;s=r@sd;u=N[k]@dd;hw=.44 if n_!='pinky' else .36;hw*=1.2 if n_=='thumb' else 1
        near=np.linalg.norm(r-np.clip(t,0,1.1)[:,None]*ax*ln,axis=1)<1.1;e=np.sqrt((s/hw)**2+((t-.78)/.40)**2);nail[k]=np.maximum(nail[k],near*st(1.05,.90,e)*(u>.25))
        for z_ in q[:3]:
            d2=np.linalg.norm(X-j(z_),axis=1);tint[k]*=1-np.array([.10,.10,.03],np.float32)*(np.exp(-(d2/.55)**2)*np.clip(N[k]@dor,0,1))[:,None]
    pal=st(.1,.7,-(N[k]@dor));tint[k]*=1+np.array([-.04,-.02,.03],np.float32)*pal[:,None]
hi=img(tint,1.);ni=G(img(nail),1.2)[...,None];out*=hi;out=out*(1-ni)+(out*.55+np.array([.62,.66,.80],np.float32)*.42)*ni
# into the head's own skin at the top, then pores where the photos are soft
hp=hv-G(hv,6);p0=hp[2218:2618,1407:1807].clip(-.05,.05);p0=np.vstack([np.hstack([p0,p0[:,::-1]]),np.hstack([p0[::-1],p0[::-1,::-1]])]);p0=np.tile(p0,(N0//800+1,N0//800+1,1))[:N0,:N0]
out=out+p0*.55*(1-top)[...,None];out=out*(1-top[...,None])+hv*top[...,None]
rng=np.random.default_rng(2);wv=G(rng.normal(size=(N0,N0)).astype(np.float32),.8);wv=wv/wv.std()*.010;oc=oc*1.02+wv[...,None]+(.006*np.sin(np.arange(N0)*2.1))[:,None,None].astype(np.float32)
unk=G(np.where((C>0)&~Z['ck'],1.,0.).astype(np.float32),5)*0+np.clip(cv2.GaussianBlur(np.where(Z['ck'],0,1).astype(np.float32),(0,0),10)*2-1,0,1);kc=(C>0)&Z['ck']&(Y>90)&(Y<100);mc=np.median(oc[kc],0);print('cloth',mc);unk=unk[...,None]*(C>0)[...,None];oc=oc*(1-unk)+(mc*.97+wv[...,None]*1.4)*unk
ln=np.exp(-((Y-86.18-1.35)/.07)**2)*(C>0);oc=oc*(1-.30*ln[...,None])*(1-.10*(np.clip((Y-86.18)/1.35,0,1)<1)*(C>0)*(Y<90))[...,None]
Ce=np.clip(G(C.astype(np.float32),1.1)*1.6-.3,0,1)[...,None]
sh=np.clip(G((C>0).astype(np.float32),9),0,1);out*=(1-.16*np.clip(sh*2,0,1)*(C==0))[...,None]                                  # a little contact shadow at the hems
f=out*(1-Ce)+oc*Ce
# past the seams
m=A.astype(np.uint8);d,l=cv2.distanceTransformWithLabels(1-m,cv2.DIST_L2,3,labelType=cv2.DIST_LABEL_PIXEL);yy,xy=np.nonzero(m);lut=np.zeros((l.max()+1,2),np.int32);lut[l[yy,xy]]=np.stack([yy,xy],1);b=(d>0)&(d<24);q=lut[l[b]];f[b]=f[q[:,0],q[:,1]];f[(d>=24)]=tg
f=f.clip(0,1);cv2.imwrite('body_skin.png',(f*255).astype(np.uint8));gr=f.mean(2);bp=.5+(gr-G(gr,10))*2.0*(1-Ce[...,0])+(gr-G(gr,5))*3.2*Ce[...,0]
bp=bp*(1-top)+top*np.pad(cv2.imread('../l_bump.png',0).astype(np.float32)/255,((0,0),(0,2048)),constant_values=.5);cl=Ce[...,0]
cv2.imwrite('body_bump.png',(np.dstack([cl,ni[...,0],bp.clip(0,1)])*255).astype(np.uint8));cv2.imwrite('../p.png',cv2.resize((f*255).astype(np.uint8),(1300,1300),interpolation=3))
