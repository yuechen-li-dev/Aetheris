"""Graft Anatolia's hands and feet onto Mara.

1. Mara stands in the open-handed reference pose of rebind.py. 2. Fit each finger bone of the donor hand to Mara's own joints, so the skeleton and
every pose stay as they are. 3. Shrinkwrap the donor's cuff onto Mara's forearm or shin and stitch the two rims. 
Writes graft.npz: faces to drop from Mara, and new points, faces, UVs, weights and nail flags for both sides."""
from poses import *
from embreex.rtcore_scene import EmbreeScene
from embreex.mesh_construction import TriangleMesh
A=np.load('antonia_parts.npz');nm=[str(n) for n in A['names']];aj=lambda k:A['joints'][nm.index(k)];st=lambda a,b,t:np.clip((t-a)/(b-a),0,1)**2*(3-2*np.clip((t-a)/(b-a),0,1));tri=lambda q:np.vstack([q[:,[0,1,2]],q[:,[0,2,3]]])
WM=sw*(sw>1e-5);Wm=np.zeros((len(V),127));np.add.at(Wm,(np.arange(len(V))[:,None],si),WM);Wm/=Wm.sum(1)[:,None]
def split(v,q,t,uv,w,nail):   # one Catmull-Clark step; points and weights share the stencil, UVs stay linear
    n=len(v);D=np.hstack([v,w]);e=np.stack([q,np.roll(q,-1,1)],2).reshape(-1,2);k,ei,cnt=np.unique(np.sort(e,1),axis=0,return_inverse=True,return_counts=True);ei=ei.ravel().reshape(-1,4);fp=D[q].mean(1);mid=D[k].mean(1);fs=np.zeros((len(k),D.shape[1]));np.add.at(fs,ei.ravel(),np.repeat(fp,4,0));bd=cnt==1;ep=np.where(bd[:,None],mid,(mid*2+fs)/4)
    val=np.bincount(k.ravel(),minlength=n);F_=np.zeros_like(D);np.add.at(F_,q.ravel(),np.repeat(fp,4,0));nf=np.bincount(q.ravel(),minlength=n);R_=np.zeros_like(D)
    for a in(0,1): np.add.at(R_,k[:,a],mid)
    vp=(F_/nf[:,None]+2*R_/val[:,None]+(val-3)[:,None]*D)/val[:,None];B_=np.zeros_like(D)
    for a in(0,1): np.add.at(B_,k[bd][:,a],mid[bd])
    bv=np.zeros(n,bool);bv[k[bd].ravel()]=1;vp[bv]=(B_[bv]+2*D[bv])/4
    out=np.vstack([vp,ep,fp]);E=n+ei;C=n+len(k)+np.arange(len(q));Q=np.vstack([np.stack([q[:,i],E[:,i],C,E[:,i-1]],1) for i in range(4)])
    te=np.stack([t,np.roll(t,-1,1)],2).reshape(-1,2);tk,ti=np.unique(np.sort(te,1),axis=0,return_inverse=True);ti=ti.ravel().reshape(-1,4);uo=np.vstack([uv,uv[tk].mean(1),uv[t].mean(1)]);TE=len(uv)+ti;TC=len(uv)+len(tk)+np.arange(len(t));T_=np.vstack([np.stack([t[:,i],TE[:,i],TC,TE[:,i-1]],1) for i in range(4)])
    return out[:,:3],Q,T_,uo,out[:,3:],np.tile(nail,4)
def loops(f):   # directed rim loops
    e=np.vstack([f[:,[0,1]],f[:,[1,2]],f[:,[2,0]]]);s=set(map(tuple,e));b=[(a,c) for a,c in e if (c,a) not in s];nx=dict(b);L=[]
    while nx:
        a=next(iter(nx));l=[a];c=nx.pop(a)
        while c!=a and c in nx: l.append(c);c=nx.pop(c)
        L.append(np.array(l))
    return sorted(L,key=len,reverse=True)
def cast(P_,f,o,d):
    s=EmbreeScene();TriangleMesh(s,P_[f].astype(np.float32));h=s.run(o.astype(np.float32),d.astype(np.float32),output=True);return h
