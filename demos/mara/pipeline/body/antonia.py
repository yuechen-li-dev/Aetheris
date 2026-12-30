"""Anatolia's hands and feet as data: quads, UVs and nails from the original Antonia Polygon 1.2 OBJ (CC BY 3.0), joints and
weights from the Aetheris gameplay body. Writes antonia_parts.npz (her left side only, centimetres, Y up, facing +Z)."""
import json,numpy as np,sys
d=json.load(open(sys.argv[1]));s=d['surface'];ids=np.array([int(v['id'].split(':')[-1]) for v in s['vertices']]);ax=lambda P:np.c_[-P[:,0],P[:,2],P[:,1]]/10
P=ax(np.array([[v['position'][k] for k in 'xyz'] for v in s['vertices']]));J=d['skeleton']['joints'];jp=ax(np.array([[j['globalBind']['translation'][k] for k in 'xyz'] for j in J]));nm=[j['kind'] for j in J]
W=np.zeros((len(P),len(J)))
for w in s['skinWeights']:
    for q in w['weights']: W[w['vertexIndex'],q['jointIndex']]=q['weight']
vt,f,ft,m=[],[],[],[];mat='';n=0
for l in open('../external/antonia/Antonia-1.2.obj',errors='replace'):
    t=l.split()
    if not t: continue
    if t[0]=='v': n+=1
    elif t[0]=='vt': vt.append([float(x) for x in t[1:3]])
    elif t[0]=='usemtl': mat=t[1]
    elif t[0]=='f': c=[x.split('/') for x in t[1:]];f.append([int(x[0])-1 for x in c]);ft.append([int(x[1])-1 for x in c]);m.append(mat)
f,ft,m,vt=map(np.array,(f,ft,m,vt));lk=np.full(n,-1);lk[ids]=np.arange(len(ids));keep=np.isin(m,['skin_ARMS','skin_LEGS','nailsFingers','nailsToes'])&(lk[f]>=0).all(1);F,T,M=lk[f[keep]],ft[keep],m[keep];c=P[F].mean(1);wr,an=jp[nm.index('LeftWrist')],jp[nm.index('LeftAnkle')]
arm=(c[:,0]>0)&(np.isin(M,['skin_ARMS','nailsFingers']))&((c-wr)@(wr-jp[nm.index('LeftElbow')])/np.linalg.norm(wr-jp[nm.index('LeftElbow')])>-12);leg=(c[:,0]>0)&np.isin(M,['skin_LEGS','nailsToes'])&(c[:,1]<an[1]+13)
out=dict(joints=jp,names=np.array(nm))
for k,g in(('hand',arm),('foot',leg)):
    u,i=np.unique(F[g],return_inverse=True);uu,ii=np.unique(T[g],return_inverse=True);out.update({k+'_v':P[u],k+'_f':i.reshape(-1,4),k+'_uv':vt[uu],k+'_t':ii.reshape(-1,4),k+'_nail':np.char.startswith(M[g],'nails'),k+'_w':W[u]});print(k,len(u),'points',g.sum(),'quads',out[k+'_nail'].sum(),'nail quads')
np.savez_compressed('antonia_parts.npz',**out)
