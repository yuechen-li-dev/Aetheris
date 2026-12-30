import numpy as np,sys,time,io,glb,letters
from surf import *; from coupe import Coupe
CX=2.21
W=lambda P:np.c_[P[:,1],P[:,2],P[:,0]-CX]; WN=lambda N:np.c_[N[:,1],N[:,2],N[:,0]]
def sidev(o): return lambda p:signed(o,p[:,[0,2]])
def topv(o): return lambda p:signed(o,p[:,[0,1]])
def frontv(o): return lambda p:signed(o,p[:,[1,2]])
def sym(a):      # half outline (x,y) from the centre outwards, mirrored
    a=np.array(a,float); return np.vstack([a,(a*[1,-1])[::-1]])
def dense(poly,n=60):
    q=np.vstack([poly,poly[:1]]); return np.vstack([q[i]+(q[i+1]-q[i])*np.linspace(0,1,n,endpoint=False)[:,None] for i in range(len(poly))])
def bowed(pts,r): return rounded(dense(np.array(pts,float)),r)

def facing(m,to=None,along=None):
    """Turn every triangle (and its normals) to face a point, or a direction."""
    P,T=m['P'],m['T']; g=np.cross(P[T[:,1]]-P[T[:,0]],P[T[:,2]]-P[T[:,0]]); d=np.array(to)-P[T].mean(1) if along is None else np.array(along,float)
    f=(g*d).sum(1)<0; T=T.copy(); T[f]=T[f][:,::-1]; return dict(P=P,T=T,N=flat(P,T))
def rev(p): return p[::-1]

class Body:
    def __init__(s,c,h):
        s.c=c; s.h=h; P,T=extract(c,*c.box,h); s.P,s.T=P,T; s.lock=np.zeros(len(P),bool); s.tag=np.zeros(len(T),int); s.names=['Paint']
    def cut(s,g,where=None):
        """Cut along g=0. Returns the mask of triangles inside, limited by where(centroid)."""
        # carry tags through the split by cutting tag-coded triangles together
        P,T=s.P,s.T; n=len(P); C=P[T].mean(1); L=np.linalg.norm(P[T[:,0]]-P[T[:,1]],axis=1).max()
        zone=np.ones(len(T),bool) if where is None else where(C)
        gc=np.abs(g(C)); act=zone&(gc<3*L)
        if act.any():
            out=[]; tags=[]; lock=s.lock; frozen=lock.copy(); u=np.setdiff1d(np.unique(T[act]),[]); edge=np.intersect1d(u,np.unique(T[~act])); frozen[edge]=True
            P2,T2,l2,_,src=split_tagged(s.c,P,T[act],g,frozen,s.tag[act]); lock2=np.r_[lock,np.zeros(len(P2)-n,bool)]; lock2|=l2&~np.r_[frozen&~lock,np.zeros(len(P2)-n,bool)]
            s.P,s.T,s.tag,s.lock=P2,np.vstack([T[~act],T2]),np.r_[s.tag[~act],src],lock2
        C=s.P[s.T].mean(1); inside=g(C)<0
        return inside&(True if where is None else where(C))
    def name(s,mask,n,over=None):
        if n not in s.names: s.names.append(n)
        if over is not None: mask=mask&np.isin(s.tag,[s.names.index(o) for o in over if o in s.names])
        s.tag[mask]=s.names.index(n)
    def groove(s,g,where=None,w=.0021):
        a=s.cut(lambda p:g(p)-w,where); b=s.cut(lambda p:-(g(p)+w),where)
        C=s.P[s.T].mean(1); m=np.abs(g(C))<w
        if where is not None: m&=where(C)
        s.name(m,'Gap',['Paint','Skirt'])
    def of(s,n): return s.tag==s.names.index(n) if n in s.names else np.zeros(len(s.T),bool)
def split_tagged(fn,P,T,g,frozen,tag):
    """split() that also returns which tag each new triangle came from, found by nearest old centroid side-safe walk."""
    P2,T2,l2,side=split(fn,P,T,g,frozen); C=P[T].mean(1)
    # a new triangle lies inside exactly one old triangle: match by barycentric test among the nearest few
    c2=P2[T2].mean(1); k=min(12,len(T)); i=cKDTree(C).query(c2,k=k)[1].reshape(len(c2),k); A,B,D=P2[:len(P)][T[i,0]],P2[:len(P)][T[i,1]],P2[:len(P)][T[i,2]]
    v0,v1,v2=B-A,D-A,c2[:,None]-A; d00,d01,d11=(v0*v0).sum(-1),(v0*v1).sum(-1),(v1*v1).sum(-1); d20,d21=(v2*v0).sum(-1),(v2*v1).sum(-1); dn=np.maximum(d00*d11-d01*d01,1e-18)
    v=(d11*d20-d01*d21)/dn; w=(d00*d21-d01*d20)/dn; bad=-np.minimum(np.minimum(v,w),1-v-w); off=np.linalg.norm(np.cross(v0,v1),axis=-1); 
    j=np.argmin(np.where(off<1e-14,9,bad),1); return P2,T2,l2,side,tag[i[np.arange(len(i)),j]]