def closest(P_,f,x):
    c=cKDTree(P_[f].mean(1));_,i=c.query(x,k=12);a,b,g=P_[f[i]][:,:,0],P_[f[i]][:,:,1],P_[f[i]][:,:,2];e0,e1,r=b-a,g-a,x[:,None]-a;d00,d01,d11,d20,d21=[(p*q).sum(2) for p,q in((e0,e0),(e0,e1),(e1,e1),(r,e0),(r,e1))];dn=d00*d11-d01**2+1e-12;v=np.clip((d11*d20-d01*d21)/dn,0,1);w=np.clip((d00*d21-d01*d20)/dn,0,1);z=np.maximum(v+w,1);v,w=v/z,w/z;q=a+v[...,None]*e0+w[...,None]*e1;k=np.linalg.norm(q-x[:,None],axis=2).argmin(1);n=np.arange(len(x));return f[i[n,k]],np.stack([1-v[n,k]-w[n,k],v[n,k],w[n,k]],1)
def cuff(X,PM,FM,o,e,u0,u1):
    """Blend donor points beyond u0 (distance along e from o) onto the surface PM/FM, fully there at u1."""
    u=(X-o)@e;s_=np.arange(u0-1,u.max()+.6,.5);sl=lambda P_,a,h:P_[abs((P_-o)@e-a)<h].mean(0) if (abs((P_-o)@e-a)<h).sum()>8 else np.full(3,np.nan);cA=np.array([sl(X,a,.6) for a in s_]);cA=cA-((cA-o)@e-s_)[:,None]*e;um=(PM-o)@e;vm=np.unique(FM);cM=np.array([sl(PM[vm],a,.8) for a in s_]);cM=cM-((cM-o)@e-s_)[:,None]*e
    for c_ in(cA,cM):
        g_=np.nonzero(np.isfinite(c_[:,0]))[0];c_[:g_[0]]=c_[g_[0]]-(s_[g_[0]]-s_[:g_[0]])[:,None]*e;c_[g_[-1]:]=c_[g_[-1]]+(s_[g_[-1]:]-s_[g_[-1]])[:,None]*e
    k=np.nonzero(u>u0)[0];ip=lambda C:np.stack([np.interp(u[k],s_,C[:,i]) for i in range(3)],1);r=X[k]-ip(cA);r-=(r@e)[:,None]*e;l=np.linalg.norm(r,axis=1)[:,None];r/=l;O_=ip(cM);lift=(np.maximum(u[k],u1-2.8)-u[k])[:,None]*e;h=cast(PM,FM,O_+lift+r*12,-r);R_=12-h['tfar'];ok=(h['primID']>=0)&(R_>.5);tg=np.where(ok[:,None],O_+r*R_[:,None],X[k]);Y=X.copy();a=st(u0,u1-.6,u[k])[:,None];Y[k]=X[k]*(1-a)+tg*a;print('   cuff radius ratio',np.median(R_[ok]/l[ok,0]).round(3),'missed',(~ok).sum());return Y,u
def zipper(X,a,Y,b,e,c):
    """Triangles between rim loop a of X and rim loop b of Y; indices (0,i) on X and (1,j) on Y."""
    f1=np.cross(e,[.3,.5,.81]);f1/=np.linalg.norm(f1);f2=np.cross(e,f1);an=lambda P_:np.arctan2((P_-c)@f2,(P_-c)@f1);ta,tb=np.unwrap(an(X[a])),np.unwrap(an(Y[b]))
    if ta[-1]<ta[0]: a=a[::-1];ta=np.unwrap(an(X[a]))
    if tb[-1]<tb[0]: b=b[::-1];tb=np.unwrap(an(Y[b]))
    j=np.argmin(abs((tb-ta[0]+np.pi)%(2*np.pi)-np.pi));b=np.roll(b,-j);tb=np.unwrap(an(Y[b]));tb+=2*np.pi*np.round((ta[0]-tb[0])/(2*np.pi));ta=np.r_[np.maximum.accumulate(ta),ta[0]+2*np.pi];tb=np.r_[np.maximum.accumulate(tb),tb[0]+2*np.pi];i=j=0;T=[];na,nb=len(a),len(b)
    while i<na or j<nb:
        if j>=nb or (i<na and ta[i+1]<=tb[j+1]): T.append([(0,a[i]),(0,a[(i+1)%na]),(1,b[j%nb])]);i+=1
        else: T.append([(0,a[i%na]),(1,b[(j+1)%nb]),(1,b[j])]);j+=1
    return T
