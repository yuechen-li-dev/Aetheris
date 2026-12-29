from ov import *
import re,scipy.sparse as sp
from scipy.optimize import least_squares
A='external/mhr/assets0/';L=np.load(A+'lod0.npz');F=L['faces'];uv=L['texcoords'];uf=L['texcoord_faces'];b=L['base_shape'].astype(float);SH=L['shape_vectors']
E=re.findall(r'^\s+"(\w+)",',open('external/mhr/repo/mhr/face_expression.py').read(),re.M)[:72]
z2,z=np.load('fit2.npz'),np.load('fit4.npz');cs=list(z['cams'][:5])
ex=[n for n in E if n.startswith(('browLow','lipPress','lidTight','upperLidR','jawDrop','chinRaiser','outerBrow'))];ke=dict(zip(ex,z['k'][21:-1]));print({k:round(float(q),2) for k,q in ke.items()})
n=len(b);e=np.vstack([F[:,[0,1]],F[:,[1,2]],F[:,[2,0]]]);M=sp.coo_matrix((np.ones(len(e)),(e[:,0],e[:,1])),(n,n)).tocsr();M=((M+M.T)>0).astype(float);M=sp.diags(1/np.asarray(M.sum(1)).ravel())@M
d=z['v']-z2['v']
for _ in range(60): d=.5*d+.5*(M@d)
v=z2['v']+d
for nme in('browLowerer_L','browLowerer_R'): v-=.6*ke[nme]*SH[45+E.index(nme)]
for s_,cc_,rr_ in((1,[7.2,165.8,3.5],2.2),(-1,[7.2,165.8,3.5],2.2),(1,[5.7,164.8,9.2],1.1),(-1,[5.7,164.8,9.2],1.1)):
    w_=np.exp(-((v-np.array(cc_)*[s_,1,1])**2).sum(1)/rr_**2)[:,None]
    for _ in range(80): v=v+w_*.6*(M@v-v)
# eye caps: long triangles across the opening
t=b[F];el=np.linalg.norm(t-np.roll(t,1,1),axis=2).max(1);c=t.mean(1);dd=t-np.roll(t,1,1);ln_=np.linalg.norm(dd,axis=2);im_=ln_.argmax(1);vy=abs(dd[np.arange(len(dd)),im_,1])/ln_.max(1);cap=(el>.16)&(vy>.6)&(abs(c[:,1]-162.3)<.65)&(abs(abs(c[:,0])-3.2)<1.45)&(c[:,2]>10.3)&(ln_.min(1)<.5*el)
from scipy.sparse.csgraph import connected_components as CC
q0=np.nonzero(cap)[0];ee={};
for i in q0:
    for a_,b_ in ((0,1),(1,2),(2,0)): ee.setdefault(tuple(sorted((F[i,a_],F[i,b_]))),[]).append(i)
pr=np.array([x for x in ee.values() if len(x)==2]);G=sp.coo_matrix((np.ones(len(pr)),(pr[:,0],pr[:,1])),(len(F),)*2);lb=CC(G,False)[1];cap2=np.zeros(len(F),bool)
for s_ in(1,-1):
    m_=cap&(c[:,0]*s_>0);u_,n_=np.unique(lb[m_],return_counts=True);cap2|=lb==u_[n_.argmax()]
cap=cap2
print('cap',cap.sum(),c[cap].min(0),c[cap].max(0))
r=[]
eyes=[]
for s in(1,-1):
    k=cap&(c[:,0]*s>0);rim=np.unique(F[k]);P=v[rim];R0=1.21
    f=lambda q:np.linalg.norm(P-q,axis=1)-(R0+.015)
    q=least_squares(f,P.mean(0)-[0,0,.9]).x;print('eye',q.round(2),'rim resid',abs(f(q)).max().round(3),'rim n',len(rim));eyes.append((q,rim))