def coupe(h=.016,detail=2,style='street'):
    face=style=='claude'
    c=Coupe(wide=.03 if style=='race' else 0); b=Body(c,h); t0=time.time(); parts={}
    def add(k,m,mat,both=True):
        if m is None or not len(m['T']): return
        q=dict(P=W(m['P']),N=WN(m['N']),T=m['T'],mat=mat,**({'uv':m['uv']} if 'uv' in m else {})); parts.setdefault(k,[]).append(q)
        if both: f=np.array([-1,1,1]); parts[k].append(dict(q,P=q['P']*f,N=q['N']*f,T=q['T'][:,::-1]))
    # --- wheel openings
    for a,R in ((c.FA,c.RF),(c.RA,c.RR)):
        m=b.cut(lambda p:c.r(p,a)-R,lambda q:(q[:,1]>.35)&(np.abs(q[:,0]-a[0])<.6)); m2=b.cut(lambda p:.56-p[:,1],lambda q:(np.abs(q[:,0]-a[0])<R+.05)&(q[:,2]<.25))
        C=b.P[b.T].mean(1); b.name((c.r(C,a)<R)&(C[:,1]>.56),'Hole')
    # --- glass
    side=bowed([(1.665,.952),(2.02,1.150),(2.30,1.200),(2.62,1.183),(2.92,1.110),(3.13,1.005),(3.10,.972),(2.60,.955),(2.1,.945)],.011)
    scr=bowed(sym([(1.345,0),(1.352,.2),(1.392,.42),(1.452,.605),(1.50,.625),(1.72,.575),(1.945,.505),(1.925,.3),(1.915,0)]),.035)
    back=bowed(sym([(2.93,0),(2.935,.25),(2.96,.445),(3.0,.462),(3.35,.415),(3.62,.350),(3.655,.30),(3.675,.15),(3.68,0)]),.04)
    gl=[(sidev(side),lambda q:(q[:,1]>.40)&(q[:,2]>.92),'SideGlass'),(topv(scr),lambda q:(q[:,0]<2.1)&(q[:,2]>.85),'Screen'),(topv(back),lambda q:(q[:,0]>2.7)&(q[:,2]>.8),'BackGlass')]
    for g,wh,n in gl:
        m=b.cut(g,wh); b.name(m,'Frit'); m=b.cut(lambda p:g(p)+.017,wh); b.name(m,n)
    if detail: # pillar between door glass and quarter glass
        pil=lambda p:np.abs(p[:,0]-2.665-.35*(p[:,2]-.95))-.012; m=b.cut(pil,lambda q:(q[:,1]>.40)&(q[:,2]>.92)&(q[:,0]<2.95)&(q[:,0]>2.4)); b.name(m,'Frit',['SideGlass'])
    # --- lamps: the outline is an ellipse seen along the lamp's own axis
    ax=np.array([-.70,.20,.685]); ax/=np.linalg.norm(ax); lc=settle(c,np.array([[.262,.655,.70]]),20)[0]; eu=np.cross([0,0,1.],ax); eu/=np.linalg.norm(eu); ev=np.cross(ax,eu)
    lamp=lambda p,ru=.098,rv=.126:(np.sqrt(((p-lc)@eu/ru)**2+((p-lc)@ev/rv)**2+1e-9)-1)*ru
    near=lambda q:(np.linalg.norm(q-lc,axis=1)<.24)&(q[:,1]>.4)
    m=b.cut(lamp,near); b.name(m,'LampRim'); m=b.cut(lambda p:lamp(p)+.007,near); b.name(m,'LampGlass')
    # --- nose and tail openings, seen from the front and the rear
    fz=lambda q:(q[:,0]<.62)&(q[:,2]<.6); rz=lambda q:(q[:,0]>3.95)
    mid=bowed(sym([(.196,0),(.200,.30),(.212,.40),(.292,.445),(.312,.42),(.318,.2),(.318,0)])[:,::-1],.022)
    if face: mid=rounded(outline(sym([(.222,0),(.232,.15),(.268,.29),(.352,.425),(.372,.430),(.372,.415),(.342,.28),(.326,.15),(.322,0)])[:,::-1],corner=[4,12],n=1200),.010)
    duct=bowed([(.525,.205),(.735,.232),(.765,.262),(.742,.395),(.715,.410),(.585,.352),(.535,.318)],.022)
    if face: duct=bowed([(.56,.212),(.735,.228),(.755,.262),(.735,.300),(.62,.268)],.018)
    blade=rounded(outline([(.545,.408),(.64,.437),(.752,.450),(.752,.470),(.64,.457),(.545,.428)],corner=[0,2,3,5]),.007)
    for o,n in ((mid,'Intake'),(duct,'Duct')): b.name(b.cut(frontv(o),fz),n)
    b.name(b.cut(frontv(blade),fz),'Blade')
    bar=bowed(sym([(.752,0),(.748,.45),(.722,.70),(.712,.90),(.772,.90),(.782,.70),(.778,.45),(.778,0)])[:,::-1],.008)
    band=lambda p:smax(frontv(bar)(p),(3.985+.35*(p[:,2]-.71))-p[:,0],.012); near=lambda q:(q[:,0]>3.85)&(q[:,2]>.66)&(q[:,2]<.83)
    b.name(b.cut(band,near),'TailRim'); b.name(b.cut(lambda p:band(p)+.006,near),'TailLamp',['TailRim'])
    plate=bowed(sym([(.425,0),(.425,.275),(.555,.262),(.555,0)])[:,::-1],.02); vent=bowed([(.625,.40),(.755,.415),(.772,.55),(.735,.56),(.662,.485)],.018)
    b.name(b.cut(frontv(plate),rz),'Plate'); b.name(b.cut(frontv(vent),rz),'Vent')
    # --- lower cladding
    dz=lambda x,y:.196-.012*smooth(.6,1.3,x)+np.where(x>3.7,(.165*(1-smooth(.36,.72,np.abs(y))))*smooth(3.9,4.25,x),0)
    m=b.cut(lambda p:p[:,2]-dz(p[:,0],p[:,1])); b.name(m,'Skirt',['Paint'])
    # --- engine cover louvres and ducktail break
    lou=bowed(sym([(3.735,0),(3.735,.30),(3.76,.335),(3.965,.355),(3.985,.33),(3.985,0)]),.018); tz=lambda q:(q[:,0]>3.6)&(q[:,2]>.78)
    b.name(b.cut(topv(lou),tz),'Louvre',['Paint'])
    if detail:
        door=bowed([(1.515,1.0),(1.478,.80),(1.470,.55),(1.505,.262),(1.55,.232),(2.45,.232),(2.55,.262),(2.665,.52),(2.700,.75),(2.672,1.0)],.05)
        b.groove(sidev(door),lambda q:(q[:,1]>.6)&(q[:,0]>1.3)&(q[:,0]<2.9)&(q[:,2]<.99))
        frunk=rounded(outline(sym([(.225,0),(.243,.18),(.302,.36),(.420,.475),(.62,.528),(.90,.565),(1.15,.605),(1.352,.655),(1.318,.42),(1.285,.2),(1.278,0)]),corner=[7,13],n=1400),.045)
        b.groove(topv(frunk),lambda q:(q[:,0]<1.42)&(q[:,2]>.5)&(q[:,1]<.72))
        lid=bowed(sym([(3.705,0),(3.705,.33),(3.73,.385),(3.95,.420),(4.235,.455),(4.27,.42),(4.27,0)]),.035); b.groove(topv(lid),tz)
        b.groove(lambda p:p[:,2]-(.560+.10*(p[:,0]-.4)),lambda q:(q[:,0]>.33)&(q[:,0]<.75)&(q[:,1]>.6)&(q[:,2]>.5)&(q[:,2]<.68))
        b.groove(lambda p:p[:,2]-(.690-.06*(p[:,0]-4.0)),lambda q:(q[:,0]>3.7)&(q[:,0]<4.45)&(q[:,1]>.52)&(q[:,2]>.6)&(q[:,2]<.74))
        hd=bowed([(2.405,.742),(2.590,.752),(2.592,.778),(2.402,.768)],.0125); hz=lambda q:(q[:,1]>.6)&(np.abs(q[:,0]-2.5)<.2)&(q[:,2]>.65)&(q[:,2]<.88)
        b.groove(sidev(hd),hz,.0016)
    # ---------------------------------------------------------------- parts
    P,T=b.P,b.T; N=normals(c,P); of=b.of; C=P[T].mean(1)
    def inset(mask,mat,depth,wmat,move=None,k='body',lift=None):
        t=T[mask]; 
        if not len(t): return
        D=-N*depth if move is None else np.broadcast_to(np.array(move,float),N.shape); Q=P+D
        if lift is not None: Q=Q+lift(P)
        e=rim_edges(t); e=e[~((P[e[:,0],1]==0)&(P[e[:,1],1]==0))]; w=wall(P,Q,e[:,::-1]); add(k,w,wmat)
        n=N if lift is None else flat(Q,t); add(k,pick(Q,n,t,slice(None)),mat)
    add('body',pick(P,N,T,of('Paint')),'Paint'); add('body',pick(P,N,T,of('Skirt')),'Trim')
    inset(of('Gap'),'Black',.007,'Black')
    allg=of('Frit')|of('Screen')|of('BackGlass')|of('SideGlass'); Q=P-N*.0035; e=rim_edges(T[allg]); e=e[~((P[e[:,0],1]==0)&(P[e[:,1],1]==0))]; add('glass',wall(P,Q,e[:,::-1]),'Trim')
    add('glass',pick(Q,N,T,of('Frit')),'Frit'); add('glass',pick(Q,N,T,of('Screen')|of('BackGlass')|of('SideGlass')),'Glass')
    inset(of('Intake'),'Black',0,'Trim',(.055,0,0)); inset(of('Duct'),'Black',0,'Trim',(.075,-.015,0)); inset(of('Vent'),'Black',0,'Trim',(-.06,-.01,0)); inset(of('Plate'),'Trim',0,'Paint',(-.018,0,0)); inset(of('Louvre'),'Black',0,'Trim',(0,0,-.022))
    inset(of('LampRim'),'Trim',.004,'Trim'); inset(of('TailRim'),'Black',.006,'Black'); inset(of('TailLamp'),'TailGlow',.002,'Black',k='lights'); inset(of('Blade'),'Glow',.004,'Black',k='lights')
    # slats in the openings
    def bar3(a,bv,r,mat,k='trim',sq=1,n=8):
        a,bv=np.array(a,float),np.array(bv,float); d=bv-a; L=np.linalg.norm(d); d/=L; u=np.cross(d,[0,0,1.]) if abs(d[2])<.9 else np.cross(d,[1.,0,0]); u/=np.linalg.norm(u); v=np.cross(d,u)
        m=turned([(0,0),(r*.8,0),(r,.2*r),(r,L-.2*r),(r*.8,L),(0,L)],n,2); X=lambda q:q[:,[0]]*u+q[:,[1]]*v*sq+q[:,[2]]*d; m['P']=X(m['P'])+a; m['N']=X(m['N']); m['N']/=np.linalg.norm(m['N'],axis=1)[:,None]; add(k,m,mat)
    def onnose(y,z,dx): 
        q=np.array([[.1,y,z]]); 
        from scipy.optimize import brentq
        return np.array([brentq(lambda x:c(np.array([[x,y,z]]))[0],-.1,.75)+dx,y,z])
    if detail:
        for z in (() if face else (.225,.257,.289)):
            pts=[onnose(y,z,.026) for y in (0,.14,.28,.40)]
            for i in range(3): bar3(pts[i],pts[i+1],.0055,'Trim',sq=1.5)
        for z in (() if face else (.268,.312,.352)):
            bar3(onnose(.545,z,.045),onnose(.735,z,.045),.0055,'Trim',sq=1.5)
        for x in np.linspace(3.765,3.955,7):
            zz=lambda y:c.roof(x)-.03; f=lambda y:settle(c,np.array([[x,y,.93]]),25)[0]
            ys=np.linspace(0,.325,5); q=[np.array([x,y,brent_z(c,x,y)-.006]) for y in ys]
            for i in range(4): bar3(q[i],q[i+1],.0085,'Trim',sq=.9)
    # --- headlamps
    ng=T[of('LampGlass')]; rho=np.clip(1+lamp(P)/.098,0,1.3); G=P+N*(.010*np.clip(1-rho**2,0,1))[:,None]; add('lights',pick(G,flat(G,ng),ng,slice(None)),'Lens')
    F=np.stack([eu,ev,ax],1)
    def inlamp(m,mat,o=(0,0,0),s=(1,1,1)):
        q=m['P']*np.array(s)+np.array(o); n=m['N']/np.array(s); n/=np.linalg.norm(n,axis=1)[:,None]; add('lights',dict(P=q@F.T+lc,N=n@F.T,T=m['T']),mat)
    Q=P-ax*.045; e=rim_edges(ng); add('lights',wall(P-N*.002,Q+(lc-ax*.045-Q)*.12,e[:,::-1]),'LampBowl')
    k=.098; n=40 if detail>1 else 20
    if face:
        a_=np.linspace(0,2*np.pi,n,endpoint=False); rr=np.linspace(0,1.0,7); px=np.array([(q*np.cos(t),q*np.sin(t)) for q in rr for t in a_]); dome=np.c_[px[:,0]*k*.98,px[:,1]*k*1.28*.98,-.020-.030*(px**2).sum(1)]
        tt=np.vstack([np.vstack([np.c_[np.arange(n)+i*n,np.arange(n)+(i+1)*n,(np.arange(n)+1)%n+(i+1)*n],np.c_[np.arange(n)+i*n,(np.arange(n)+1)%n+(i+1)*n,(np.arange(n)+1)%n+i*n]]) for i in range(6)])
        m=facing(dict(P=dome@F.T+lc,T=tt),along=ax); sidey=(dome[:,0]*eu[1])     # texture keeps the pupil turned to the nose
        add('lights',dict(m,uv=np.c_[.5+px[:,0]*.5*np.sign(eu[1]),.5-px[:,1]*.5]),'Eye')
        for t,l in ((.35,.075),(.75,.095),(1.15,.085)):       # lashes grow from the outer top of the rim
            t=np.pi/2-t+.35 if eu[1]>0 else np.pi/2+t-.35; q=[]
            for w_,u in ((0,1.06),(.5,1.06+l*4.5),(1,1.06+l*9)):
                g0=lc+eu*np.cos(t-w_*.10*np.sign(eu[1]))*.098*u+ev*np.sin(t-w_*.10*np.sign(eu[1]))*.126*u; g0=settle(c,g0[None],25)[0]; q.append(g0+normals(c,g0[None])[0]*(.004+.020*w_))
            
            tq=np.linspace(0,1,7)[:,None]; c_=(1-tq)**2*q[0]+2*tq*(1-tq)*q[1]+tq*tq*q[2]
            for i in range(6): bar3(c_[i],c_[i+1]+(c_[i+1]-c_[i])*.12,.0088*(1-.11*i),'Trim',k='lights')
    else:
        inlamp(turned(rev([(0,-.05),(1.0*k,-.05)]),n,2),'LampBowl',s=(1,1.28,1))
        inlamp(turned(rev([(.72*k,-.049),(.74*k,-.034),(.80*k,-.030),(.84*k,-.036),(.85*k,-.049)]),n,2),'Glow',s=(1,1.28,1))
        for o in (-.036,.036):
            inlamp(turned(rev([(0,-.017),(.012,-.0185),(.021,-.024),(.026,-.033)]),24,2),'Projector',(0,o,0)); inlamp(turned(rev([(.026,-.033),(.029,-.027),(.032,-.030),(.033,-.049)]),24,2),'Chrome',(0,o,0))
    # --- arches: a returned lip, then a dark liner
    for a,R in ((c.FA,c.RF),(c.RA,c.RR)):
        e=rim_edges(T[~of('Hole')]); mm=(P[e][:,:,1].min(1)>.5)&(np.abs(c.r(P[e].reshape(-1,3),a).reshape(-1,2)-R).max(1)<2e-3); e=e[mm]
        lip=P.copy(); lip[:,1]-=.028; rr=c.r(P,a); lip[:,0]+=(P[:,0]-a[0])/np.maximum(rr,1e-6)*.004; lip[:,2]+=(P[:,2]-a[1])/np.maximum(rr,1e-6)*.004
        ctr=[a[0],.75,a[1]]; add('body',facing(wall(P,lip,e),ctr),'Paint')
        inn=lip.copy(); inn[:,1]=.50; add('body',facing(wall(lip,inn,e),ctr),'Black')
        d=turned([(0,0),(R+.012,0)],40); d['P']+=[a[0],.505,a[1]]; d['P'][:,2]=np.maximum(d['P'][:,2],.145); d=facing(d,along=[0,1,0]); d['N'][:]=[0,1,0]; add('body',d,'Black')
    # --- cabin: lining and furniture
    q=(of('Paint')|of('Frit'))&(C[:,0]>1.25)&(C[:,0]<3.75)&(C[:,2]>.62)&(C[:,1]<.86); In=P-N*.02; t=T[q][:,::-1]; add('interior',pick(In,-N,t,slice(None)),'Interior')
    def solid(f,lo,hi,hh,mat,k='interior',both=True):
        p,t=extract(f,np.array(lo),np.array(hi),hh,half=False); add(k,dict(P=p,N=normals(f,p),T=t),mat,both)
    hh=.03 if detail>1 else .05
    fl=lambda p:smin(box((2.35,.0,.40),(2.4,1.5,.06),.02)(p),smin(box((2.25,0,.50),(1.5,.22,.2),.05)(p),box((3.35,0,.62),(.5,1.3,.45),.08)(p),.05),.05)
    solid(lambda p:smax(fl(p),-p[...,1]-.0,.001),(1.1,-.06,.3),(3.7,.8,.92),.04,'Interior')
    dash=lambda p:smin(box((1.62,0,.84),(.36,1.36,.13),.055)(p),box((1.72,.36,.90),(.14,.36,.06),.028)(p),.03)
    solid(lambda p:smax(dash(p),np.abs(p[...,1])*0-1,.001),(1.35,-.80,.70),(1.95,.80,1.0),hh,'Interior',both=False)
    def seat(p):
        y=np.abs(p[...,1])-.36; q=np.stack([p[...,0],y,p[...,2]],-1); f=box((2.22,0,.50),(.52,.50,.16),.07)(q)
        u=q-np.array([2.46,0,.50]); s_,co=np.sin(.36),np.cos(.36); r=np.stack([u[...,0]*co-u[...,2]*s_,u[...,1],u[...,0]*s_+u[...,2]*co],-1)
        wing=.05*np.clip(np.abs(r[...,1])/.24,0,1)**2; r[...,0]+=wing; b1=box((0,0,.27),(.13,.46,.56),.06)(r); hd=box((.0,0,.555),(.10,.25,.18),.045)(r); return smin(smin(f,b1,.06),hd,.06)
    solid(seat,(1.85,.05,.36),(3.0,.68,1.26),hh*.8,'Seat')
    st=turned([(.170,-.012),(.182,0),(.170,.012),(.158,0),(.170,-.012)],36,0); th=.38; R_=np.array([[np.cos(th),0,np.sin(th)],[0,1,0],[-np.sin(th),0,np.cos(th)]]); st=dict(P=st['P']@R_.T+[1.90,-.36,.905],N=st['N']@R_.T,T=st['T']); add('interior',st,'Seat',False)
    if style=='race':
        def wing(p):
            t=np.radians(9); x,z=p[...,0]-4.30,p[...,2]-1.150; u,v=x*np.cos(t)+z*np.sin(t),-x*np.sin(t)+z*np.cos(t); z0=.020*(1-(u/.15)**2)*np.where(np.abs(u)<.15,1,0)
            f=smax(np.abs(v+z0*.8)-(.016-.055*np.maximum(u+.05,0)**1.5*1.2),np.abs(u)-.150,.012); return smax(f,np.abs(p[...,1])-.80,.006)
        solid(wing,(4.1,-.02,1.06),(4.5,.84,1.22),.011,'Trim','trim'); solid(box((4.30,.803,1.115),(.34,.010,.17),.004),(4.1,.78,1.0),(4.5,.83,1.22),.007,'Trim','trim')
        def neck(p): 
            z=np.clip((p[...,2]-.84)/.31,0,1); return smax(np.linalg.norm(np.stack([np.maximum(np.abs(p[...,0]-(4.08+.17*z*z))-.035,0),p[...,1]-.36],-1),axis=-1)-.007,np.abs(p[...,2]-.995)-.165,.004)
        solid(neck,(3.98,.33,.80),(4.35,.39,1.20),.007,'Trim','trim')
        spl=lambda p:smax(np.abs(p[...,2]-.128)-.007,(lambda q:c.front(q))(np.stack([p[...,0]+.05,p[...,1],0*p[...,2]+.40],-1)),.004); solid(lambda p:smax(smax(spl(p),p[...,0]-.55,.004),np.abs(p[...,1])-.86,.004),(-.1,-.02,.11),(.6,.92,.145),.0065,'Trim','trim')
    # --- mirrors
    def mir(p):
        q=p-np.array([1.765,.955,1.005]); e=np.sqrt((q[...,0]/.085)**2+(q[...,1]/.115)**2+(q[...,2]/.066)**2+1e-9); f=(e-1)*.075; f=smax(f,q[...,0]-.045,.018)
        a=np.array([1.735,.80,.93]); d=np.array([1.755,.90,.985])-a; t=np.clip(((p-a)@d)/(d@d),0,1); arm=np.linalg.norm((p-a-t[...,None]*d)*[.45,1,1.25],axis=-1)-.016; return smin(f,arm,.02)
    p_,t_=extract(mir,np.array([1.6,.74,.86]),np.array([1.95,1.12,1.12]),.009 if detail>1 else .016,half=False); n_=normals(mir,p_); cm=p_[t_].mean(1); nm=normals(mir,cm); gm=(nm[:,0]>.93)&(cm[:,1]>.83); add('body',pick(p_,n_,t_,~gm&(cm[:,2]>.965)),'Paint'); add('body',pick(p_,n_,t_,~gm&(cm[:,2]<=.965)),'Trim'); add('body',pick(p_,n_,t_,gm),'Chrome')
    # --- the name across the tail: raised letters that follow the body
    if detail:
        cap,tr=.043,.95; run,wid=letters.layout('CLAUDE',tr); both=lambda p:c(np.stack([p[...,0],np.abs(p[...,1]),p[...,2]],-1)); mz=.701
        for ch,x0 in run:
            y0=(x0-wid/2)*cap; y1=y0+letters.W[ch]*cap
            f=lambda p:smax(letters.F[ch]((p[...,1]-y0)/cap,(p[...,2]-mz)/cap+.5)*cap,np.abs(both(p)-.0005)-.0035,.0012)
            xs=4.42-tail_in(c,(y0+y1)/2,mz); P_,T_=extract(f,np.array([xs-.030,y0-.006,mz-cap/2-.006]),np.array([xs+.030,y1+.006,mz+cap/2+.006]),.0015 if detail>1 else .003,half=False)
            add('badge',slim(dict(P=P_,N=normals(f,P_,2e-4),T=T_),.2,.0002,.004),'Badge',False)
    # --- exhausts
    for y in (.115,):
        m=turned(rev([(.040,-.10),(.040,.0),(.0435,.004),(.047,.0),(.047,-.09)]),28,0); m['P']+=[4.392,y,.232]; add('trim',m,'Chrome'); m=turned([(0,-.06),(.040,-.06)],28,0); m['P']+=[4.392,y,.232]; m['T']=m['T'] ; m['N'][:]=[1,0,0]; g=np.cross(m['P'][m['T'][:,1]]-m['P'][m['T'][:,0]],m['P'][m['T'][:,2]]-m['P'][m['T'][:,0]])[:,0]<0; m['T'][g]=m['T'][g][:,::-1]; add('trim',m,'Black')
    # diffuser fins
    if detail:
        for y in (.22,.34,.46): 
            def fin(p,y=y): return box((4.21,y,.225),(.20,.012,.10),.005)(p)
            solid(fin,(4.06,y-.03,.15),(4.36,y+.03,.30),.012,'Trim','trim')
    print('body',time.time()-t0,'s'); return c,parts