def part(kind):
    v,q,t,uv,w,nail=[A[f'{kind}_{k}'] for k in('v','f','t','uv','w','nail')];W1=np.zeros((len(v),127))
    if kind=='hand':
        D,tt=delta(M0);X=V;Q=Jp;wr=78;wa=aj('LeftWrist')
        B_={'Index':(92,93,94,95),'Middle':(88,89,90,91),'Ring':(84,85,86,87),'Little':(80,81,82,83)};src=[wa]+[aj(f'Left{k}Proximal') for k in B_];dst=[Q[wr]]+[Q[z[0]] for z in B_.values()]
        S_,Y=np.array(src),np.array(dst);wt=np.array([2.,1,1,1,1]);cs_,cy=(wt@S_)/wt.sum(),(wt@Y)/wt.sum();U_,s__,Vt=np.linalg.svd(((S_-cs_)*wt[:,None]).T@(Y-cy));Rh=(Vt.T@np.diag([1,1,np.sign(np.linalg.det(Vt.T@U_.T))])@U_.T);sc_=(s__*[1,1,np.sign(np.linalg.det(Vt.T@U_.T))]).sum()/(wt@((S_-cs_)**2).sum(1));print('hand scale',sc_.round(3),'joint misses cm',np.linalg.norm((S_-cs_)@Rh.T*sc_+cy-Y,axis=1).round(2))
        palm=lambda x:(x-cs_)@Rh.T*sc_+cy;out=palm(v);miss=Y-palm(S_);g=np.exp(-((out[:,None]-Y[None])**2).sum(2)/(2*2.2**2));out=out+(g@miss)/np.maximum(g.sum(1),.35)[:,None];acc=np.zeros_like(v);tot=np.zeros(len(v))
        def bone(j,a,b_,A_,E_,ax):   # donor bone a->b_ onto A_->E_ with axial scale ax
            d0=(b_-a);d0/=np.linalg.norm(d0);d0=Rh@d0;d1=E_-A_;d1=d1/np.linalg.norm(d1);c=np.cross(d0,d1);C=np.array([[0,-c[2],c[1]],[c[2],0,-c[0]],[-c[1],c[0],0]]);R1=np.eye(3)+C+C@C/(1+d0@d1);y=(v-a)@Rh.T@R1.T*sc_;y=y+(y@d1)[:,None]*d1*(ax-1);wj=w[:,nm.index(j)];nonlocal acc,tot;acc+=wj[:,None]*(y+A_);tot+=wj
        for k,z in B_.items():
            js=[f'Left{k}{n}' for n in('Proximal','Intermediate','Distal')];p=[aj(n) for n in js];tp=v[w[:,nm.index(js[2])]>.9];p.append(tp[np.linalg.norm(tp-p[2],axis=1).argmax()])
            for i in range(3): L0=np.linalg.norm(p[i+1]-p[i])*sc_;L1=np.linalg.norm(Q[z[i+1]]-Q[z[i]]);bone(js[i],p[i],p[i+1],Q[z[i]],Q[z[i+1]],L1/L0 if i<2 else .5+.5*L1/L0);W1[:,z[i]]+=w[:,nm.index(js[i])]
        js=['LeftThumbMetacarpal','LeftThumbProximal','LeftThumbDistal'];p=[aj(n) for n in js];tp=v[w[:,nm.index(js[2])]>.9];tip=tp[np.linalg.norm(tp-p[2],axis=1).argmax()];z=(97,98,99,100);mc=np.linalg.norm(Q[98]-Q[97]);d_=p[0]-p[1];a0=p[1]+d_/np.linalg.norm(d_)*mc/sc_;bone(js[0],a0,p[1],Q[97],Q[98],1.);r_=(np.linalg.norm(Q[99]-Q[98])+np.linalg.norm(Q[100]-Q[99]))/((np.linalg.norm(p[2]-p[1])+np.linalg.norm(tip-p[2]))*sc_);print('thumb stretch',r_.round(2));mid=Q[98]+(Q[99]-Q[98])/np.linalg.norm(Q[99]-Q[98])*np.linalg.norm(p[2]-p[1])*sc_*r_;bone(js[1],p[1],p[2],Q[98],Q[99],r_);bone(js[2],p[2],tip,mid,mid+Q[100]-Q[99],r_)
        for n,j_ in zip(js,(97,98,99)): W1[:,j_]+=w[:,nm.index(n)]
        out=out*(1-tot)[:,None]+acc;fa=np.clip(w[:,nm.index('LeftElbow')]+w[:,nm.index('LeftShoulder')],0,1);W1[:,78]+=np.clip(1-tot-fa,0,1);o=Q[wr];e=Q[76]-Q[wr];u1,u0=8.6,.4
        d0=Rh@(aj('LeftElbow')-wa);d0/=np.linalg.norm(d0);d1=e/np.linalg.norm(e);ang=np.arccos(d0@d1);ax_=np.cross(d0,d1);ax_/=np.linalg.norm(ax_);print('donor forearm turned deg',np.degrees(ang).round(1));h_=(out-o)@d0;tw=st(-1.6,2.2,h_);out=o+Ro.from_rotvec(ax_*(ang*tw)[:,None]).apply(out-o);arm=np.isin(dom,range(75,110));uf=((X-o)@(e/np.linalg.norm(e)))[faces];FW=faces[arm[faces].all(1)&(uf.min(1)>.6)&(uf.max(1)<u1+5)];FM=faces[arm[faces].all(1)&(uf.min(1)>u1-3.5)&(((X-o)@(e/np.linalg.norm(e)))[faces].max(1)<u1+5)];dropv=arm
    else:
        X=V;D=np.tile(np.eye(3),(127,1,1));tt=np.zeros((127,3));an=aj('LeftAnkle');tb=aj('LeftToeBase');s_=.785;th=np.radians(3.5)-np.arctan2(tb[0]-an[0],tb[2]-an[2]);c,s0=np.cos(th),np.sin(th);R_=np.array([[c,0,s0],[0,1,0],[-s0,0,c]]);fl=V[:,1].min();out=(v-an)@R_.T*s_;heel=V[(V[:,0]>0)&(V[:,1]<fl+6),2].min();out+=np.array([Jp[4,0]+.15,fl-out[:,1].min(),heel-.35-out[:,2].min()]);kn=np.isin(np.arange(len(nm)),[nm.index('LeftKnee'),nm.index('LeftHip')]);fa=w[:,kn].sum(1);toe=w[:,nm.index('LeftToeBase')];W1[:,8]+=toe;W1[:,7]+=np.clip(1-toe-fa,0,1);o=np.array([Jp[4,0],fl,Jp[4,2]]);e=Jp[3]-o;u0,u1=8.0,14.5;leg=np.isin(dom,range(2,18));FM=faces[leg[faces].all(1)&(V[faces][:,:,1].min(1)>fl+u1-2.5)];dropv=leg;FW=faces[leg[faces].all(1)&(V[faces][:,:,1].min(1)>fl+7)]
        print('foot length',np.ptp(out[:,2]).round(1),'was',np.ptp(V[(V[:,0]>0)&(V[:,1]<fl+6),2]).round(1))
    e=e/np.linalg.norm(e);out,u=cuff(out,X,FM,o,e,u0,u1)
    f_,b_=closest(X,FW,out);WL=(Wm[f_]*b_[:,:,None]).sum(1);WL/=WL.sum(1)[:,None];W1+=fa[:,None]*WL;a=st(u1-3,u1-.4,u)[:,None];W1=W1*(1-a)+WL*a;W1/=W1.sum(1)[:,None]
    k=(u[q].max(1)<=u1+.75);q,t,nail=q[k],t[k],nail[k];r,i=np.unique(q,return_inverse=True);q=i.reshape(-1,4);out,W1=out[r],W1[r];ru,i=np.unique(t,return_inverse=True);t=i.reshape(-1,4);uv=uv[ru]
    out,q,t,uv,W1,nail=split(out,q,t,uv,W1,nail);uM=(X-o)@e;drop=dropv[faces].all(1)&(uM[faces].min(1)<u1+.1)&(X[faces][:,:,0].min(1)>0);ring=loops(faces[dropv[faces].all(1)&~drop]);cM=[l for l in ring if abs(uM[l].mean()-u1)<2][0];cA=loops(tri(q))[0];print('   rims',len(cA),len(cM),'heights',((out[cA]-o)@e).mean().round(2),uM[cM].mean().round(2))
    Z=zipper(out,cA,X,cM,e,(out[cA].mean(0)+X[cM].mean(0))/2);cz=out[cA].mean(0)
    # even out joint weights over the wrist or ankle, where Mara's old crease made them jump
    import scipy.sparse as sp
    ed=np.stack([q,np.roll(q,-1,1)],2).reshape(-1,2);K=sp.coo_matrix((np.ones(2*len(ed)),(np.r_[ed[:,0],ed[:,1]],np.r_[ed[:,1],ed[:,0]])),(len(out),)*2).tocsr();K.data[:]=1;K=sp.diags(1/np.asarray(K.sum(1)).ravel())@K;uo=(out-o)@e;g=(st(-1.6,.2,uo)*st(u1-.5,u1-2.5,uo) if kind=='hand' else st(2.5,4.5,uo)*st(u1-.5,u1-2.5,uo)*.7)[:,None]
    for _ in range(40): W1=W1*(1-g)+(K@W1)*g
    W1/=W1.sum(1)[:,None]
    # back to the reference pose
    M=np.einsum('vj,jab->vab',W1,D);T_=W1@tt;Bk=np.linalg.solve(M,(out-T_)[:,:,None])[:,:,0]
    return dict(pose=out,v=Bk,q=q,t=t,uv=uv,w=W1,nail=nail,drop=drop,zip=Z,X=X,cen=cz,axis=e,o=o,u=(out-o)@e,u1=u1)
