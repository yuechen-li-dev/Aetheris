"""Write Mara as standard glTF: metres, +Y up, facing +Z, feet on y=0. One skinned character with 127 joints, 21 face shapes, eyes,
teeth, brows, lashes and hair. Reads only ../web/data, so it always matches the page.

    python3 release.py ../../../artifacts/local/demos/mara        # mara-venn-long-hair.glb and mara-venn-crop.glb"""
import json,struct,sys,io,os,numpy as np,cv2
from scipy.spatial import cKDTree
D='../web/data/';M=json.load(open(D+'mara.json'));B=M['body'];raw=lambda n:open(D+n,'rb').read()[16:];st=lambda a,b,t:np.clip((t-a)/(b-a),0,1)**2*(3-2*np.clip((t-a)/(b-a),0,1));unit=lambda a:a/np.maximum(np.linalg.norm(a,axis=-1,keepdims=True),1e-9)
def nrm(P,F):
    n=np.zeros_like(P);p=np.cross(P[F[:,1]]-P[F[:,0]],P[F[:,2]]-P[F[:,0]])
    for k in range(3): np.add.at(n,F[:,k],p)
    return unit(n)
# ---- skeleton, in the page's reference pose
quat=lambda q:np.array([[1-2*(q[1]**2+q[2]**2),2*(q[0]*q[1]-q[2]*q[3]),2*(q[0]*q[2]+q[1]*q[3])],[2*(q[0]*q[1]+q[2]*q[3]),1-2*(q[0]**2+q[2]**2),2*(q[1]*q[2]-q[0]*q[3])],[2*(q[0]*q[2]-q[1]*q[3]),2*(q[1]*q[2]+q[0]*q[3]),1-2*(q[0]**2+q[1]**2)]])
def eu(x,y,z): cx,sx,cy,sy,cz,sz=np.cos(x),np.sin(x),np.cos(y),np.sin(y),np.cos(z),np.sin(z);return np.array([[cy*cz,sx*sy*cz-cx*sz,cx*sy*cz+sx*sz],[cy*sz,sx*sy*sz+cx*cz,cx*sy*sz-sx*cz],[-sy,sx*cy,cx*cy]])
par=B['parents'];G=[]
for j,p in enumerate(par): L=quat(B['pre'][j])@eu(*B['eul'][j]);G.append(L if p<0 else G[p]@L)
Rb=np.array(B['Rb']);G=np.array([Rb.T@g for g in G]);J=np.array(B['joints']);NAMES=[str(s) for s in json.load(open('joint_names.json'))]
FLOOR=B['floor'];SC=1.7/(171.84-FLOOR);W=lambda P:(np.asarray(P,float)-[0,FLOOR,0])*SC
SEAT,NECK,HEAD=B['seat'],NAMES.index('c_neck'),NAMES.index('c_head');EYE=(NAMES.index('l_eye'),NAMES.index('r_eye'))
def rise(P): return np.clip((P[:,1]-1.1*np.maximum(0,abs(P[:,0])-5.5)-143.5)/11.5,0,1)      # none at the shoulders, all at the skull
def upper(P):   # joints and weights for anything that rides on the head and neck
    t=rise(P);a=st(0,.55,t);h=st(.45,1,t);w=np.stack([1-a,a*(1-h),a*h,0*t],1);return np.tile([SEAT,NECK,HEAD,0],(len(P),1)).astype(np.uint8),w
