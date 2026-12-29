import sys;sys.path.insert(0,'.')
from mhr import *
from scipy.optimize import least_squares
from scipy.spatial.transform import Rotation as Ro
s=np.load('start.npz')['v'];L_=np.load('lm.npz')
c=L_['c'][:468]; S=.36/900*100
q=np.stack([(c[:,0]-450)*S,160-(c[:,1]-450)*S],1)     # cm on the start head
tri=s[faces];k=(tri[:,:,2].min(1)>0)&(tri[:,:,1].min(1)>145);fi=np.nonzero(k)[0];t=tri[k]
a,b,d=t[:,0,:2],t[:,1,:2],t[:,2,:2];den=(b[:,1]-d[:,1])*(a[:,0]-d[:,0])+(d[:,0]-b[:,0])*(a[:,1]-d[:,1]);den[den==0]=1e-12
TI=np.zeros(468,int);BC=np.zeros((468,3));ok=np.zeros(468,bool)
for i,p in enumerate(q):
    u=((b[:,1]-d[:,1])*(p[0]-d[:,0])+(d[:,0]-b[:,0])*(p[1]-d[:,1]))/den;v=((d[:,1]-a[:,1])*(p[0]-d[:,0])+(a[:,0]-d[:,0])*(p[1]-d[:,1]))/den;w=1-u-v
    h=np.nonzero((u>=-1e-6)&(v>=-1e-6)&(w>=-1e-6))[0]
    if len(h)==0: continue
    z=u[h]*t[h,0,2]+v[h]*t[h,1,2]+w[h]*t[h,2,2];j=h[z.argmax()];TI[i]=fi[j];BC[i]=u[j],v[j],w[j];ok[i]=True
print('tied',ok.sum())
bary=lambda V:(V[faces[TI]]*BC[:,:,None]).sum(1)
ids=[0,1,2]+list(range(20,40));ex=[E.index(n)+45 for n in E if n.startswith(('browLow','lipPress','lipTight','lidTight','upperLidR','jawDrop','jawThrust','chinRaiser','innerBrow','outerBrow'))]
cols=ids+ex;Bs=bary(base);D=np.stack([bary(shapes[k]) for k in cols])
nf=np.cross(s[faces][:,1]-s[faces][:,0],s[faces][:,2]-s[faces][:,0]);nf/=np.linalg.norm(nf,axis=1)[:,None]+1e-12;N=nf[TI]
views=['1','2','3','4','5'];yaw=[0,-40,-48,85,-80]
P2={v:L_[v][:468,:2] for v in views}
C0=np.array([0,160,0.])
def cam(p,X): # rotvec, tx,ty, log scale px/cm, 1/dist
    r=Ro.from_rotvec(p[:3]).apply(X-C0);w=1/(1-r[:,2]*p[6]);sc=np.exp(p[5])
    return np.stack([p[3]+sc*r[:,0]*w,p[4]-sc*r[:,1]*w],1)
x0=[]
for v,y in zip(views,yaw):
    m=P2[v].mean(0);x0+=[0,np.radians(-y if 0 else (y)),0,561,620,np.log(47),1/150]
x0=np.array(x0+[0]*len(cols));
for i,y in enumerate(yaw): x0[7*i+1]=np.radians(-y)
A=len(ids)
def unpack(x): return x[:35].reshape(5,7),x[35:]
def res(x,vis):
    cs,k=unpack(x);X=Bs+np.tensordot(k,D,1);o=[]
    for i,v in enumerate(views):
        e=(cam(cs[i],X)-P2[v])*vis[i][:,None]/6;o.append(e.ravel())
    return np.concatenate(o+[k[:3]*2,k[3:A]*1.2,k[A:]*6,(cs[:,6]-1/150)*3000,cs[:,2]*3])
def visw(x):
    cs,_=unpack(x);o=[]
    for i in range(5):
        n=Ro.from_rotvec(cs[i][:3]).apply(N);o.append(ok*np.clip((n[:,2]-.12)/.4,0,1))
    return o
x=x0
for sign in (1,):
    for it in range(4):
        vis=visw(x);r=least_squares(res,x,args=(vis,),loss='soft_l1' if it else 'linear',max_nfev=60);x=r.x
cs,k=unpack(x);X=Bs+np.tensordot(k,D,1);vis=visw(x)
for i,v in enumerate(views):
    e=np.linalg.norm(cam(cs[i],X)-P2[v],axis=1);w=vis[i]>.3;print(v,'yaw',np.degrees(cs[i][:3]).round(1),'px/cm',np.exp(cs[i][5]).round(1),'dist',(1/cs[i][6]).round(),'n',w.sum(),'median px',np.median(e[w]).round(1),'p95',np.percentile(e[w],95).round(1))
print('ident',dict(zip(ids,k[:A].round(2))));print('expr',{E[j-45]:round(float(q),2) for j,q in zip(ex,k[A:]) if abs(q)>.05})
co=np.zeros(117);co[cols]=k;V=base+np.tensordot(co.astype(np.float32),shapes,1)
np.savez('fit1.npz',v=V,cams=cs,co=co,TI=TI,BC=BC,ok=ok,vis=np.array(vis),C0=C0)