def tail_in(c,y,z):
    from scipy.optimize import brentq
    return 4.42-brentq(lambda x:c(np.array([[x,abs(y),z]]))[0],3.9,4.6)
def brent_z(c,x,y):
    from scipy.optimize import brentq
    return brentq(lambda z:c(np.array([[x,y,z]]))[0],.70,1.4)

def wheel(R,w,rim,detail=2,spokes=5):
    """Tyre, rim, disc and caliper about +y (outwards); origin at the hub, outer face at y=+w/2."""
    n=64 if detail>1 else 32; o=w/2; out={}
    gv=[]; tw=.80*w
    for y in np.linspace(-.27,.27,4): gv+= [(R,y*tw-.006),(R-.007,y*tw-.004),(R-.007,y*tw+.004),(R,y*tw+.006)]
    prof=[(rim-.012,-o+.03),(rim+.004,-o+.008),(rim+.35*(R-rim),-o-.004),(rim+.72*(R-rim),-o+.002),(R-.016,-o+.018),(R-.004,-o+.036)]+gv+[(R-.004,o-.036),(R-.016,o-.018),(rim+.72*(R-rim),o-.002),(rim+.35*(R-rim),o+.004),(rim+.004,o-.008),(rim-.012,o-.03)]
    out['Tyre']=turned(prof,n)
    lip=turned(rev([(rim-.004,o-.012),(rim+.003,o-.004),(rim-.002,o+.001),(rim-.011,o-.002),(rim-.014,o-.02),(rim-.030,o-.07),(rim-.030,-o+.03),(rim-.012,-o+.01)]),n)
    def sp(p):
        x,y,z=p[...,0],p[...,1],p[...,2]; r=np.hypot(x,z); k=2*np.pi/spokes; a=np.arctan2(z,x); a=np.abs((a+k/2)%k-k/2)
        arm=r*np.sin(np.clip(a,0,1.2))-(.024+.034*r/rim); arm=np.sqrt(arm*arm+4e-6)-(.0155-.0025*r/rim)
        face=o-.016-.052*smooth(rim*1.02,.04,r); f=smax(arm,y-face,.012); f=smax(f,face-.034-.016*smooth(.2,.06,r)-y,.010); f=smax(f,r-(rim-.006),.003)
        hub=smax(r-.064,np.abs(y-(face-.024))-.027,.016); return smin(f,hub,.022)
    P,T=extract(sp,np.array([-rim-.01,o-.13,-rim-.01]),np.array([rim+.01,o+.005,rim+.01]),.005 if detail>1 else .011,half=False); S=slim(dict(P=P,N=normals(sp,P),T=T),.45,.0003,.012)
    cap=turned(rev([(.0,o-.044),(.026,o-.045),(.031,o-.050),(.031,o-.065)]),24); out['Rim']=merge(lip,S); out['Trim']=cap
    out['Disc']=turned(rev([(.075,.012),(rim*.80,.012),(rim*.80,-.014),(.075,-.014)]),n)
    cal=lambda p:smax(smax(np.abs(np.hypot(p[...,0],p[...,2])-rim*.72)-.040,np.abs(np.arctan2(p[...,2],p[...,0]))-.42,.015),np.abs(p[...,1])-.036,.02)
    P,T=extract(cal,np.array([.05,-.06,-.16]),np.array([rim,.06,.16]),.012,half=False); return out,dict(P=P,N=normals(cal,P),T=T)