# ---- body
b=raw('body.bin');A=B['arrays'];rec=np.frombuffer(b,np.dtype([('p','<i2',3),('s','<i2'),('n','i1',4),('uv','<u2',2),('j','u1',4),('w','u1',4)]),B['count'],A['verts'][0]);bi=np.frombuffer(b,'<u4',A['index'][1],A['index'][0]).reshape(-1,3).astype(int)
bp=rec['p']*B['qp']+B['center'];bn=unit(rec['n'][:,:3].astype(float));bu=rec['uv']/65535;bj,bw=rec['j'].astype(int).copy(),rec['w']/255.
# the page turns the head by a rule; here the neck joints do it, so split the chest's share between them
uj,uw=upper(bp);cand=np.full((len(bp),7),-1);cw=np.zeros((len(bp),7));cand[:,:4]=bj;cw[:,:4]=bw;s=np.where(bj==SEAT,bw,0).sum(1);cw[:,:4][bj==SEAT]=0;cand[:,4:]=[SEAT,NECK,HEAD];cw[:,4:]=uw[:,:3]*s[:,None];o=np.argsort(-cw,1)[:,:4];bj=np.take_along_axis(cand,o,1);bw=np.take_along_axis(cw,o,1);bj[bw<=0]=0;bw/=bw.sum(1)[:,None]
# ---- head
f=raw('face.bin');arr=lambda n:np.frombuffer(f,np.dtype(M['arrays'][n][0]).newbyteorder('<'),M['arrays'][n][2],M['arrays'][n][1]);P=arr('pos').reshape(-1,3)*M['qp']+M['center'];rp=arr('rvp').astype(int);ru=arr('rvuv').reshape(-1,2)/65535;rm=arr('rvm');fi=arr('index').reshape(-1,3).astype(int);K=[(arr(f'ki{k}').astype(int),arr(f'kd{k}').reshape(-1,3)*M['qd']) for k in range(len(M['names']))]
PN=nrm(P[:M['surf']],arr('tris').reshape(-1,3).astype(int));PN=np.vstack([PN,np.tile([0,0,1.],(len(P)-len(PN),1))])
from sit import sit
sp=np.load('scalp.npz');tr=cKDTree(sit(sp['X']));dd,ii=tr.query(P,k=8);root=np.where(dd[:,0]<.5,(sp['p'][ii]/(dd+.05)).sum(1)/(1/(dd+.05)).sum(1),0)
def keys(ids):  # face shapes of the chosen points, stored sparsely
    lk=np.full(len(P),-1);o=[]
    order=np.argsort(ids,kind='stable');sid=ids[order]
    for i,d in K:
        a=np.searchsorted(sid,i);e=np.searchsorted(sid,i,'right');n=e-a;src=np.repeat(np.arange(len(i)),n);pos=np.concatenate([np.arange(x,y) for x,y in zip(a,e)]) if len(i) else np.zeros(0,int);v=order[pos];q=np.argsort(v);o.append((v[q],d[src][q]*SC) if len(v) else (np.array([0]),np.zeros((1,3))))
    return o
def head(kind,mat):
    t=fi[(rm[fi]==kind).all(1)];u,i=np.unique(t,return_inverse=True);ids=rp[u];p=P[ids];j,w=upper(p);d=dict(P=p,N=PN[ids],T=i.reshape(-1,3),uv=np.c_[ru[u,0],1-ru[u,1]],J=j,W=w,mat=mat,K=keys(ids))
    if kind==0: d['C']=1-np.array([.74,.80,.84])*np.clip(root[ids]*1.15,0,1)[:,None]
    return d
def ribbons(o,n,m,width,mat):
    ids=np.arange(o,o+n*m).reshape(n,m);p=P[ids];t=unit(np.gradient(p,axis=1));out=unit(p.mean(1)-[0,159,1])[:,None];s=unit(np.cross(t,out));r=(1-.85*np.linspace(0,1,m)**2)[None,:,None]*width/2;Q=np.stack([p-s*r,p+s*r],2).reshape(-1,3);k=np.arange(n*m*2).reshape(n,m,2);q=np.stack([k[:,:-1,0],k[:,:-1,1],k[:,1:,1],k[:,1:,0]],-1).reshape(-1,4);ii=np.repeat(ids.ravel(),2);j,w=upper(Q);return dict(P=Q,N=np.tile(unit(out*1.),(1,m,1)).repeat(2,1).reshape(-1,3),T=np.vstack([q[:,[0,1,2]],q[:,[0,2,3]]]),uv=np.zeros((len(Q),2)),J=j,W=w,mat=mat,K=keys(ii))
def ball(k):    # same raised cornea as the page; the iris is painted by angle from the gaze axis
    c,X,Y,Z=EYES[k];n,m=30,40;a=(np.arange(n+1)/n)**1.3*2.2;ph=np.arange(m+1)/m*2*np.pi;a_,p_=np.meshgrid(a,ph,indexing='ij');r=1.277+.09*np.clip(np.cos(np.minimum(a_/(np.pi/6),1)*np.pi/2),0,1)**1.4;q=np.stack([r*np.sin(a_)*np.cos(p_),r*np.sin(a_)*np.sin(p_),r*np.cos(a_)],-1).reshape(-1,3);i=np.arange((n+1)*(m+1)).reshape(n+1,m+1);t=np.stack([i[:-1,:-1],i[1:,:-1],i[1:,1:],i[:-1,1:]],-1).reshape(-1,4);T=np.vstack([t[:,[0,1,2]],t[:,[0,2,3]]]);N=nrm(q,T);fr=np.stack([X,Y,Z]);h=np.hypot(q[:,0],q[:,1]);inn=1-st(.455,.50,a_.ravel());th=a_.ravel()*(1-inn)+np.arctan2(h,1.075)*inn
    return dict(P=c+q@fr,N=unit(q)@fr,T=T,uv=np.c_[p_.ravel()/(2*np.pi),np.minimum(th/np.pi*1.6,.999)],J=np.tile([EYE[k],0,0,0],(len(q),1)),W=np.tile([1.,0,0,0],(len(q),1)),mat='Eye')
