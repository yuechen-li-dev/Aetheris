# strands for the long style: each clump guide starts in the lock it grows from and may drift into a neighbouring lock on the way down
import numpy as np,json,os
from sit import sit
from scipy.spatial import cKDTree
Z=np.load('body/l_head_body.npz');V,F,VN=Z['v'],Z['f'],Z['vn'];s=dict(np.load('scalp.npz'));s['X']=sit(s['X']);kd=cKDTree(s['X']);rng=np.random.default_rng(31);sp=np.load('long_spines.npz')
b=open('long_lofts.bin','rb').read();n,T,A=np.frombuffer(b,'<i4',3);good=np.frombuffer(b,'<i4',n,12);G=np.frombuffer(b,'<f4',n*T*A*3,12+4*n).reshape(n,T,A,3).astype(float);C=G.mean(2);R=sp['R'][good];LEN=sp['length'][good]
sta=np.array([0,1.2,3.0,5.5,8.5,12,16,20,24,28,32.])/32.;al=(T-1)//10;tS=np.concatenate([sta[k]+(sta[k+1]-sta[k])*np.arange(al)/al for k in range(10)]+[[1.]])   # loft rows as a fraction of length
K=14;tK=(np.arange(K)/(K-1))**1.35
def at(M,t):                                                                                    # rows of M (.,T,...) at fractions t
    j=np.clip(np.searchsorted(tS,t,'right')-1,0,T-2);f=(t-tS[j])/(tS[j+1]-tS[j]);return j,f
jK,fK=at(None,tK);GK=G[:,jK]*(1-fK)[None,:,None,None]+G[:,jK+1]*fK[None,:,None,None];CK=GK.mean(2)
# roots
c=V[F].mean(1);reg=np.nonzero(kd.query(c)[0]<.25)[0];tr=V[F[reg]];ar=np.linalg.norm(np.cross(tr[:,1]-tr[:,0],tr[:,2]-tr[:,0]),axis=1);Q=200000;i=rng.choice(len(reg),Q,p=ar/ar.sum());a=rng.random((Q,2));a=np.where(a.sum(1)[:,None]>1,1-a,a);P=tr[i,0]+(tr[i,1]-tr[i,0])*a[:,:1]+(tr[i,2]-tr[i,0])*a[:,1:]
d,j=kd.query(P,k=6);w=1/(d+.03);w/=w.sum(1)[:,None];p=(s['p'][j]*w).sum(1);N=VN[F[reg[i]]].mean(1);N/=np.linalg.norm(N,axis=1)[:,None];k=(rng.random(Q)<p**1.2)&~((P[:,0]>0)&(((P[:,0]>6.85)&(P[:,2]>-1.)&(P[:,1]<166))));P,N,p=P[k][:80000],N[k][:80000],p[k][:80000];burn=(P[:,0]>0)&(P[:,2]>1.2)&(P[:,1]<164.1);print('strands',len(P),'swept-back sideburn',burn.sum())
o=rng.permutation(len(P));t=cKDTree(P);dead=burn.copy();seed=[]
for q in o:
    if not dead[q]: seed.append(q);dead[t.query_ball_point(P[q],.20)]=True
seed=np.array(seed);S=P[seed];m=len(S);side=np.where(S[:,0]>np.interp(S[:,2],[-2.9,9.5],[-.7,1.7]),1,-1)
# lock at the root: nearest on the same side of the parting
sdL=sp['sd'][good];dd=np.linalg.norm(S[:,None]-R[None],axis=2)+np.where((side[:,None]!=sdL[None])&(S[:,2:3]>-3),4.,0);A0=dd.argmin(1)
# where it may drift: locks that hang close to that one half way down
mid=CK[:,8];nb=cKDTree(mid).query(mid,k=9)[1];u=rng.random(m);B0=np.where(u<.36,nb[A0,rng.integers(1,9,m)],A0);start=rng.uniform(.10,.35,m);wB=np.clip((tK[None]-start[:,None])/.35,0,1);wB=wB*wB*(3-2*wB)*np.where(rng.random(m)<.06,rng.uniform(.3,.7,m),1)[:,None]
def ride(l,r,th):
    q=th.astype(int)%A;f=(th%1)[:,None,None];ring=GK[l][np.arange(m),:,q]*(1-f)+GK[l][np.arange(m),:,(q+1)%A]*f;return CK[l]+r[:,None,None]*(ring-CK[l])
rA,tA,rB,tB=rng.random(m)**.5,rng.random(m)*A,rng.random(m)**.5,rng.random(m)*A
# keep the root's own place inside its lock
r0=G[A0,1]-C[A0,1][:,None];tA=np.einsum('nij,nj->ni',r0/np.linalg.norm(r0,axis=2)[...,None],S-C[A0,1]).argmax(1)+rng.random(m)*.99
# finer strands inside each lock: seven gathering points, joined from a third of the way down
SR,ST=np.sqrt((np.arange(7)+.3)/7)[None]*rng.uniform(.8,1,(n,7)),rng.random((n,7))*A
def gather(l,r,th):
    w0=ride(l,r,th);best=None
    c_=np.stack([ride(l,SR[l,k],ST[l,k]) for k in range(7)],1);k=np.linalg.norm(c_[:,:,8]-w0[:,None,8],axis=2).argmin(1);c_=c_[np.arange(m),k];g_=(.80*np.clip((tK-.10)/.45,0,1)**.8)[None,:,None]*rng.uniform(.75,1.1,m)[:,None,None];return w0*(1-g_)+c_*g_