# back camera
sL,sR=np.load('side-90.npy'),np.load('side90.npy')
T=[sL[384,318],sL[545,315],sL[455,366],sR[384,580],sR[545,590],sR[455,543]];px=np.array([(248,458),(306,648),(228,500),(864,458),(806,648),(881,500)],float);X=v[F[T]].mean(1)
rv=lambda t:(Ro.from_euler('x',t)*Ro.from_euler('y',np.pi)).as_rotvec()
c6=least_squares(lambda q:np.r_[(cam(np.r_[rv(q[0]),q[1:],1/150],X)-px).ravel()/5,q[0]*10],[0,561,620,np.log(38)]).x;cs.append(z['cams'][5]);N5=np.load('fit5.npz');cs0=list(cs);cs+=[N5['h7'],N5['h9'],N5['h10'],N5['h8']];REF=[1,2,3,4,5,6,7,9,10,8]
W,H=2048,4096
UV=uv*[2*W,H]-.5;UV[:,1]=H-1-UV[:,1];idm=np.full((H,W),-1,np.int32);low=v[F][:,:,1].min(1)>118;use=np.nonzero(low&~cap&(uv[uf][:,:,0].max(1)<.5005))[0]
for i in use: cv2.fillConvexPoly(idm,(UV[uf[i]]*16).round().astype(np.int32),int(i),shift=4)
ys,xs=np.nonzero(idm>=0);ti=idm[ys,xs];a=UV[uf[ti]];q=np.stack([xs,ys],1).astype(float)
v0,v1,v2=a[:,1]-a[:,0],a[:,2]-a[:,0],q-a[:,0];den=v0[:,0]*v1[:,1]-v1[:,0]*v0[:,1];den[den==0]=1e-9;w1=(v2[:,0]*v1[:,1]-v1[:,0]*v2[:,1])/den;w2=(v0[:,0]*v2[:,1]-v2[:,0]*v0[:,1])/den;B=np.stack([1-w1-w2,w1,w2],1).clip(0,1);B/=B.sum(1)[:,None]
pn=np.cross(v[F][:,1]-v[F][:,0],v[F][:,2]-v[F][:,0]);vn=np.zeros_like(v)
for k in range(3): np.add.at(vn,F[:,k],pn)
vn/=np.linalg.norm(vn,axis=1)[:,None]+1e-12
Xp=(v[F[ti]]*B[...,None]).sum(1);Nn=(vn[F[ti]]*B[...,None]).sum(1);Nn/=np.linalg.norm(Nn,axis=1)[:,None]+1e-9;print('texels',len(ti))
sc=scene(v,F[~cap]);cols=[];ws=[]
for i in range(10):
    im=cv2.imread(f'ref/{REF[i]}.jpg').astype(np.float32)/255;p=cam(cs[i],Xp);R=Ro.from_rotvec(cs[i][:3]);eye=R.inv().apply([0,0,1/cs[i][6]])+C0;dv=eye-Xp;ln=np.linalg.norm(dv,axis=1);dv/=ln[:,None];cz=(Nn*dv).sum(1)
    k=(cz>.12)&(p[:,0]>3)&(p[:,0]<1118)&(p[:,1]>3)&(p[:,1]<1398);hit=np.zeros(len(k),bool);o=(Xp+Nn*.06)[k];hh=sc.run(o.astype(np.float32),dv[k].astype(np.float32),query='OCCLUDED');vis=k.copy();vis[k]=(hh==-1) if hh.min()<0 else hh==0
    col=cv2.remap(im,p[:,0].astype(np.float32).reshape(-1,1)[:32000*0+len(p)] if 0 else np.resize(p[:,0].astype(np.float32),(len(p)//4096+1,4096)),np.resize(p[:,1].astype(np.float32),(len(p)//4096+1,4096)),cv2.INTER_CUBIC).reshape(-1,3)[:len(p)]
    m_=(( im.max(2)-im.min(2)>.045)|(im.mean(2)<.29)).astype(np.uint8);m_=cv2.erode(cv2.morphologyEx(m_,cv2.MORPH_CLOSE,np.ones((9,9))),np.ones((13,13)));fg=m_[p[:,1].round().astype(int).clip(0,1401),p[:,0].round().astype(int).clip(0,1121)]>0
    dk=cv2.dilate(cv2.morphologyEx((im.max(2)<.27).astype(np.uint8),cv2.MORPH_OPEN,np.ones((15,15))),np.ones((41,41)))[p[:,1].round().astype(int).clip(0,1401),p[:,0].round().astype(int).clip(0,1121)]>0;fg&=~(dk&(Xp[:,1]<149))   # her top is not skin
    w=np.where(vis&fg,np.clip(cz-.12,0,1)**4,0)*[6,1,.8,1.5,1.5,1.5,4.,3.,3.,4.][i];ws.append(w.astype(np.float32));cols.append(col.astype(np.float32));del p,dv,o;print(i+1,'vis',vis.mean().round(2),'used',(w>0).mean().round(2),flush=True)
ws=np.array(ws,np.float32);cols=np.array(cols,np.float32)
NYs=Nn[:,1].astype(np.float32)
g=[np.ones(3)]
for i in range(1,6):
    ref=0 if i<5 else 4;k=(ws[ref]>.003)&(ws[i]>.003)&(cols[ref].mean(1)>.4)&(cols[i].mean(1)>.4);gg=np.median(cols[ref][k]*(g[ref])/cols[i][k],0) if k.sum()>500 else np.ones(3);g.append(gg);print('gain',i+1,gg.round(2),k.sum())
bl_=sum(ws[k][:,None]*cols[k]*g[k].astype(np.float32) for k in range(6));bw=ws[:6].sum(0)
for i in range(6,10):   # new photos are matched to what the first six already agree on
    k=(ws[i]>.003)&(bw>.003)&(Xp[:,1]<166)&(cols[i].mean(1)>.45);k[k]=(bl_[k]/bw[k][:,None]).mean(1)>.45;gg=np.median(bl_[k]/bw[k][:,None]/cols[i][k],0);g.append(gg);print('gain',REF[i],gg.round(2),k.sum())
del bl_,bw
cols*=np.array(g,np.float32)[:,None]
def toimg(x):
    o=np.zeros((H,W)+x.shape[1:],np.float32);o[ys,xs]=x;return o
NY=Nn[:,1].astype(np.float32);del Nn
# feather weights in texture space then blend
num=np.zeros((H,W,3),np.float32);dn=np.zeros((H,W),np.float32);V_=idm>=0
# body pose differs between photos: profile shots only colour the head and the side of the neck
yy_,zz_,ax_=Xp[:,1],Xp[:,2],abs(Xp[:,0]);body=np.clip((150.-yy_)/3,0,1);front_=np.clip((zz_+1.)/3,0,1)
for i in(3,4): ws[i]*=1-body*np.clip(np.clip((ax_-10.)/2,0,1)+front_*np.clip((ax_-6)/2,0,1),0,1)*.999
for i in(1,2): ws[i]*=1-body*.97
ws[0]*=1+body*front_*4
r_=lambda x,a,b:np.clip((x-a)/(b-a),0,1)
ws[5]*=1-r_(yy_,155,151)*.97                                        # the shaded back photo gives way to the flat one
ws[6]*=r_(yy_,156,151)
for i in(7,8): ws[i]*=r_(yy_,143,148)*r_(zz_,7,4)
ws[9]*=r_(NYs,-.05,-.35)*r_(yy_,146,149)*r_(yy_,159,157)*r_(zz_,13.5,11.5)
lown=np.zeros((H,W,3),np.float32);lowd=np.zeros((H,W),np.float32);hin=np.zeros((H,W,3),np.float32);NK=np.clip((154.-toimg(Xp[:,1].astype(np.float32)))/3,0,1)*V_
for i in range(10):
    w0=toimg(ws[i]);im_=toimg(cols[i]);dt=cv2.distanceTransform(((w0>0)|~V_).astype(np.uint8),cv2.DIST_L2,5);w=cv2.GaussianBlur(w0,(0,0),7)*(w0>0)*(np.clip(dt/72,0,1)**2+1e-5)
    wb=cv2.GaussianBlur(w,(0,0),30);lo=cv2.GaussianBlur(im_*w[...,None],(0,0),30)/np.maximum(wb,1e-9)[...,None];wl=cv2.GaussianBlur(wb,(0,0),45);lo=np.where((wb>1e-9)[...,None],lo,0);l2=cv2.GaussianBlur(lo*wb[...,None],(0,0),45)
    lown+=l2;lowd+=wl;hin+=(im_-lo)*w[...,None];num+=im_*w[...,None];dn+=w;del im_,lo,l2
two=lown/np.maximum(lowd,1e-9)[...,None]+hin/np.maximum(dn,1e-9)[...,None]
have=dn>1e-6;tex=np.where(have[...,None],num/np.maximum(dn,1e-9)[...,None]*(1-NK[...,None])+two*NK[...,None],0);del num,two,lown,hin,cols
def fill(im,m,it=9):
    im=im*m[...,None];pyr=[(im,m.astype(np.float32))]
    for _ in range(it): a,w=pyr[-1];pyr.append((cv2.resize(a,None,fx=.5,fy=.5,interpolation=cv2.INTER_AREA),cv2.resize(w,None,fx=.5,fy=.5,interpolation=cv2.INTER_AREA)))
    o=pyr[-1][0]/np.maximum(pyr[-1][1],1e-6)[...,None]
    for a,w in pyr[-2::-1]:
        o=cv2.resize(o,(a.shape[1],a.shape[0]));c_=a/np.maximum(w,1e-6)[...,None];ww=np.clip(w,0,1)[...,None];o=o*(1-ww)+c_*ww
    return o
print('no photo at all',(V_&~have).sum()/V_.sum())
# skin no photo saw: borrow the other side of her body, matched in tone, then blend across the join
flip=tex[:,::-1];hf_=have[:,::-1]&~have&V_;print('filled from the mirrored side',hf_.sum()/max(1,(V_&~have).sum()))
sm_=lambda im,m:cv2.GaussianBlur(im*m[...,None].astype(np.float32),(0,0),60)/np.maximum(cv2.GaussianBlur(m.astype(np.float32),(0,0),60),1e-3)[...,None]
low=fill(tex.astype(np.float32),have);fl=flip-sm_(flip,have[:,::-1])
core=cv2.erode(have.astype(np.uint8),np.ones((25,25)))>0;rest=fill(tex.astype(np.float32)*core[...,None],core|(have&~V_))
rest=cv2.GaussianBlur(rest,(0,0),9);cand=rest
# no photo and no mirrored side: carry real pores across from the best covered patch of her back
hp=tex-cv2.GaussianBlur(tex,(0,0),7);dd=cv2.distanceTransform(have.astype(np.uint8),cv2.DIST_L2,5)*(NK>.9);cy_,cx_=np.unravel_index(dd.argmax(),dd.shape);h_=int(min(200,dd.max()*.7));print('pore patch',cx_,cy_,h_)
t_=hp[cy_-h_:cy_+h_,cx_-h_:cx_+h_].clip(-.06,.06);t_=np.vstack([np.hstack([t_,t_[:,::-1]]),np.hstack([t_[::-1],t_[::-1,::-1]])]);t_=np.tile(t_,(H//t_.shape[0]+1,W//t_.shape[1]+1,1))[:H,:W]
mw=np.clip(cv2.distanceTransform(have[:,::-1].astype(np.uint8),cv2.DIST_L2,5)/64,0,1)[...,None]
cand=rest+(fl*.9*mw+t_*(1-mw)).astype(np.float32)
w_=np.clip(cv2.distanceTransform(have.astype(np.uint8),cv2.DIST_L2,5)/64,0,1)[...,None];yi_=toimg(Xp[:,1].astype(np.float32));nk=np.maximum(np.clip((153.-yi_)/3,0,1),np.clip((160.-yi_)/2,0,1)*np.clip((-toimg(NY)-.25)/.25,0,1)*np.clip((14.-toimg(Xp[:,2].astype(np.float32)))/2,0,1));nk=cv2.GaussianBlur(nk.astype(np.float32),(0,0),8)[...,None]*V_[...,None]
tex=np.where(have[...,None],tex*(1-nk)+nk*(tex*w_+cand*(1-w_)),np.where(V_[...,None],cand,low)).astype(np.float32);tex=fill(tex,V_);P_=np.zeros((H,W,3),np.float32);P_[ys,xs]=Xp
# inside of the lips: no closed-mouth photo shows it, so carry the lip colour inward, darkening
x0,x1,y0,y1=790,1258,2660,3015
un=cv2.morphologyEx((~have[y0:y1,x0:x1]).astype(np.uint8),cv2.MORPH_CLOSE,np.ones((41,41)));ct=max(cv2.findContours(un,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_NONE)[0],key=cv2.contourArea);un=cv2.drawContours(np.zeros_like(un),[ct],-1,1,-1);hv=cv2.erode(1-un,np.ones((11,11)));dl,lb=cv2.distanceTransformWithLabels(1-hv,cv2.DIST_L2,5,labelType=cv2.DIST_LABEL_PIXEL);sub=tex[y0:y1,x0:x1];tb=np.zeros((lb.max()+1,3),np.float32);tb[lb[hv>0]]=cv2.GaussianBlur(sub,(0,0),2)[hv>0]
near=cv2.GaussianBlur(tb[lb],(0,0),4)*(1-.35*np.clip(dl/90,0,1))[...,None];bx=np.zeros(hv.shape,np.float32);bx[12:-12,12:-12]=1;a_=np.clip(dl/3.5,0,1)*cv2.GaussianBlur(bx,(0,0),4);tex[y0:y1,x0:x1]=sub*(1-a_[...,None])+near*a_[...,None];print('mouth box',x0,x1,y0,y1,'filled',(dl>0).mean().round(2))
# take out half the shading the photos baked into neck, shoulders and back
bz=np.clip((153.-yi_)/4,0,1)*V_;ok_=(V_&(tex.mean(2)>.35)).astype(np.float32);LL=cv2.GaussianBlur(tex*ok_[...,None],(0,0),55)/np.maximum(cv2.GaussianBlur(ok_,(0,0),55),1e-3)[...,None];tg_=np.median(tex[(bz>.9)&(ok_>0)],0);print('skin target',tg_.round(2))
tex=tex*(1+((tg_/np.maximum(LL,.3))**.6-1).clip(-.25,.25)*cv2.GaussianBlur(bz,(0,0),10)[...,None]).astype(np.float32)
def lidmask():
    o=np.zeros((H,W),np.float32)
    for q_,rim_ in eyes:
        r_=v[rim_];cx,cy=r_[:,0].mean(),r_[:,1].mean();hw=np.ptp(r_[:,0])/2;x_=(P_[...,0]-cx)/(hw+.75);y_=(P_[...,1]-cy);yy=np.where(y_>0,y_/1.02,-y_/.85);o=np.maximum(o,np.clip((1.05-np.sqrt(x_**2+yy**2))/.3,0,1)*V_*np.clip((P_[...,2]-6.)/2.,0,1))   # only the front of the head
    return o
lm_=lidmask();wt=V_.astype(np.float32);wt=wt*np.clip((cv2.GaussianBlur(tex.mean(2),(0,0),2)-.22)/.12,.003,1);bl=cv2.GaussianBlur(tex*wt[...,None],(0,0),32)/np.maximum(cv2.GaussianBlur(wt,(0,0),32),1e-4)[...,None]
tex=tex*(1-lm_[...,None])+((bl*.62+np.array([.47,.55,.67],np.float32)*.30)+(tex-cv2.GaussianBlur(tex,(0,0),2))*.25)*lm_[...,None]
# painted fringe below the grown hairline
hb,hy=np.load('hl.npy');fr_=(abs(P_[...,0])<4)&(P_[...,2]>6)&(P_[...,1]>164.5)&V_;dl_=np.where(fr_,np.clip((np.interp(P_[...,0],hb,hy)+.15-P_[...,1])/.3,0,1),0).astype(np.float32);ok_=(V_&(tex.mean(2)>.47)&(P_[...,2]>6)).astype(np.float32);sf=cv2.GaussianBlur(tex*ok_[...,None],(0,0),40)/np.maximum(cv2.GaussianBlur(ok_,(0,0),40),1e-3)[...,None]
fq=cv2.GaussianBlur(dl_*cv2.dilate((tex.mean(2)<.47).astype(np.uint8),np.ones((25,25))),(0,0),5)[...,None];tex=tex*(1-fq)+(sf+t_*.8)*fq;print('fringe texels',(fq>.5).sum())
cv2.imwrite('l_skin.png',(tex.clip(0,1)*255).astype(np.uint8))
cv2.imwrite('skin_s.png',cv2.resize((tex.clip(0,1)*255).astype(np.uint8),(500,1000)))
np.savez('l_head.npz',v=v,f=F,cap=cap,uf=uf,uv=uv*[2,1],cams=np.array(cs0),e0=eyes[0][0],e1=eyes[1][0],r0=eyes[0][1],r1=eyes[1][1],vn=vn)