def curves(style):  # one line of points per clump, from the guides the page grows its strands on
    if style=='crop':
        c=np.frombuffer(raw('guides.bin'),'<i2').reshape(-1,4,3)/600+[0,160,0];t=np.linspace(0,1,5);b=np.stack([(1-t)**3,3*t*(1-t)**2,3*t*t*(1-t),t**3],1);return np.einsum('ij,njk->nik',b,c),.17,2
    m=M['long']['points'];g=np.frombuffer(raw('long-guides.bin'),np.dtype([('p','<i2',(m,3)),('a','<u2'),('b','<u2'),('w','u1',m),('z','u1',2),('o','u1',m)]));from scipy.interpolate import CubicSpline;t=(np.arange(m)/(m-1))**1.35;return CubicSpline(t,g['p']/600+[0,160,0],axis=1)(np.linspace(0,1,19)),.27,1
def hair(style):    # flat ribbons that follow the head, narrow to a tip, each cut from a different part of the streak texture
    p,width,copies=curves(style);n,m,_=p.shape;rng=np.random.default_rng(2);out=[]
    for c in range(copies):
        t=unit(np.gradient(p,axis=1));o=unit(p-np.array([0,161,.5]));low=np.clip((156-p[...,1])/8,0,1)[...,None];o=unit(o*(1-low)+unit((p-[0,0,-1.5])*[1,0,1])*low);o=unit(o-(o*t).sum(2,keepdims=True)*t);s_=np.cross(t,o);l=np.linspace(0,1,m)[None,:,None];a=rng.normal(0,.35,(n,1,1));s2=s_*np.cos(a)+o*np.sin(a);q=p+(s_*rng.normal(0,.5,(n,1,1))+o*rng.uniform(-.25,.15,(n,1,1)))*width*c*np.minimum(l*4+.35,1);w=width*rng.uniform(.75,1.25,(n,1,1))*(1-.82*l**2.2)/2
        Q=np.stack([q-s2*w,q+s2*w],2).reshape(-1,3);k=np.arange(n*m*2).reshape(n,m,2);f=np.stack([k[:,:-1,0],k[:,:-1,1],k[:,1:,1],k[:,1:,0]],-1).reshape(-1,4);T=np.vstack([f[:,[0,1,2]],f[:,[0,2,3]]]);N=np.stack([unit(o-s_*.45),unit(o+s_*.45)],2).reshape(-1,3);u0=rng.random((n,1))*.9;uv=np.stack([np.stack([np.broadcast_to(u0,(n,m)),np.broadcast_to(u0+.09,(n,m))],2),np.broadcast_to(l,(n,m,2))],-1).reshape(-1,2);col=np.repeat(rng.uniform(.62,1.12,n),m*2)*np.clip(.5+.75*np.broadcast_to(l,(n,m,2)).ravel(),0,1.1);j,ww=upper(Q);out.append(dict(P=Q,N=N,T=T,uv=uv,J=j,W=ww,C=np.clip(col,0,1)[:,None]*np.ones(3)))
    z=dict(mat='Hair');b=0;z['T']=np.vstack([q['T']+k*len(out[0]['P']) for k,q in enumerate(out)]);z.update({k:np.vstack([q[k] for q in out]) for k in('P','N','uv','J','W','C')});return z
