import numpy as np
from scipy.spatial import cKDTree
z=dict(np.load('../rig_bust.npz',allow_pickle=True));L=np.load('../l_head.npz');H=L['v'];B=np.load('bodyA.npz');V=B['V'];Y0=B['Y0'] if 'Y0' in B.files else V[:,1];h=z['head'];d,i=cKDTree(H).query(h);k=h[:,1]<160;print('match below 160',d[k].max())
h=h+np.where(k[:,None],(V-H)[i],0);z['head']=h;w=np.clip((Y0[i]-146.8)/3.2,0,1);w=w*w*(3-2*w);z['headk']=z['headk']*w[None,:,None];np.savez('../rig.npz',**z)
np.save('headidx.npy',i)
n=np.zeros_like(V);f=L['f'];pn=np.cross(V[f][:,1]-V[f][:,0],V[f][:,2]-V[f][:,0])
for a in range(3): np.add.at(n,f[:,a],pn)
n/=np.linalg.norm(n,axis=1)[:,None]+1e-12;q=dict(L);q['v']=V;q['vn']=n;np.savez('l_head_body.npz',**q)
