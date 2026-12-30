# grow the clump guides inside the Aetheris lofts, then plant strands on the skin
import numpy as np,json,os
from sit import sit
from scipy.spatial import cKDTree
Z=np.load('l_head.npz');V,F,VN=Z['v'],Z['f'],Z['vn'];s=np.load('scalp.npz');kd=cKDTree(s['X']);rng=np.random.default_rng(11)
b=open('lofts.bin','rb').read();n,T,A=np.frombuffer(b,'<i4',3);good=np.frombuffer(b,'<i4',n,12);G=np.frombuffer(b,'<f4',n*T*A*3,12+4*n).reshape(n,T,A,3).astype(float);C=G.mean(2)
c=V[F].mean(1);reg=np.nonzero(kd.query(c)[0]<.25)[0];tr=V[F[reg]];ar=np.linalg.norm(np.cross(tr[:,1]-tr[:,0],tr[:,2]-tr[:,0]),axis=1)
K=330000;i=rng.choice(len(reg),K,p=ar/ar.sum());a=rng.random((K,2));a=np.where(a.sum(1)[:,None]>1,1-a,a);R=tr[i,0]+(tr[i,1]-tr[i,0])*a[:,:1]+(tr[i,2]-tr[i,0])*a[:,1:]
d,j=kd.query(R,k=6);w=1/(d+.03);w/=w.sum(1)[:,None];p=(s['p'][j]*w).sum(1);N=VN[F[reg[i]]].mean(1);N/=np.linalg.norm(N,axis=1)[:,None]
k=rng.random(K)<p**1.2;R,N,p=R[k][:110000],N[k][:110000],p[k][:110000];print('strands',len(R))
def inlock(P):
    cand=cKDTree(C[:,0]).query(P,k=7)[1];best=np.full(len(P),9.);own2=np.zeros(len(P),int);b2=np.full(len(P),9.);t2=np.zeros(len(P));own=np.zeros(len(P),int);th=np.zeros(len(P))
    for q in range(7):
        l=cand[:,q];r0=G[l,0]-C[l,0][:,None];nn=np.cross(r0[:,0],r0[:,A//4]);nn/=np.linalg.norm(nn,axis=1)[:,None];x=r0[:,0]-(r0[:,0]*nn).sum(1)[:,None]*nn;x/=np.linalg.norm(x,axis=1)[:,None];y=np.cross(nn,x)
        v=P-C[l,0];an=np.arctan2((v*y).sum(1),(v*x).sum(1));ra=np.hypot((v*y).sum(1),(v*x).sum(1));ang=np.unwrap(np.arctan2(np.einsum('nij,nj->ni',r0,y),np.einsum('nij,nj->ni',r0,x)),axis=1)
        an=np.where(an<0,an+2*np.pi,an);rel=((an[:,None]-ang)%(2*np.pi));m=rel.argmin(1);m2=(m+1)%A;span=(ang[np.arange(len(P)),m2]-ang[np.arange(len(P)),m])%(2*np.pi);f=rel[np.arange(len(P)),m]/span
        rr=np.linalg.norm(r0[np.arange(len(P)),m]*(1-f)[:,None]+r0[np.arange(len(P)),m2]*f[:,None],axis=1);e=ra/rr;u=e<best;v2=~u&(e<b2);t2=np.where(u,th,np.where(v2,m+f,t2));own2=np.where(u,own,np.where(v2,l,own2));b2=np.where(u,best,np.where(v2,e,b2));best=np.where(u,e,best);own=np.where(u,l,own);th=np.where(u,m+f,th)
    return own,best,th,own2,b2,t2
o=rng.permutation(len(R));t=cKDTree(R);dead=np.zeros(len(R),bool);seed=[]
for q in o:
    if not dead[q]: seed.append(q);dead[t.query_ball_point(R[q],.17)]=True
seed=np.array(seed);S=R[seed];lk,r,th,lk2,r2,th2=inlock(S);print('clumps',len(S),'outside every lock',(r>1.15).mean().round(3))
def run(l,r,th):
    m=th.astype(int)%A;f=(th%1)[:,None,None];ring=G[l][np.arange(len(S)),:,m]*(1-f)+G[l][np.arange(len(S)),:,(m+1)%A]*f;Q=C[l]+np.minimum(r,1.3)[:,None,None]*(ring-C[l]);return Q+(S-Q[:,0])[:,None]
al=.5*np.clip(1-(r2-r)/.45,0,1)*(r2<2)*rng.uniform(.3,1,len(S));Q=run(lk,r,th)*(1-al[:,None,None])+run(lk2,r2,th2)*al[:,None,None]      # neighbours share the hairs on their border
# nothing may dip under the skin
for _ in range(2):
    d,j=kd.query(Q.reshape(-1,3));h=((Q.reshape(-1,3)-s['X'][j])*s['N'][j]).sum(1).reshape(Q.shape[:2]);tt=np.linspace(0,1,T);need=np.clip(.03+.10*tt[None]-h,0,1);Q+=(s['N'][j].reshape(Q.shape))*need[...,None]
u=np.linspace(0,1,T);B=np.stack([(1-u)**3,3*u*(1-u)**2,3*u*u*(1-u),u**3],1);cp=np.linalg.lstsq(B,Q.transpose(1,0,2).reshape(T,-1),rcond=None)[0].reshape(4,-1,3).transpose(1,0,2);print('bezier fit error cm',np.abs(np.einsum('ij,njk->nik',B,cp)-Q).max().round(3));cp+=(S-cp[:,0])[:,None]
own=cKDTree(S).query(R)[1];ln=rng.uniform(.72,1.05,len(R))*np.where(rng.random(len(R))<.03,1.18,1)*(.45+.55*p);C0=np.array([0,160,0.]);q=lambda x:np.clip(np.round((sit(x)-C0)*600),-32767,32767).astype(np.int16)
hd=lambda n:f'MARA {n} v1'.ljust(16,'\n').encode();open('../web/data/guides.bin','wb').write(hd('guides')+q(cp).tobytes())
x=np.zeros(len(R),dtype=[('p','<i2',3),('c','<u2'),('l','u1'),('r','u1'),('pad','<u2')]);x['p']=q(R-N*.02);x['c']=own;x['l']=(ln/1.6*255).astype(np.uint8);x['r']=rng.integers(0,256,len(R));x['pad']=lk[own];open('../web/data/roots.bin','wb').write(hd('roots')+x[rng.permutation(len(R))].tobytes())
open('../web/data/locks.bin','wb').write(hd('locks')+q(G).tobytes())
M=json.load(open('../web/data/mara.json'));M['hair']=dict(strands=len(R),clumps=len(S),locks=int(n),along=int(T),around=int(A));json.dump(M,open('../web/data/mara.json','w'));print({f:os.path.getsize('../web/data/'+f) for f in('guides.bin','roots.bin','locks.bin')})