# ---- textures
rd=lambda n,c=1:cv2.imread(D+n,c);jpg=lambda im,q=90:cv2.imencode('.jpg',im,[1,q])[1].tobytes()
def bump(h,k,s): h=cv2.resize(h,(s,s*h.shape[0]//h.shape[1]),interpolation=cv2.INTER_AREA).astype(np.float32)/255;dx,dy=cv2.Sobel(h,5,1,0,ksize=3)*k,cv2.Sobel(h,5,0,1,ksize=3)*k;n=unit(np.dstack([-dx,dy,np.ones_like(h)]));return jpg(((n[...,::-1]*.5+.5)*255).round().astype(np.uint8),92)
det=rd('bdetail.jpg');mask=cv2.resize(det,(1024,1024),interpolation=cv2.INTER_AREA).astype(np.float32)/255;rough=.50+.42*mask[...,0]-.24*mask[...,1]*(1-mask[...,0]);mr=jpg((np.dstack([0*rough,rough,np.ones_like(rough)])*255).astype(np.uint8),88)
from scipy.ndimage import gaussian_filter
rng=np.random.default_rng(4);z=np.repeat(rng.random((1,512)),512,0)+.6*gaussian_filter(rng.random((512,512)),(40,.7),mode='wrap')*6;z=gaussian_filter(z,(0,.8),mode='wrap');z=((z-z.min())/np.ptp(z)).astype(np.float32);hc=(np.array([24,34,50],np.float32)[None,None]*(.55+1.0*z[...,None])).clip(0,255).astype(np.uint8)
TEX=dict(body=jpg(cv2.resize(rd('bskin.jpg'),(4096,4096)),88),bodyn=bump(det[...,2],.6,2048),bodymr=mr,face=jpg(rd('skin.jpg'),92),facen=bump(rd('detail.jpg',0),.45,2048),eye=open(D+'eye.jpg','rb').read(),hair=jpg(hc,90),hairn=bump((z*255).astype(np.uint8),.8,512))
T_=lambda n:dict(index=list(TEX).index(n));pb=lambda c=(1,1,1),r=.5,t=None,m=0,mr=None:{**dict(baseColorFactor=[*c,1],metallicFactor=m,roughnessFactor=r),**({'baseColorTexture':T_(t)} if t else {}),**({'metallicRoughnessTexture':T_(mr)} if mr else {})}
MATS=[dict(name='Body',pbrMetallicRoughness=pb(r=1,t='body',mr='bodymr'),normalTexture=T_('bodyn')),dict(name='Face',pbrMetallicRoughness=pb(r=.5,t='face'),normalTexture=T_('facen')),dict(name='Gum',pbrMetallicRoughness=pb((.36,.09,.08),.35)),dict(name='Teeth',pbrMetallicRoughness=pb((.72,.66,.56),.25)),dict(name='Lining',pbrMetallicRoughness=pb((.10,.02,.02),.5),doubleSided=True),dict(name='Caruncle',pbrMetallicRoughness=pb((.55,.22,.18),.3)),dict(name='Eye',pbrMetallicRoughness=pb(r=.06,t='eye')),dict(name='Lashes',pbrMetallicRoughness=pb((.012,.009,.008),1),doubleSided=True),dict(name='Brows',pbrMetallicRoughness=pb((.035,.022,.015),.95),doubleSided=True),dict(name='Hair',pbrMetallicRoughness=pb(r=.48,t='hair'),normalTexture=T_('hairn'),doubleSided=True)]
def write(path,parts,title):
    buf=bytearray();V=[];Ac=[]
    def view(a,t=None):
        while len(buf)%4: buf.append(0)
        a=a if isinstance(a,(bytes,bytearray)) else np.ascontiguousarray(a).tobytes();V.append(dict(buffer=0,byteOffset=len(buf),byteLength=len(a),**({'target':t} if t else {})));buf.extend(a);return len(V)-1
    def acc(a,ty,ct,t=None,**k): Ac.append(dict(bufferView=view(a,t),componentType=ct,count=len(a),type=ty,**k));return len(Ac)-1
    mm=lambda a:dict(min=a.min(0).tolist(),max=a.max(0).tolist());mn=[m['name'] for m in MATS];meshes=[];nodes=[];tris=0
    for name,ps in parts:
        pr=[]
        for q in ps:
            p=W(q['P']).astype('<f4');w=np.round(q['W']*255).astype(int);w[:,0]+=255-w.sum(1);jj=np.where(w>0,q['J'],0);T=q['T'];ar=np.linalg.norm(np.cross(p[T[:,1]]-p[T[:,0]],p[T[:,2]]-p[T[:,0]]),axis=1);T=T[ar>1e-12];nn=unit(q['N']);nn[np.linalg.norm(nn,axis=1)<.5]=[0,1,0];tris+=len(T);at=dict(POSITION=acc(p,'VEC3',5126,34962,**mm(p)),NORMAL=acc(nn.astype('<f4'),'VEC3',5126,34962),TEXCOORD_0=acc(q['uv'].astype('<f4'),'VEC2',5126,34962) if q['uv'].max()>1 else acc((q['uv']*65535).round().astype('<u2'),'VEC2',5123,34962,normalized=True),JOINTS_0=acc(jj.astype('u1'),'VEC4',5121,34962),WEIGHTS_0=acc(w.astype('u1'),'VEC4',5121,34962,normalized=True))
            if 'C' in q: at['COLOR_0']=acc((np.c_[q['C'],np.ones(len(p))]*255).round().astype('u1'),'VEC4',5121,34962,normalized=True)
            d=dict(attributes=at,indices=acc(T.reshape(-1).astype('<u4' if len(p)>65535 else '<u2'),'SCALAR',5125 if len(p)>65535 else 5123,34963),material=mn.index(q['mat']))
            if 'K' in q:
                d['targets']=[]
                for i,v in q['K']:
                    v=v.astype('<f4');full=np.vstack([v,np.zeros((1,3),'<f4')]) if len(i)<len(p) else v;Ac.append(dict(componentType=5126,count=len(p),type='VEC3',**mm(full),sparse=dict(count=len(i),indices=dict(bufferView=view(i.astype('<u4' if len(p)>65535 else '<u2')),componentType=5125 if len(p)>65535 else 5123),values=dict(bufferView=view(v)))));d['targets'].append(dict(POSITION=len(Ac)-1))
            pr.append(d)
        k=len(M['names']);meshes.append(dict(name=name,primitives=pr,**(dict(weights=[0]*k,extras=dict(targetNames=M['names'])) if 'K' in ps[0] else {})));nodes.append(dict(name=name,mesh=len(meshes)-1,skin=0))
    o=len(nodes);JP=W(J);ib=[]
    from scipy.spatial.transform import Rotation as Ro
    for j,p in enumerate(par):
        R=G[j] if p<0 else G[p].T@G[j];t=JP[j] if p<0 else G[p].T@(JP[j]-JP[p]);nodes.append(dict(name=NAMES[j],translation=t.tolist(),rotation=Ro.from_matrix(R).as_quat().tolist()));m=np.eye(4);m[:3,:3]=G[j].T;m[:3,3]=-G[j].T@JP[j];ib.append(m.T)
        if p>=0: nodes[o+p].setdefault('children',[]).append(o+j)
    images=[dict(name=k,bufferView=view(v),mimeType='image/jpeg') for k,v in TEX.items()]
    used={q['mat'] for _,ps in parts for q in ps};cr='Mara Venn (c) 2026 Yuechen Li, CC BY 4.0. Contains Momentum Human Rig (Meta, Apache 2.0), ICT-FaceKit (USC, MIT) and Antonia Polygon by Olaf Delgado-Friedrichs and others (CC BY 3.0). See LICENSE.md.'
    g=dict(asset=dict(version='2.0',generator='Aetheris demos/mara',copyright=cr),scene=0,scenes=[dict(name=title,nodes=list(range(o+1)))],nodes=nodes,meshes=meshes,skins=[dict(name='Mara rig',skeleton=o,joints=list(range(o,o+len(par))),inverseBindMatrices=acc(np.array(ib).astype('<f4').reshape(-1,16),'MAT4',5126))],materials=MATS,accessors=Ac,images=images,samplers=[dict(magFilter=9729,minFilter=9987,wrapS=10497,wrapT=10497)],textures=[dict(source=i,sampler=0) for i in range(len(images))])
    while len(buf)%4: buf.append(0)
    g['bufferViews']=V;g['buffers']=[dict(byteLength=len(buf))];js=json.dumps(g,separators=(',',':')).encode();js+=b' '*(-len(js)%4);open(path,'wb').write(struct.pack('<III',0x46546C67,2,28+len(js)+len(buf))+struct.pack('<II',len(js),0x4E4F534A)+js+struct.pack('<II',len(buf),0x4E4942)+bytes(buf));print(path,round(os.path.getsize(path)/1e6,1),'MB,',tris,'triangles')
EYES=[]
for e in M['eyes']:
    c=np.array(e[:3]);z=unit(np.array(e[3:6]));x=unit(np.cross([0,1,0],z));EYES.append((c,x,np.cross(z,x),z))

if __name__=='__main__':
    out=sys.argv[1] if len(sys.argv)>1 else '.';os.makedirs(out,exist_ok=True)
    br,la=M['brow'],M['lash'];face=[head(0,'Face'),head(3,'Lining'),head(1,'Gum'),head(2,'Teeth'),head(4,'Caruncle'),ribbons(*br,.034,'Brows'),ribbons(*la,.026,'Lashes')]
    body=[dict(P=bp,N=bn,T=bi,uv=bu,J=bj,W=bw,mat='Body')]
    for style in ('long','crop'): write(f"{out}/mara-venn-{'long-hair' if style=='long' else 'crop'}.glb",[('Body',body),('Head',face),('Eyes',[ball(0),ball(1)]),('Hair',[hair(style)])],'Mara Venn')
