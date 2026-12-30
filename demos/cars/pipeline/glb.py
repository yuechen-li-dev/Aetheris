import json,struct,numpy as np
def write(path,parts,mats,nodes=None,images=(),extra=None):
    """parts: name -> dict(P,N,T,mat[,uv]); nodes: list of dict(name,mesh|children,translation,rotation,scale)"""
    B=bytearray(); V=[]; A=[]
    def view(a,t=None):
        while len(B)%4: B.append(0)
        V.append(dict(buffer=0,byteOffset=len(B),byteLength=a.nbytes,**({'target':t} if t else {}))); B.extend(a.tobytes()); return len(V)-1
    def acc(a,ty,ct,t): 
        d=dict(bufferView=view(a,t),componentType=ct,count=len(a),type=ty)
        if ty=='VEC3' and t==34962: d.update(min=a.min(0).tolist(),max=a.max(0).tolist())
        A.append(d); return len(A)-1
    M=[];mi={}; names=[m['name'] for m in mats]
    for k,ps in parts.items():
        ps=ps if isinstance(ps,list) else [ps]; pr=[]
        for q in ps:
            if not len(q['T']): continue
            N=np.nan_to_num(q['N']); l=np.linalg.norm(N,axis=1); N=np.where((l>1e-6)[:,None],N/np.maximum(l,1e-6)[:,None],[0,1.,0])
            at=dict(POSITION=acc(q['P'].astype('<f4'),'VEC3',5126,34962),NORMAL=acc(N.astype('<f4'),'VEC3',5126,34962))
            if q.get('uv') is not None: at['TEXCOORD_0']=acc(q['uv'].astype('<f4'),'VEC2',5126,34962)
            big=len(q['P'])>65535; pr.append(dict(attributes=at,indices=acc(q['T'].reshape(-1).astype('<u4' if big else '<u2'),'SCALAR',5125 if big else 5123,34963),material=names.index(q['mat'])))
        mi[k]=len(M); M.append(dict(name=k,primitives=pr))
    im=[dict(bufferView=view(np.frombuffer(b,np.uint8)),mimeType=mt) for b,mt in images]
    nodes=nodes or [dict(name=k,mesh=k) for k in parts]; NN=[]
    for n in nodes: n=dict(n); n.update(mesh=mi[n['mesh']]) if 'mesh' in n else None; NN.append(n)
    kids={c for n in NN for c in n.get('children',[])}
    g=dict(asset=dict(version='2.0',generator='Aetheris demos/cars'),scene=0,scenes=[dict(nodes=[i for i in range(len(NN)) if i not in kids])],nodes=NN,meshes=M,materials=mats,accessors=A,bufferViews=V,buffers=[dict(byteLength=0)])
    if im: g.update(images=im,textures=[dict(source=i) for i in range(len(im))])
    ex=sorted({e for m in mats for e in m.get('extensions',{})}); 
    if ex: g['extensionsUsed']=ex
    while len(B)%4: B.append(0)
    g['buffers'][0]['byteLength']=len(B); j=json.dumps(g,separators=(',',':')).encode(); j+=b' '*(-len(j)%4)
    open(path,'wb').write(struct.pack('<III',0x46546C67,2,28+len(j)+len(B))+struct.pack('<II',len(j),0x4E4F534A)+j+struct.pack('<II',len(B),0x4E4942)+bytes(B))
