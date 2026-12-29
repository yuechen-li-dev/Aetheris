import numpy as np,cv2,scipy.sparse as sp
from scipy.sparse.csgraph import connected_components as CC
D='external/ict/FaceXModel/'
def obj(n):
    v,f=[],[]
    for l in open(D+n+'.obj'):
        if l[:2]=='v ':v.append([float(x) for x in l.split()[1:4]])
        elif l[:2]=='f ':
            q=[int(x.split('/')[0])-1 for x in l.split()[1:]];f+= [[q[0],q[i],q[i+1]] for i in range(1,len(q)-1)]
    return np.array(v),np.array(f)
v,f=obj('generic_neutral_mesh');j,_=obj('jawOpen');np.savez('ict.npz',v=v,f=f,j=j);print(v.shape,f.shape,v[:9409].min(0),v[:9409].max(0))
print('jaw max move',np.linalg.norm(j-v,axis=1).max())
for nm,a,b in (('socket',9409,14062),('gumtongue',14062,17039),('teeth',17039,21451)):
    k=((f>=a)&(f<b)).all(1);e=f[k];A=sp.coo_matrix((np.ones(len(e)*3),(e.ravel(),np.roll(e,1,1).ravel())),(len(v),)*2);n,l=CC(A,False);u,c=np.unique(l[np.unique(e)],return_counts=True);print(nm,'parts',len(u))
    for q in u[:60]:
        i=np.nonzero(l==q)[0];print('  ',len(i),v[i].min(0).round(2),v[i].max(0).round(2),'jaw',np.linalg.norm((j-v)[i],axis=1).mean().round(2),end=';') 
    print()
