"""Evaluate Meta's Momentum Human Rig (Apache-2.0) in numpy. Centimetres, Y up, faces +Z."""
import numpy as np, zipfile, sys
import os;X=os.path.join(os.path.dirname(os.path.abspath(__file__)),'external/mhr/');sys.path.append(X+'repo')
D=X+'assets0/'
R=dict(np.load(D+'rig.npz',allow_pickle=False)); L=np.load(D+'lod0.npz',allow_pickle=False)
base=L['base_shape'];faces=L['faces'];si=L['skin_indices'];sw=L['skin_weights'];shapes=L['shape_vectors'];uv=L['texcoords'];uvf=L['texcoord_faces']
P=[str(s) for s in R['parameter_names']];J=[str(s) for s in R['joint_names']]
import re
E=re.findall(r'^\s+"(\w+)",',open(X+'repo/mhr/face_expression.py').read(),re.M)[:72]
def qm(a,b):
    x1,y1,z1,w1=a;x2,y2,z2,w2=b
    return np.array([w1*x2+x1*w2+y1*z2-z1*y2,w1*y2-x1*z2+y1*w2+z1*x2,w1*z2+x1*y2-y1*x2+z1*w2,w1*w2-x1*x2-y1*y2-z1*z2])
def rot(q,v):
    q=q/np.linalg.norm(q);c=np.cross(q[:3],v);return v+2*(q[3]*c+np.cross(q[:3],c))
def eul(e):
    r,p,y=e/2;cr,sr,cp,sp,cy,sy=np.cos(r),np.sin(r),np.cos(p),np.sin(p),np.cos(y),np.sin(y)
    return np.array([sr*cp*cy-cr*sp*sy,cr*sp*cy+sr*cp*sy,cr*cp*sy-sr*sp*cy,cr*cp*cy+sr*sp*sy])
def corr(j):
    e=j[2:,3:6].astype(float);cx,cy,cz=np.cos(e).T;sx,sy,sz=np.sin(e).T
    f=np.stack([cy*cz-1,cy*sz,-sy,sx*sy*cz-cx*sz,cx*cz+sx*sy*sz-1,sx*cy],1).ravel()
    i=R['0.sparse_indices'];h=np.zeros(3000);np.add.at(h,i[0],R['0.sparse_weight']*f[i[1]]);h=np.maximum(h,0)
    out=np.zeros(base.size,np.float32)
    with zipfile.ZipFile(D+'lod0.npz') as z,z.open('corrective_blendshapes.npy') as s:
        v=np.lib.format.read_magic(s);np.lib.format.read_array_header_1_0(s)
        n=base.size
        for k in range(0,3000,50):
            b=np.frombuffer(s.read(50*n*4),np.float32).reshape(50,n)
            if h[k:k+50].any(): out+=h[k:k+50].astype(np.float32)@b
    return out.reshape(-1,3)
def pose(identity={},params={},expr={},correct=True):
    c=np.zeros(117)
    for k,v in identity.items(): c[k]=v
    for k,v in expr.items():
        hit=[n for n in E if n==k or n.startswith(k+'_')]; assert hit,k
        for n in hit: c[45+E.index(n)]=v
    rest=base+np.tensordot(c.astype(np.float32),shapes,1)
    m=np.zeros(321)
    for k,v in params.items(): m[P.index(k)]=v
    jp=(R['parameter_transform']@m).reshape(-1,7)
    if correct and params: rest=rest+corr(jp)
    T=[];Q=[];S=[]
    for i,p in enumerate(R['joint_parents']):
        t=jp[i,:3]+R['joint_offsets'][i];q=qm(R['joint_prerotations'][i],eul(jp[i,3:6]));s=2.0**jp[i,6]
        if p>=0: t=T[p]+S[p]*rot(Q[p],t);q=qm(Q[p],q);s=S[p]*s
        T.append(t);Q.append(q/np.linalg.norm(q));S.append(s)
    out=np.zeros_like(rest,dtype=float);I=R['inverse_bind_pose']
    for j in range(127):
        mask=(si==j)&(sw>1e-5);w=(sw*mask).sum(1);k=np.nonzero(w)[0]
        if len(k)==0: continue
        a=I[j].astype(float);v=a[:3]+rot(a[3:7],a[7]*rest[k]);v=T[j]+rot(Q[j],S[j]*v);out[k]+=w[k,None]*v
    return out,np.array(T)
def dominant(): return si[np.arange(len(si)),sw.argmax(1)]
