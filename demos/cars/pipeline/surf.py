"""Master-surface body modelling: big smooth surfaces, blends with stated radii, curves cut into the result.

x runs nose to tail, y is the half width (the body is mirrored), z is up; metres.
Every surface is a function that is negative inside, so the whole body is one function and its
gradient is the exact shading normal, whatever the triangles are.
"""
import numpy as np
from scipy.interpolate import CubicSpline, make_interp_spline
from scipy.spatial import cKDTree

def curve(*pts, ends='natural'):
    """A fair curve through a few (station, value) points, straight beyond its ends."""
    p=np.array(pts,float); s=CubicSpline(p[:,0],p[:,1],bc_type=ends); a,b=p[0,0],p[-1,0]
    sa,sb=s(a,1),s(b,1)
    def f(t):
        t=np.asarray(t,float); c=np.clip(t,a,b)
        return s(c)+np.where(t<a,sa*(t-a),0)+np.where(t>b,sb*(t-b),0)
    return f

def smax(a,b,k):
    """Intersection with a curvature-continuous blend about k wide."""
    h=np.maximum(k-np.abs(a-b),0)/k
    return np.maximum(a,b)+h*h*h*k/6
def smin(a,b,k): return -smax(-a,-b,k)
def smooth(a,b,t):
    u=np.clip((t-a)/(b-a),0,1); return u*u*u*(u*(6*u-15)+10)

def unit(fn,eps=2e-3):
    """Turn 'height above a surface' into approximate distance, so blend widths mean millimetres."""
    def g(p):
        f=fn(p); n=grad(fn,p,eps); return f/np.linalg.norm(n,axis=-1)
    return g
def grad(fn,p,eps=5e-4):
    out=np.empty(p.shape)
    for i in range(3):
        d=np.zeros(3); d[i]=eps
        out[...,i]=(fn(p+d)-fn(p-d))/(2*eps)
    return out
def normals(fn,p,eps=5e-4):
    g=grad(fn,p,eps); return g/np.maximum(np.linalg.norm(g,axis=-1,keepdims=True),1e-12)
def settle(fn,p,n=6,limit=.02,fix_y=None):
    p=p.copy()
    for _ in range(n):
        f=fn(p); g=grad(fn,p); s=-f/np.maximum((g*g).sum(-1),1e-9)
        d=g*s[:,None]; l=np.linalg.norm(d,axis=1); d*=np.minimum(1,limit/np.maximum(l,1e-12))[:,None]
        if fix_y is not None: d[fix_y,1]=0
        p+=d
    return p

