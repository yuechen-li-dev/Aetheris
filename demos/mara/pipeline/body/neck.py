"""Seat the head on the body the way the photos show, and grow one smooth neck between them.

splice.py lines the two neck stumps up, which leaves the head too high and too far forward. This moves the body to the head
(the face, hair and eyes stay where they are) and re-solves the neck with bending stiffness, so it has no step."""
import numpy as np, scipy.sparse as sp, scipy.sparse.linalg as sl
B=dict(np.load('bodyA.npz'));H=np.load('../l_head.npz')['v'].astype(float);st=lambda a,b,t:np.clip((t-a)/(b-a),0,1)**2*(3-2*np.clip((t-a)/(b-a),0,1))
OFF=np.array([0,3.4,1.5]);V0=B.get('Vsplice',B['V']).astype(float);J0=B.get('Jsplice',B['J']);t0=B.get('trsplice',B['tr']);W=B['Vfit'].astype(float)
import sys;sys.path.insert(0,'..')
from mhr import si,sw,faces
dom=si[np.arange(len(si)),sw.argmax(1)];arm=np.isin(dom,list(range(39,74))+list(range(75,110)));rad=np.hypot(H[:,0],H[:,2]);y_=H[:,1]-.35*np.maximum(rad-7,0)
top=((y_>151.5)|((H[:,2]>6.8)&(H[:,1]>149.6)))&~arm
t=(st(133,138,V0[:,1])*st(12,7,abs(V0[:,0])))[:,None];U=V0*(1-t)+W*t+OFF                      # the fitted anatomy, without the pull towards the old seam
free=~top&~arm&(V0[:,1]>139.5)&(V0[:,1]<156)
F=faces;e=np.vstack([F[:,[0,1]],F[:,[1,2]],F[:,[2,0]]]);n=len(H);A=sp.coo_matrix((np.ones(2*len(e)),(np.r_[e[:,0],e[:,1]],np.r_[e[:,1],e[:,0]])),(n,n)).tocsr();A.data[:]=1;K=sp.diags(1/np.maximum(np.asarray(A.sum(1)).ravel(),1))@A-sp.eye(n)
d=np.where(top[:,None],H-U,0.);Q=(K.T@K).tocsr();f=np.nonzero(free)[0];c=np.nonzero(~free)[0];d[f]=sl.splu(Q[f][:,f].tocsc()).solve(-(Q[f][:,c]@d[c]))
V=U+d;V[top]=H[top]
# iron out the band around the old seam: least bending of the surface itself, mostly
jaw=((H[:,2]>7.8)&(H[:,1]>151.4))|((H[:,1]>154)&(H[:,2]>1.5));g=~arm&~jaw&(V0[:,1]>144.8)&(V0[:,1]<155.5)&(rad<11);f=np.nonzero(g)[0];c=np.nonzero(~g)[0];X=V.copy();X[f]=sl.splu(Q[f][:,f].tocsc()).solve(-(Q[f][:,c]@V[c]));V[f]=V[f]*.12+X[f]*.88
# the photos' neck is a little fuller front to back than the solve leaves it
cz=.6+OFF[2]*.4;k=(free|g);b=np.exp(-((V[:,1]-149)/3.6)**2)*st(9,5,abs(V[:,0]));V[k,2]+=(V[k,2]-cz)*.10*b[k];V[k,0]*=1+.08*b[k]
B.pop('bind',0);B.update(V=V,J=J0+OFF,tr=t0+OFF,Vsplice=V0,Jsplice=J0,trsplice=t0,Y0=V0[:,1],off=OFF);np.savez_compressed('bodyA.npz',**B)
print('free',free.sum(),'biggest bend',np.linalg.norm(d[free],axis=1).max().round(1),'height now',np.ptp(V[:,1]).round(1))
