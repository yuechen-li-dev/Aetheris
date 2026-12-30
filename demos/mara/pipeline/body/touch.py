"""How far do her hands sink into her body, per pose? Prints centimetres and the share of hand points inside."""
from poses import *
from embreex.rtcore_scene import EmbreeScene
from embreex.mesh_construction import TriangleMesh
g=np.load('graft.npz');Wm=np.zeros((len(V),127));np.add.at(Wm,(np.arange(len(V))[:,None],si),sw*(sw>1e-5));Wm/=Wm.sum(1)[:,None];body=~np.isin(dom,list(range(39,74))+list(range(75,110)));FB=faces[body[faces].all(1)]
def sink(m):
    D,t=delta(m);X=np.einsum('vj,jab,vb->va',Wm,D,V)+Wm@t;s=EmbreeScene();TriangleMesh(s,X[FB].astype(np.float32));o={}
    for k,n in((0,'l'),(1,'r')):
        q=np.nonzero((g['kind']==k)&(g['u']<-3))[0][::3];p=np.einsum('vj,jab,vb->va',g['w'][q],D,g['v'][q])+g['w'][q]@t;sd=np.array([1. if k==0 else -1.,.02,.03]);h=s.run(p.astype(np.float32),np.tile(sd,(len(p),1)).astype(np.float32),output=True);v=X[FB];nn=np.cross(v[:,1]-v[:,0],v[:,2]-v[:,0]);i=h['primID'];ins=(i>=0)&((nn[i]*sd).sum(1)>0);o[n]=(float(np.where(ins,h['tfar'],0).max().round(2)),float(ins.mean().round(3)))
    return o
if __name__=='__main__':
    for k,m in np.load('poses.npz').items(): print(k,sink(m))
