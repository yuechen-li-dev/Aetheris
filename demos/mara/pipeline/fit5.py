src=open('fit2.py').read();exec(src.split("ids=[0]+list")[0].replace("for i in range(5):\n    im=cv2","for i in range(10):\n    im=cv2"))
Z=np.load('l_head.npz');V=Z['v'].copy();LB=np.load('lmB.npz')
nv=np.cross(V[F][:,1]-V[F][:,0],V[F][:,2]-V[F][:,0]);nv/=np.linalg.norm(nv,axis=1)[:,None]+1e-12
rv=lambda y,t,r:(Ro.from_euler('z',r)*Ro.from_euler('x',t)*Ro.from_euler('y',y)).as_rotvec()
mk=lambda q:np.r_[rv(*q[:3]),q[3:],1/150]
def links(c,i,maxpx,lo,hi,ang=.7):
    st=3;_,h,r=shade(V,F,c,st);h=h.astype(np.uint8);r=r.reshape(h.shape);o=max(cv2.findContours(h,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_NONE)[0],key=len)[:,0];o=o[(o[:,0]>1)&(o[:,0]<h.shape[1]-2)&(o[:,1]<h.shape[0]-3)&(o[:,1]>1)][::3]
    T=r[o[:,1],o[:,0]];T=T[T>=0];y=V[F[T]].mean(1)[:,1];T=T[(y>lo)&(y<hi)];p=cam(c,V[F[T]].mean(1));cc,n,hr,_=ref[i];tg=cc+n*(hr*HAIR*np.exp(c[5]))[:,None]
    a=np.roll(p,-3,0)-np.roll(p,3,0);pn=np.stack([a[:,1],-a[:,0]],1);pn/=np.linalg.norm(pn,axis=1)[:,None]+1e-9;d,j=cKDTree(tg).query(p);k=(d<maxpx)&(abs((pn*n[j]).sum(1))>ang);return T[k],tg[j[k]],n[j[k]]
sl=lambda a:[sL[p] if s=='L' else sR[p] for s,p in a]
EL=[('L',(384,318)),('L',(545,315)),('L',(455,366)),('L',(480,287))];ER=[('R',(384,580)),('R',(545,590)),('R',(455,543)),('R',(480,618))]
ears={7:(EL[:3]+ER[:3],[(384,284),(411,396),(373,318),(742,284),(712,396),(752,318)]),9:(ER,[(780,447),(762,643),(738,518),(787,554)]),10:(EL,[(334,424),(344,627),(391,502),(318,538)])}
y0={7:180,9:-135,10:135};out={}
def fit(i,q,ET,EP,lo,hi,its,wear,free):
    q0=q.copy()
    for m in its:
        T,tg,n=links(mk(q),i-1,m,lo,hi);C=V[F[T]].mean(1);X=V[F[ET]].mean(1)
        q=least_squares(lambda q:np.r_[(cam(mk(q),X)-EP).ravel()/8*wear,((cam(mk(q),C)-tg)*n).sum(1)/10,(q[:3]-q0[:3])*free,(q[5]-q0[5])*free*2],q,loss='soft_l1').x
    c=mk(q);T,tg,n=links(c,i-1,60,lo,hi);e=abs(((cam(c,V[F[T]].mean(1))-tg)*n).sum(1));print(i,'yaw tilt roll',np.degrees(q[:3]).round(1),'px/cm',np.exp(q[5]).round(1),'outline px',np.median(e).round(1),np.percentile(e,90).round(1),'n',len(e),'ears px',np.linalg.norm(cam(c,V[F[ET]].mean(1))-EP,axis=1).round());return q
for i in(7,9,10):
    ET=np.array(sl(ears[i][0]));EP=np.array(ears[i][1],float);best=None
    for dy in((0,) if i==7 else(-20,0,20)):
        q=np.array([np.radians(y0[i]+dy),0,0,561,480 if i!=7 else 300,np.log(47 if i!=7 else 27)]);X=V[F[ET]].mean(1);q=least_squares(lambda q:np.r_[(cam(mk(q),X)-EP).ravel()/8,q[1:3]*6,(q[5]-np.log(47 if i!=7 else 27))*8],q).x
        q=fit(i,q,ET,EP,154,185,[130,100,80,60,50,40,40,40],1.,2.);c=mk(q);T,tg,n=links(c,i-1,60,154,185);e=np.median(abs(((cam(c,V[F[T]].mean(1))-tg)*n).sum(1)))+np.linalg.norm(cam(c,V[F[ET]].mean(1))-EP,axis=1).mean()/4
        if best is None or e<best[0]: best=(e,q)
    out[f'h{i}']=mk(best[1]);print('  body');out[f'b{i}']=mk(fit(i,best[1],ET,EP,120,149,[150,120,100,80,60,50,40,40],.0,3.))
# frontal photos: landmarks; the open mouth also needs the jaw
names=['jawDrop','lipFunneler','upperLipRaiser_L','upperLipRaiser_R','lowerLipDepressor_L','lowerLipDepressor_R','lipStretcher_L','lipStretcher_R','browLowerer_L','browLowerer_R','lidTightener_L','lidTightener_R'];names=[n for n in names if n in E]+[n for n in E if n.startswith('lipFunn')];names=list(dict.fromkeys(names))
bary=lambda W:(W[F[TI]]*BC[:,:,None]).sum(1)
for i in(8,11):
    P=LB[str(i)][:468,:2];X=bary(V);use=ok&(np.linalg.norm(cam(np.load('fit4.npz')['cams'][0],X)-LM['1'][:468,:2],axis=1)<14);D=np.stack([bary(SH[45+E.index(n)].astype(float)) for n in names]);m=len(names) if i==11 else 0
    f=lambda x:np.r_[((cam(mk(x[:6]),X+np.tensordot(x[6:],D[:m],1) if m else X)-P)[use]/6).ravel(),x[6:]*1.5]
    x=least_squares(f,np.r_[0,-.3 if i==8 else 0,0,561,620,np.log(47),np.zeros(m)],loss='soft_l1').x;Xk=X+np.tensordot(x[6:],D[:m],1) if m else X;e=np.linalg.norm(cam(mk(x[:6]),Xk)-P,axis=1)[use]
    print(i,'yaw tilt roll',np.degrees(x[:3]).round(1),'px/cm',np.exp(x[5]).round(1),'landmarks px',np.median(e).round(1),np.percentile(e,90).round(1),dict(zip(names,x[6:].round(2))));out[f'h{i}']=mk(x[:6])
    if m: out['ex']=x[6:];out['exn']=np.array(names)
out['b8']=mk(fit(8,np.r_[0,0,0,out['h8'][3:6]],np.array(sl(EL)),np.zeros((4,2)),120,149,[150,120,100,80,60,50,40],.0,3.))
np.savez('fit5.npz',**out)
rows=[]
for k in('h7','b7','h9','b9','h10','b10','h8','b8','h11'):
    im=cv2.imread(f'ref/{k[1:]}.jpg');W_=V+(np.tensordot(out['ex'],np.stack([SH[45+E.index(n)] for n in names]),1) if k=='h11' else 0);g,h,_=shade(W_,F,out[k]);a=cv2.resize(im,(g.shape[1],g.shape[0]));a[cv2.morphologyEx(h.astype(np.uint8),cv2.MORPH_GRADIENT,np.ones((3,3)))>0]=(0,255,0);rows.append(np.vstack([a,cv2.cvtColor(g.astype(np.uint8),8)]))
cv2.imwrite('p.png',np.hstack(rows)[:,:])