# ---- closed curves in a view -------------------------------------------------------------
def outline(pts,corner=None,n=700):
    """Closed curve through points. `corner` lists indices that stay sharp; without it the curve is smooth."""
    p=np.array(pts,float); p=p[np.linalg.norm(p-np.roll(p,1,0),axis=1)>1e-9]
    if not corner:
        q=np.vstack([p,p[:1]]); d=np.r_[0,np.cumsum(np.linalg.norm(np.diff(q,axis=0),axis=1)**.5)]
        return CubicSpline(d,q,bc_type='periodic')(np.linspace(0,d[-1],n,endpoint=False))
    c=sorted(corner); out=[]
    for i,a in enumerate(c):
        b=c[(i+1)%len(c)]; idx=[a]
        while idx[-1]!=b or len(idx)==1: idx.append((idx[-1]+1)%len(p))
        q=p[idx]; d=np.r_[0,np.cumsum(np.linalg.norm(np.diff(q,axis=0),axis=1)**.5)]
        m=max(8,n//len(c)); t=np.linspace(0,d[-1],m,endpoint=False)
        out.append(CubicSpline(d,q)(t) if len(q)>2 else q[0]+(q[1]-q[0])*(t/d[-1])[:,None])
    return np.vstack(out)
def rounded(poly,r,n=900):
    """Round every corner of a closed curve by opening and closing it with a disc of radius r."""
    lo,hi=poly.min(0)-3*r-.02,poly.max(0)+3*r+.02; h=max((hi-lo).max()/420,.0008)
    X,Y=np.meshgrid(np.arange(lo[0],hi[0],h),np.arange(lo[1],hi[1],h),indexing='ij')
    from scipy.ndimage import distance_transform_edt as D
    from skimage.measure import find_contours
    s=signed(poly,np.c_[X.ravel(),Y.ravel()]).reshape(X.shape)
    def off(s,d):   # signed distance after offsetting by d
        t=s-d; return np.where(t>0,D(t>0)*h,-D(t<=0)*h)
    a=signed_grid(s+r,h); b=signed_grid(a-2*r,h); c=signed_grid(b+r,h)
    k=max(find_contours(c,0),key=len)*h+lo
    return k[:-1]
def signed_grid(s,h):
    from skimage.measure import find_contours
    c=find_contours(s,0); pts=np.vstack(c); ii=np.indices(s.shape).reshape(2,-1).T
    d=cKDTree(pts).query(ii)[0].reshape(s.shape)*h
    return np.where(s>0,d,-d)
def signed(poly,q):
    """Signed distance in the view plane, negative inside."""
    a=poly; b=np.roll(poly,-1,0); t=cKDTree(np.vstack([a,(a+b)/2])); n=len(a)
    d,i=t.query(q,k=4); best=np.full(len(q),9e9)
    for j in range(4):
        for o in (0,-1):
            k=(i[:,j]%n+o)%n; A,B=a[k],b[k]; e=B-A; u=np.clip(((q-A)*e).sum(1)/np.maximum((e*e).sum(1),1e-18),0,1)
            best=np.minimum(best,np.linalg.norm(q-A-e*u[:,None],axis=1))
    from matplotlib.path import Path
    return np.where(Path(np.vstack([a,a[:1]])).contains_points(q),-best,best)

# ---- mesh ----------------------------------------------------------------------------------
def extract(fn,lo,hi,h,half=True):
    """Surface nets on the half body, then exact projection and two rounds of even-out on the surface."""
    ax=[np.arange(lo[i],hi[i]+h,h) for i in range(3)]; ax[1]=np.arange(-1.5*h,hi[1]+h,h) if half else ax[1]
    n=[len(a) for a in ax]; F=np.empty(n,np.float32)
    YZ=np.stack(np.meshgrid(ax[1],ax[2],indexing='ij'),-1).reshape(-1,2)
    for s in range(0,n[0],24):
        x=ax[0][s:s+24]; p=np.concatenate([np.repeat(x,len(YZ))[:,None],np.tile(YZ,(len(x),1))],1); p[:,1]=np.abs(p[:,1]) if half else p[:,1]
        F[s:s+24]=fn(p).reshape(len(x),n[1],n[2])
    S=F<0; m=[k-1 for k in n]; cnt=np.zeros(m,np.int8); acc=np.zeros(m+[3]); num=np.zeros(m)
    c=[(i,j,k) for i in(0,1) for j in(0,1) for k in(0,1)]; sl=lambda q:tuple(slice(q[i],n[i]-1+q[i]) for i in range(3))
    for a in c:
        for d in range(3):
            if a[d]: continue
            b=list(a); b[d]=1; A,B=F[sl(a)],F[sl(b)]; x=(A<0)!=(B<0)
            t=np.where(x,A/np.where(x,A-B,1),0); w=np.zeros(m+[3]); 
            for i in range(3): w[...,i]=a[i]
            w[...,d]+=t; acc+=w*x[...,None]; num+=x
    on=num>0; idx=np.full(m,-1); idx[on]=np.arange(on.sum()); ijk=np.argwhere(on)
    P=np.array([a[0] for a in ax])+(ijk+acc[on]/num[on][:,None])*h
    Q=[]
    for d in range(3):
        u,v=[(1,2),(2,0),(0,1)][d]
        s0=[slice(1,n[i]-1) for i in range(3)]; s0[d]=slice(0,n[d]-1); s1=list(s0); s1[d]=slice(1,n[d])
        x=np.argwhere(S[tuple(s0)]!=S[tuple(s1)]); 
        off=np.ones(3,int); off[d]=0; g=x+off
        q=[]
        for (du,dv) in ((-1,-1),(0,-1),(0,0),(-1,0)):
            e=g.copy(); e[:,u]+=du; e[:,v]+=dv; q.append(idx[e[:,0],e[:,1],e[:,2]])
        q=np.stack(q,1); fl=~S[g[:,0],g[:,1],g[:,2]]; q[fl]=q[fl][:,::-1]; Q.append(q)
    Q=np.vstack(Q); Q=Q[(Q>=0).all(1)][:,::-1]
    # keep the y>=0 half; the row that straddles the centre lands on it
    mid=(np.abs(P[:,1])<h*.55)&half; P[mid,1]=0
    Q=Q[(P[Q][:,:,1]>=-1e-9).all(1)] if half else Q; u,i=np.unique(Q,return_inverse=True); P=P[u]; Q=i.reshape(Q.shape)
    mid=(P[:,1]==0)&half; P=settle(fn,P,fix_y=mid)
    from scipy.sparse import coo_matrix
    e=np.vstack([Q[:,[0,1]],Q[:,[1,2]],Q[:,[2,3]],Q[:,[3,0]]]); e=np.vstack([e,e[:,::-1]]); A=coo_matrix((np.ones(len(e)),(e[:,0],e[:,1])),shape=(len(P),)*2).tocsr(); A.data[:]=1; deg=np.asarray(A.sum(1)).ravel()
    for _ in range(4):
        d=A@P/deg[:,None]-P; nn=normals(fn,P); d-=nn*(d*nn).sum(1,keepdims=True); d[mid,1]=0; P=settle(fn,P+.5*d,3,fix_y=mid)
    a=np.linalg.norm(P[Q[:,0]]-P[Q[:,2]],axis=1)<np.linalg.norm(P[Q[:,1]]-P[Q[:,3]],axis=1)
    T=np.where(a[:,None],Q[:,[0,1,2]],Q[:,[1,2,3]]),np.where(a[:,None],Q[:,[0,2,3]],Q[:,[1,3,0]])
    return P,np.vstack(T)[:,::-1]

def split(fn,P,T,g,lock=None,snap=.22):
    """Cut triangles along g=0 on the surface. Vertices close to the curve are slid onto it, so no slivers.
    Returns new P,T,lock and per-triangle side (True where g<0)."""
    lock=np.zeros(len(P),bool) if lock is None else lock.copy()
    G=g(P); G[np.abs(G)<2e-5]=0; e=np.vstack([T[:,[0,1]],T[:,[1,2]],T[:,[2,0]]]); L=np.linalg.norm(P[e[:,0]]-P[e[:,1]],axis=1)
    m=np.full(len(P),np.inf); np.minimum.at(m,e[:,0],L); np.minimum.at(m,e[:,1],L)
    near=np.where((np.abs(G)<3*m)&~lock&(G!=0)&np.isfinite(m))[0]
    if len(near):
        gg=grad(g,P[near]); nn=normals(fn,P[near]); gg-=nn*(gg*nn).sum(1,keepdims=True); l2=(gg*gg).sum(1); d=np.abs(G[near])/np.sqrt(np.maximum(l2,1e-9))
        mv=(d<snap*m[near])&(l2>.02); k=near[mv]; P=P.copy(); mid=P[k,1]==0; q=P[k]
        for _ in range(4):
            gq=grad(g,q); nq=normals(fn,q); gq-=nq*(gq*nq).sum(1,keepdims=True); gq[mid,1]=0
            q=q-gq*(g(q)/np.maximum((gq*gq).sum(1),1e-2))[:,None]; q=settle(fn,q,2,fix_y=mid)
        ok=np.linalg.norm(q-P[k],axis=1)<.6*m[k]; P[k[ok]]=q[ok]; G[k[ok]]=0; lock[k[ok]]=True
    s=np.sign(G).astype(int); a,b=s[T].min(1),s[T].max(1); cut=(a<0)&(b>0); keep=T[~cut]; C=T[cut]
    if len(C):
        E=np.vstack([C[:,[0,1]],C[:,[1,2]],C[:,[2,0]]]); x=s[E[:,0]]*s[E[:,1]]<0; Es=np.sort(E,1); U,inv=np.unique(Es[x],axis=0,return_inverse=True)
        A,B=P[U[:,0]],P[U[:,1]]; ga,gb=G[U[:,0]],G[U[:,1]]; t=(ga/(ga-gb))[:,None]; q=A+(B-A)*t; mid=(A[:,1]==0)&(B[:,1]==0)
        lo,hi=np.zeros(len(U)),np.ones(len(U))
        q=settle(fn,q,3,fix_y=mid)
        for _ in range(3):
            gq=grad(g,q); nq=normals(fn,q); gq-=nq*(gq*nq).sum(1,keepdims=True); gq[mid,1]=0
            st=gq*(g(q)/np.maximum((gq*gq).sum(1),1e-3))[:,None]; l=np.linalg.norm(st,axis=1); lim=.35*np.linalg.norm(A-B,axis=1); st*=np.minimum(1,lim/np.maximum(l,1e-12))[:,None]
            q=settle(fn,q-st,2,fix_y=mid)
        q0=A+(B-A)*t; far=np.linalg.norm(q-q0,axis=1)>.5*np.linalg.norm(A-B,axis=1); q[far]=q0[far]
        new=np.full(len(E),-1); new[x]=len(P)+inv.ravel(); n=len(C); m3=np.stack([new[:n],new[n:2*n],new[2*n:]],1); P=np.vstack([P,q]); G=np.r_[G,np.zeros(len(q))]; lock=np.r_[lock,np.ones(len(q),bool)]
        out=[]
        for r in range(3):
            i,j,k=r,(r+1)%3,(r+2)%3; ei,ej,ek=m3[:,i],m3[:,j],m3[:,k]       # edges ij, jk, ki
            one=(ei>=0)&(ek>=0)                                              # corner i alone
            c=C[one]; ea,ec=ei[one],ek[one]; out+= [np.c_[c[:,i],ea,ec]]
            d1=np.linalg.norm(P[ea]-P[c[:,k]],axis=1)<np.linalg.norm(P[ec]-P[c[:,j]],axis=1)
            out+=[np.where(d1[:,None],np.c_[ea,c[:,j],c[:,k]],np.c_[ea,c[:,j],ec]),np.where(d1[:,None],np.c_[ea,c[:,k],ec],np.c_[ec,c[:,j],c[:,k]])]
            two=(ei>=0)&(ek<0)&(ej<0); c=C[two]; out+=[np.c_[c[:,i],ei[two],c[:,k]],np.c_[ei[two],c[:,j],c[:,k]]]
        T=np.vstack([keep]+out)
    else: T=keep
    v=G[T]; w=np.where(np.abs(v).max(1)[:,None]>0,v,0); side=w.sum(1)<0
    return P,T,lock,side

def rim_edges(T):
    """Directed boundary edges of a triangle set, in the order its triangles use them."""
    e=np.vstack([T[:,[0,1]],T[:,[1,2]],T[:,[2,0]]]); n=e.max()+1
    k=e[:,0]*n+e[:,1]; r=e[:,1]*n+e[:,0]; return e[~np.isin(k,r)]
def flat(P,T):
    n=np.zeros_like(P); a=np.cross(P[T[:,1]]-P[T[:,0]],P[T[:,2]]-P[T[:,0]])
    for i in range(3): np.add.at(n,T[:,i],a)
    return n/np.maximum(np.linalg.norm(n,axis=1,keepdims=True),1e-12)
def wall(A,B,e):
    """Strip from boundary edges `e` of points A to matching points B, shaded smoothly along the edge."""
    u,i=np.unique(e,return_inverse=True); i=i.reshape(e.shape); n=len(u); P=np.vstack([A[u],B[u]])
    T=np.vstack([np.c_[i[:,1],i[:,0],i[:,0]+n],np.c_[i[:,1],i[:,0]+n,i[:,1]+n]]); return dict(P=P,T=T,N=flat(P,T))
def turned(profile,n=48,axis=1):
    """Revolve (radius, along) points about an axis; each segment keeps its own flat-in-profile shading unless nearly tangent."""
    pr=np.array(profile,float); a=np.linspace(0,2*np.pi,n,endpoint=False); out=[]
    seg=np.diff(pr,axis=0); L=np.linalg.norm(seg,axis=1); pr=np.vstack([pr[:1],pr[1:][L>1e-9]]); seg=np.diff(pr,axis=0); d=seg/np.linalg.norm(seg,axis=1)[:,None]; nn=np.c_[d[:,1],-d[:,0]]
    Ps,Ns,Ts=[],[],[]; b=0; o=[(1,2),(2,0),(0,1)][axis]
    for i in range(len(seg)):
        for j,k in ((i,i-1),(i+1,i+1)):
            m=nn[i]+(nn[k] if 0<=k<len(seg) and nn[k]@nn[i]>.8 else 0); m=m/np.linalg.norm(m)
            q=np.zeros((n,3)); w=np.zeros((n,3)); q[:,axis]=pr[j,1]; w[:,axis]=m[1]
            q[:,o[0]]=pr[j,0]*np.cos(a); q[:,o[1]]=pr[j,0]*np.sin(a); w[:,o[0]]=m[0]*np.cos(a); w[:,o[1]]=m[0]*np.sin(a); Ps.append(q); Ns.append(w)
        r=np.arange(n); s=(r+1)%n; t=[]
        if pr[i+1,0]>1e-9: t.append(np.c_[r,s+n,r+n])
        if pr[i,0]>1e-9: t.append(np.c_[r,s,s+n])
        Ts.append(np.vstack(t)+b); b+=2*n
    P,N,T=np.vstack(Ps),np.vstack(Ns),np.vstack(Ts); g=np.cross(P[T[:,1]]-P[T[:,0]],P[T[:,2]]-P[T[:,0]]); f=(g*N[T].sum(1)).sum(1)<0; T[f]=T[f][:,::-1]
    return dict(P=P,N=N,T=T)
def merge(*q):
    b=0; T=[]
    for m in q: T.append(m['T']+b); b+=len(m['P'])
    return dict(P=np.vstack([m['P'] for m in q]),N=np.vstack([m['N'] for m in q]),T=np.vstack(T))
def pick(P,N,T,mask):
    t=T[mask]; u,i=np.unique(t,return_inverse=True); return dict(P=P[u],N=N[u],T=i.reshape(-1,3))
def box(c,s,r):
    """Rounded box as a distance."""
    c,s=np.array(c),np.array(s)/2-r
    def f(p):
        q=np.abs(p-c)-s; return np.linalg.norm(np.maximum(q,0),axis=-1)+np.minimum(q.max(-1),0)-r
    return f