if __name__=='__main__':
    res={k:part(k) for k in('hand','foot')};drop=np.zeros(len(faces),bool);nv=[];nw=[];nf=[];nt=[];nu=[];nn=[];kindv=[];posev=[];uu=[];b=0;ub=0;zz=[]
    mj=np.array([J.index('r_'+n[2:]) if n[:2]=='l_' else J.index('l_'+n[2:]) if n[:2]=='r_' else i for i,n in enumerate(J)]);key={tuple(np.round(p,3)):i for i,p in enumerate(V)}
    tr_=cKDTree(V)
    for k,r in res.items():
        for sd in(0,1):
            m=np.array([-1,1,1.]) if sd else np.ones(3);dr=r['drop']
            if sd: d_,mi=tr_.query(V[np.unique(faces[dr])]*m);mir=dict(zip(np.unique(faces[dr]),mi));dr2=np.zeros(len(V),bool);dr2[mi]=1;dr=dr2[faces].all(1);print(k,'mirror match worst cm',d_.max().round(3),dr.sum(),r['drop'].sum())
            drop|=dr;nv.append(r['v']*m);posev.append(r['pose']*m);w=r['w'][:,mj] if sd else r['w'];nw.append(w);f=tri(r['q']);t=tri(r['t']);nf.append((f[:,::-1] if sd else f)+b);nt.append((t[:,::-1] if sd else t)+ub);nu.append(r['uv']);nn.append(np.tile(r['nail'],2));kindv.append(np.full(len(r['v']),(k=='foot')*2+sd));uu.append(r['u']-r['u1'])
            v2t=np.zeros(len(r['v']),int);v2t[r['q'].ravel()]=r['t'].ravel();c=r['cen'];posed=r['X']
            if sd: ed=np.array([z[1] for z in sum(r['zip'],[]) if z[0]==1]);_,mm=tr_.query(V[ed]*m);mm=dict(zip(ed,mm))
            for T in r['zip']:
                p=np.array([r['pose'][i] if s_==0 else posed[i] for s_,i in T]);flip=np.cross(p[1]-p[0],p[2]-p[0])@(p.mean(0)-c)<0;T=T[::-1] if flip else T;T=T[::-1] if sd else T;zz.append([(0,i+b,v2t[i]+ub) if s_==0 else (1,mm[i] if sd else i,-1) for s_,i in T])
            b+=len(r['v']);ub+=len(r['uv'])
    np.savez_compressed('graft.npz',drop=drop,v=np.vstack(nv),pose=np.vstack(posev),w=np.vstack(nw),f=np.vstack(nf),t=np.vstack(nt),uv=np.vstack(nu),nail=np.concatenate(nn),kind=np.concatenate(kindv),u=np.concatenate(uu),zip=np.array(zz));print('dropped',drop.sum(),'faces, added',sum(map(len,nf))+len(zz),'faces and',b,'points')