MATS=lambda paint:[dict(name='Paint',pbrMetallicRoughness=dict(baseColorFactor=[*paint,1],metallicFactor=.35,roughnessFactor=.38),extensions=dict(KHR_materials_clearcoat=dict(clearcoatFactor=1,clearcoatRoughnessFactor=.03)))]+[
 dict(name=n,pbrMetallicRoughness=dict(baseColorFactor=[*c,a],metallicFactor=m,roughnessFactor=r),**x) for n,c,a,m,r,x in [
 ('Trim',(.012,.012,.013),1,0,.45,{}),('Black',(.003,.003,.003),1,0,.9,{}),('Frit',(.004,.004,.005),1,0,.08,{}),('Glass',(.012,.016,.018),.62,0,.03,dict(alphaMode='BLEND')),
 ('Lens',(.9,.95,1),.14,0,.02,dict(alphaMode='BLEND')),('Glow',(.9,.95,1),1,0,.3,dict(emissiveFactor=[.9,.95,1])),('TailGlow',(.35,.004,.006),1,0,.12,dict(emissiveFactor=[.55,.01,.012])),
 ('LampBowl',(.02,.021,.023),1,.6,.35,{}),('Projector',(.25,.30,.36),1,.7,.05,{}),('Chrome',(.75,.76,.78),1,1,.14,{}),('Interior',(.012,.012,.014),1,0,.8,{}),('Seat',(.05,.022,.012),1,0,.6,{}),
 ('Badge',(.80,.81,.83),1,1,.16,{}),('Tyre',(.010,.010,.011),1,0,.88,{}),('Rim',(.42,.43,.45),1,.95,.24,{}),('Disc',(.28,.28,.29),1,1,.38,{}),('Caliper',(.75,.10,.02),1,0,.3,{})]]
