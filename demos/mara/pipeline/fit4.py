src=open('fit2.py').read();exec(src.split("ids=[0]+list")[0].replace("for i in range(5):\n    im=cv2","for i in range(6):\n    im=cv2"))
E3=np.load('fit3.npz');V=E3['v'].copy();cs=[c.copy() for c in E3['cams']]
rv=lambda t,r:(Ro.from_euler('z',r)*Ro.from_euler('x',t)*Ro.from_euler('y',np.pi)).as_rotvec()
Ylow=134
def links6(V,cs,maxpx,ang=.7,vs=range(6),low=None):
    out={}
    for i in vs:
        st=3;_,h,r=shade(V,F,cs[i],st);h=h.astype(np.uint8);r=r.reshape(h.shape);cc=max(cv2.findContours(h,cv2.RETR_EXTERNAL,cv2.CHAIN_APPROX_NONE)[0],key=len)[:,0];cc=cc[(cc[:,0]>1)&(cc[:,0]<h.shape[1]-2)&(cc[:,1]<h.shape[0]-3)][::3]
        T=r[cc[:,1],cc[:,0]];T=T[T>=0];c3=V[F[T]].mean(1);T=T[c3[:,1]>(low or Ylow)];p=cam(cs[i],V[F[T]].mean(1));c,n,hr,_=ref[i];tg=c+n*(hr*HAIR*np.exp(cs[i][5]))[:,None]
        a=np.roll(p,-3,0)-np.roll(p,3,0);pn=np.stack([a[:,1],-a[:,0]],1);pn/=np.linalg.norm(pn,axis=1)[:,None]+1e-9;d,j=cKDTree(tg).query(p);ok_=(d<maxpx)&(abs((pn*n[j]).sum(1))>ang);out[i]=(T[ok_],tg[j[ok_]],n[j[ok_]])
    return out
# --- back camera: ears plus the whole head outline, tilt no longer free to run away
ear=[(sL[384,318],(248,458)),(sL[545,315],(306,648)),(sL[455,366],(228,500)),(sR[384,580],(864,458)),(sR[545,590],(806,648)),(sR[455,543],(881,500))]
ET=np.array([e[0] for e in ear]);EP=np.array([e[1] for e in ear],float);q=np.array([-.1,0,561,620,np.log(42)]);mk=lambda q:np.r_[rv(q[0],q[1]),q[2:],1/150]
for it in range(8):
    T,tg,n=links6(V,{5:mk(q)},[120,90,70,60,50,45,40,40][it],.7,[5],149)[5];C=V[F[T]].mean(1);X=V[F[ET]].mean(1)
    q=least_squares(lambda q:np.r_[(cam(mk(q),X)-EP).ravel()/8,((cam(mk(q),C)-tg)*n).sum(1)/10,q[0]*7,q[1]*20,(q[4]-np.log(42.5))*12],q,loss='soft_l1').x
cs.append(mk(q));print('back camera tilt',np.degrees(q[0]).round(1),'roll',np.degrees(q[1]).round(1),'scale',np.exp(q[4]).round(1),'ears px',np.linalg.norm(cam(cs[5],X)-EP,axis=1).round())
# --- reshape skull, neck and shoulders to all six outlines; the face itself stays put
face=np.clip((V[:,2]-3.0)/3.0,0,1)*np.clip((V[:,1]-150.5)/2.5,0,1)*np.clip((168.5-V[:,1])/2,0,1);earz=np.clip((abs(V[:,0])-7.0)/.6,0,1)*(V[:,1]>153)*(V[:,1]<168)*np.clip((5-V[:,2])/2,0,1);move=(1-face)*(1-earz)
def err(V):
    o=[]
    for i,(T,t,n) in links6(V,cs,150,.5).items(): p=cam(cs[i],V[F[T]].mean(1));y=V[F[T]].mean(1)[:,1];e=abs(((p-t)*n).sum(1))/np.exp(cs[i][5]);o.append((np.median(e[y<152])if (y<152).any() else 0,np.percentile(e[y<152],90) if (y<152).any() else 0,np.median(e[y>168]) if (y>168).any() else 0))
    return np.array(o).round(2)
print('before, cm off per photo [neck median, neck p90, skull median]\n',err(V))
def jac(c,X):
    e=1e-3;f0=cam(c,X);return f0,np.stack([(cam(c,X+e*np.eye(3)[a])-f0)/e for a in range(3)],2)
for it in range(14):
    Ps,Ds,Ws=[],[],[]
    for i,(T,t,n) in links6(V,cs,[170,150,130,110,90,80,70,60,55,50,45,40,40,40][it],.55).items():
        C=V[F[T]].mean(1);k=(move[F[T]].mean(1)>.3);C,t,n=C[k],t[k],n[k];f0,Jc=jac(cs[i],C);e=((t-f0)*n).sum(1);j=np.einsum('nij,ni->nj',Jc,n);Ps.append(C);Ds.append(j*(e/((j**2).sum(1)+150))[:,None]);Ws.append(np.full(len(C),2.))
    a=V[(move<.02)&(V[:,1]>148)][::60];Ps.append(a);Ds.append(0*a);Ws.append(np.full(len(a),.05));a=V[(V[:,1]<118)&(V[:,1]>105)][::200];Ps.append(a);Ds.append(0*a);Ws.append(np.full(len(a),.05))
    P,Dd,W_=np.concatenate(Ps),np.concatenate(Ds),np.concatenate(Ws);_,qq=np.unique((P/.4).round(),axis=0,return_index=True);rb=RBFInterpolator(P[qq],Dd[qq]*.75,kernel='linear',smoothing=W_[qq]*6,degree=0);k=(V[:,1]>112)&(move>0);V[k]+=rb(V[k])*(move[k]*np.clip((V[k,1]-112)/10,0,1))[:,None]
print('after\n',err(V))
# smooth only what moved
import scipy.sparse as sp
nv=len(V);e=np.vstack([F[:,[0,1]],F[:,[1,2]],F[:,[2,0]]]);M=sp.coo_matrix((np.ones(len(e)),(e[:,0],e[:,1])),(nv,nv)).tocsr();M=((M+M.T)>0).astype(float);M=sp.diags(1/np.asarray(M.sum(1)).ravel())@M;d=V-E3['v']
for _ in range(80): d=.5*d+.5*(M@d)
V=E3['v']+d;print('smoothed\n',err(V),'biggest move',np.linalg.norm(d,axis=1).max().round(2));np.savez('fit4.npz',v=V,cams=np.array(cs),k=E3['k']);np.savez('ov_.npz',v=V,cams=np.array(cs))
rows=[]
for i in range(6):
    im=cv2.imread(f'ref/{i+1}.jpg');g,h,_=shade(V,F,cs[i]);a=cv2.resize(im,(g.shape[1],g.shape[0]));m=a.copy();m[cv2.morphologyEx(h.astype(np.uint8),cv2.MORPH_GRADIENT,np.ones((3,3)))>0]=(0,255,0);rows.append(np.vstack([m,cv2.cvtColor(g.astype(np.uint8),8)]))
cv2.imwrite('p.png',np.hstack(rows))
