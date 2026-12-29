import numpy as np,cv2,sys
from embreex.mesh_construction import TriangleMesh
from embreex import rtcore_scene as rs
from scipy.spatial.transform import Rotation as Ro
C0=np.array([0,160,0.])
def scene(v,f):
    sc=rs.EmbreeScene();TriangleMesh(sc,v[f].astype(np.float32));return sc
def rays(p,uv):
    # camera at rotated z=1/p6 ; pixel -> ray in model space
    d=1/p[6];s=np.exp(p[5]);R=Ro.from_rotvec(p[:3])
    x=(uv[:,0]-p[3])/s;y=-(uv[:,1]-p[4])/s
    o=np.tile([0,0,d],(len(uv),1)).astype(float);t=np.stack([x,y,np.zeros(len(x))],1);dr=t-o;dr/=np.linalg.norm(dr,axis=1)[:,None]
    Ri=R.inv();return Ri.apply(o)+C0,Ri.apply(dr)
def cam(p,X):
    r=Ro.from_rotvec(p[:3]).apply(X-C0);w=1/(1-r[:,2]*p[6]);sc=np.exp(p[5]);return np.stack([p[3]+sc*r[:,0]*w,p[4]-sc*r[:,1]*w],1)
def shade(v,f,p,st=3,W=1122,H=1402):
    u,w=np.meshgrid(np.arange(0,W,st),np.arange(0,H,st));uv=np.stack([u.ravel(),w.ravel()],1).astype(float)
    o,d=rays(p,uv);r=scene(v,f).run(o.astype(np.float32),d.astype(np.float32),query='INTERSECT')
    pn=np.cross(v[f][:,1]-v[f][:,0],v[f][:,2]-v[f][:,0]);vn=np.zeros_like(v)
    for k in range(3): np.add.at(vn,f[:,k],pn)
    vn/=np.linalg.norm(vn,axis=1)[:,None]+1e-12
    h=r>=0;n=np.zeros((len(r),3));n[h]=vn[f[r[h]]].mean(1);n=Ro.from_rotvec(p[:3]).apply(n);l=np.array([-.4,.5,.77]);g=np.clip(n@l,0,1)*200+40
    return np.where(h,g,0).reshape(u.shape),h.reshape(u.shape),r
if __name__=='__main__':
    z=np.load(sys.argv[1]);f=np.load('start.npz')['f'];rows=[]
    for i in range(5):
        im=cv2.imread(f'ref/{i+1}.png');g,h,_=shade(z['v'],f,z['cams'][i]);a=cv2.resize(im,(g.shape[1],g.shape[0]));b=cv2.cvtColor(g.astype(np.uint8),cv2.COLOR_GRAY2BGR);e=cv2.morphologyEx(h.astype(np.uint8),cv2.MORPH_GRADIENT,np.ones((3,3)))>0;m=a.copy();m[e]=(0,255,0);rows.append(np.vstack([m,b]))
    cv2.imwrite(sys.argv[2],np.hstack(rows))