W=gather(A0,rA,tA)*(1-wB[...,None])+gather(B0,rB,tB)*wB[...,None]
e=np.clip(1-tK/.16,0,1)**1.5;W=W+(S-W[:,0])[:,None]*e[None,:,None]                                # settle from the skin into the lock
W[:,0]=S;print('guides',m,'in more than one lock',(B0!=A0).mean().round(2),'root spread at shared tips cm',end=' ')
tp=cKDTree(W[:,-1]).query(W[:,-1],k=9)[1][:,1:];print(np.median(np.linalg.norm(S[:,None]-S[tp],axis=2)).round(2))
# out of the skin
bk=V[:,1]>116;bt=cKDTree(V[bk]);BN=VN[bk];BV=V[bk]
for _ in range(2):
    dq,iq=bt.query(W[:,1:].reshape(-1,3));h=((W[:,1:].reshape(-1,3)-BV[iq])*BN[iq]).sum(1);W[:,1:]+=(BN[iq]*np.clip(.12-h,0,1.5)[:,None]).reshape(m,K-1,3)*(tK[1:]>.02)[None,:,None]
# how open to the light each point is: count the hair lying further out than it
fine=np.concatenate([W[:,:-1]*(1-f)+W[:,1:]*f for f in(0,.25,.5,.75)],1)[:,2:].reshape(-1,3);ft=cKDTree(fine);flat=W.reshape(-1,3);ax=np.stack([0*flat[:,0],np.clip(flat[:,1],148,163),0*flat[:,0]],1);out=flat-ax;out/=np.linalg.norm(out,axis=1)[:,None]+1e-9
cover=sum(ft.query_ball_point(flat+out*q,.55,return_length=True)*w for q,w in((.9,1.),(1.7,.8),(2.7,.6)));op=.30+.70*np.exp(-cover/np.percentile(cover,70));op=op.reshape(m,K)
nb_=cKDTree(flat).query(flat,k=12)[1];op=op.ravel()[nb_].mean(1).reshape(m,K);print('openness p10/50/90',np.percentile(op,[10,50,90]).round(2))
own=cKDTree(S).query(P)[1];sc=600;C0=np.array([0,160,0.]);q=lambda x:np.clip(np.round((x-C0)*sc),-32767,32767).astype(np.int16);hd=lambda n:f'MARA {n} v1'.ljust(16,'\n').encode()
ln=1-.22*rng.random(len(P))**2;baby=(p<.75)&(rng.random(len(P))<.55)|(rng.random(len(P))<.012);ln=np.where(baby,rng.uniform(.03,.13,len(P)),ln);ln=np.where(burn,rng.uniform(.035,.085,len(P)),ln);ln=np.where(burn&(P[:,1]<163.4),np.minimum(ln,np.clip((P[:,2]-5.0)/31,.012,1)),ln);fly=(rng.random(len(P))<.035)&~burn;print('baby hairs',baby.sum())
g=np.zeros(m,dtype=[('p','<i2',(K,3)),('a','<u2'),('b','<u2'),('w','u1',K),('z','u1',2),('o','u1',K)]);g['p']=q(W);g['a']=A0;g['b']=B0;g['o']=(op*255).round();g['w']=(wB*255).round();open('../web/data/long-guides.bin','wb').write(hd('lguides')+g.tobytes())
x=np.zeros(len(P),dtype=[('p','<i2',3),('c','<u2'),('l','u1'),('r','u1'),('pad','<u2')]);x['p']=q(P-N*.02);x['c']=own;x['l']=(ln*255).astype(np.uint8);x['r']=np.where(fly,rng.integers(250,256,len(P)),rng.integers(0,250,len(P)));open('../web/data/long-roots.bin','wb').write(hd('lroots')+x[rng.permutation(len(P))].tobytes())
open('../web/data/long-locks.bin','wb').write(hd('llocks')+q(CK).tobytes()+q(G).tobytes())
M=json.load(open('../web/data/mara.json'));M['long']=dict(strands=len(P),clumps=m,points=K,locks=int(n),along=int(T),around=int(A),seg=(LEN).round(2).tolist(),t=tK.round(4).tolist(),body=dict(y0=118,dy=1,z=.5,rows=int(sp['body'].shape[0]),cols=int(sp['body'].shape[1]),r=sp['body'].round(2).ravel().tolist()));json.dump(M,open('../web/data/mara.json','w'));print({f:os.path.getsize('../web/data/'+f) for f in os.listdir('../web/data') if 'long' in f},'record',g.itemsize)