def charts(q):
    """Split paint into flat view charts (right, left, top, nose and tail) and lay them out in one 2:1 atlas."""
    P,N,T=q['P'],q['N'],q['T']; C=P[T].mean(1); n=N[T].mean(1); s_=np.where((np.abs(n[:,0])>.62)&(np.abs(C[:,0])>.45),np.where(n[:,0]>0,0,1),np.where(n[:,1]>.12,2,np.where(n[:,2]<0,3,4))); out=[]
    X=lambda v:.02+.96*(v+2.25)/4.5
    for k in range(5):
        if not (s_==k).any(): continue
        m=pick(P,N,T,s_==k); x,y,z=m['P'].T
        m['uv']=[lambda:np.c_[X(-z)*1.0,.27-.24*y/1.3],lambda:np.c_[X(z),.55-.24*y/1.3],lambda:np.c_[X(z)*.70,.79+.20*x/1.05],lambda:np.c_[.86-.12*x/1.0,.80-.18*y/1.3],lambda:np.c_[.86+.12*x/1.0,1.0-.18*y/1.3]][k](); out.append(dict(m,mat='Paint'))
    return out
def slim(q,ratio,err,shade=.02):
    import meshoptimizer as mo,ctypes as C; from meshoptimizer._loader import lib
    f,z=C.POINTER(C.c_float),C.c_size_t; u32=C.POINTER(C.c_uint)
    lib.meshopt_simplifyWithAttributes.argtypes=[u32,u32,z,f,z,z,f,z,f,z,C.POINTER(C.c_ubyte),z,C.c_float,C.c_uint,f]     # the wheel declares these wrongly
    P=np.ascontiguousarray(q['P'],np.float32); N=np.ascontiguousarray(q['N'],np.float32); T=q['T'].reshape(-1).astype(np.uint32); out=np.zeros_like(T); e=np.zeros(1,np.float32)
    n=mo.simplify_with_attributes(out,T,P,N,np.full(3,shade,np.float32),target_index_count=int(len(T)*ratio)//3*3,target_error=err,options=4,result_error=e)
    t=out[:n].reshape(-1,3).astype(int); u,i=np.unique(t,return_inverse=True); return dict(q,P=q['P'][u],N=q['N'][u],T=i.reshape(-1,3),**{k:q[k][u] for k in ('uv','own') if q.get(k) is not None})
def slim_group(qs,ratio,err,shade):
    """Simplify all materials of a part as one surface. Each vertex knows its owner, so the pieces come apart again."""
    qs=[w for q in qs for w in weld(q)]; m=merge(*qs); m['own']=np.concatenate([np.full(len(q['P']),i) for i,q in enumerate(qs)]); m['uv']=np.vstack([q['uv'] if q.get('uv') is not None else np.zeros((len(q['P']),2)) for q in qs]); m=slim(m,ratio,err,shade); o=m['own'][m['T'][:,0]]; out=[]
    for i,q in enumerate(qs):
        t=m['T'][o==i]
        if len(t): u,k=np.unique(t,return_inverse=True); out.append(dict(P=m['P'][u],N=m['N'][u],T=k.reshape(-1,3),mat=q['mat'],**({'uv':m['uv'][u]} if q.get('uv') is not None else {})))
    return out
def weld(q):
    """Merge vertices that are identical in place, shading and uv."""
    k=np.hstack([np.round(q['P'],7),np.round(q['N'],3)]+([np.round(q['uv'],5)] if q.get('uv') is not None else [])); _,a,b=np.unique(k,axis=0,return_index=True,return_inverse=True); b=b.ravel()
    T=b[q['T']]; T=T[(T[:,0]!=T[:,1])&(T[:,1]!=T[:,2])&(T[:,2]!=T[:,0])]; return [dict(q,P=q['P'][a],N=q['N'][a],T=T,**({'uv':q['uv'][a]} if q.get('uv') is not None else {}))]
def join(ps):
    by={}
    for q in ps: by.setdefault(q['mat'],[]).append(q)
    return [dict(merge(*v),mat=k,**({'uv':np.vstack([m['uv'] for m in v])} if v[0].get('uv') is not None else {})) for k,v in by.items()]
#        share, millimetres, shading, parts left out
LODS=[(.42,.0007,.004,()),(.13,.004,.012,()),(.035,.014,.02,('Projector','Chrome','Seat'))]
def package(stem,paint=(.72,.10,.025),style='street',images=(),alloy=None,h=.016):
    c,parts=coupe(h,2,style); src={k:[w for q in join(v) for w in (charts(q) if q['mat']=='Paint' else [q])] for k,v in parts.items()}
    lat={0:.905-.122-.012,1:.946-.152-.012}; wh=[]
    for i,(a,w,rim) in enumerate(((c.FA,.245,.248),(c.RA,.305,.258))):
        o,cal=wheel(a[1],w,rim); g=lambda m,k:dict(P=m['P'][:,[1,2,0]],N=m['N'][:,[1,2,0]],T=m['T'],mat=k); src['wheel_'+'fr'[i]]=[g(m,k) for k,m in o.items()]; src['caliper_'+'fr'[i]]=[g(cal,'Caliper')]
    for l,(ratio,err,shade,skip) in enumerate(LODS):
        meshes={}
        for k,v in src.items():
            v=[q for q in v if q['mat'] not in skip]
            if v and not (l==2 and k in ('caliper_f','caliper_r')): meshes[k]=join(slim_group(v,{'badge':(1,.4,.12)[l],'interior':ratio*.4,'trim':ratio*(.25 if style=='race' else 1),'wheel_f':(.6,.22,.06)[l],'wheel_r':(.6,.22,.06)[l]}.get(k,ratio),err,shade))
        nodes=[dict(name=k,mesh=k) for k in meshes if k[:5] not in ('wheel','calip')]
        for i,a in enumerate((c.FA,c.RA)):
            for sd,n in ((1,'R'),(-1,'L')):
                t=[sd*(lat[i]+(c.wide*(1 if i else .7))),a[1],a[0]-CX]; q=[0,0,0,1] if sd>0 else [0,1,0,0]
                for kind in ('wheel','caliper'):
                    k=f'{kind}_'+'fr'[i]
                    if k in meshes: nodes.append(dict(name=f"{kind}_{'FR'[i]}{n}",mesh=k,translation=t,rotation=q))
        M=MATS(paint); by={m['name']:m for m in M}
        if alloy: by['Rim']['pbrMetallicRoughness'].update(baseColorFactor=[*alloy,1])
        if style!='street':
            by['Badge']['pbrMetallicRoughness'].update(baseColorFactor=[.008,.008,.009,1],metallicFactor=0,roughnessFactor=.12)
            by['Paint']['pbrMetallicRoughness'].update(baseColorFactor=[1,1,1,1],baseColorTexture=dict(index=0))
            if len(images)>1: M.append(dict(name='Eye',pbrMetallicRoughness=dict(baseColorTexture=dict(index=1),metallicFactor=0,roughnessFactor=.25),emissiveTexture=dict(index=1),emissiveFactor=[.35,.35,.35]))
        used={q['mat'] for v in meshes.values() for q in v}; M=[m for m in M if m['name'] in used]
        path=f'{stem}-lod{l}.glb'; glb.write(path,meshes,M,nodes,images); print(path,'triangles',sum(len(q['T']) for n in nodes for q in meshes[n['mesh']]),{k:sum(len(q['T']) for q in v) for k,v in meshes.items()},flush=True)
STYLES=dict(street=dict(paint=(.010,.085,.095)),race=dict(paint=(.62,.63,.62),alloy=(.03,.03,.032)),claude=dict(paint=(.68,.13,.045),alloy=(.55,.36,.13)))
if __name__=='__main__':
    import livery; out=[a for a in sys.argv[1:] if a not in STYLES] or ['.']
    for st in [a for a in sys.argv[1:] if a in STYLES] or STYLES: package(f'{out[0]}/coupe-{st}',style=st,images=livery.images(st),**STYLES[st])
