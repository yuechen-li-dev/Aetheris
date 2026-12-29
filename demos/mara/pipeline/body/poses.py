from posem import *
W_={n:i for i,n in enumerate(J)};nz=lambda a:np.array(a,float)/np.linalg.norm(a)
def pts(m): D,t=delta(m);return np.einsum('nab,nb->na',D,Jp)+t
ARMP=['uparm_twist','uparm_ry','uparm_rz','elbow_bend','lowarm_twist','wrist_ry','wrist_rz']
from scipy.optimize import least_squares
def arm(m,s,up,fore,hand,side,clav=(-.11,-.22),grip=.35,limit=True):
    """aim one arm by directions, written for her left (+x); mirrored for the right"""
    mx=np.array([1 if s=='l' else -1,1,1.]);up,fore,hand,side=[nz(np.array(v)*mx) for v in(up,fore,hand,side)];m=m.copy();ix=[AI[f'{s}_{n}'] for n in ARMP]
    m[AI[f'{s}_clavicle_ry']],m[AI[f'{s}_clavicle_rz']]=clav
    for f_,g in(('index',.8),('middle',1.),('ring',1.1),('pinky',1.15)):
        for k_,h in((1,.8),(2,1.),(3,.7)): m[AI[f'{s}_{f_}{k_}_rz']]=grip*g*h
    m[AI[f'{s}_index1_ry']]+=0
    r=np.array([.0,0,0,-.2,-.6,0,0]) if limit else M0[ix]
    def f(q):
        n=m.copy();n[ix]=q;p=pts(n);a=lambda j:p[W_[f'{s}_{j}']];hd=nz(a('middle1')-a('wrist'));sd=a('index1')-a('pinky1');sd=nz(sd-(sd@hd)*hd);sg=side-(side@hd)*hd;return np.r_[3*(nz(a('lowarm')-a('uparm'))-up),3*(nz(a('wrist')-a('lowarm'))-fore),1.2*(hd-hand),1.2*(sd-nz(sg)),.05*(q-M0[ix]),3*np.maximum(abs(q[5:])-[.6,1.1],0),3*np.maximum(abs(q[4:5]+.6)-1.6,0)]
    best=min((least_squares(f,M0[ix]+np.array(d)) for d in([0]*7,[0,.6,.6,.5,.5,0,0],[-1,.5,.5,1.,0,0,0],[.8,-.5,.5,.8,1,0,0])),key=lambda o:o.cost);m[ix]=best.x;print('  ',s,'arm miss',np.sqrt(best.cost).round(2),dict(zip(ARMP,best.x.round(2))));return m
NT=M0.copy()
for s_ in 'lr':
    for n_ in TH: NT[AI[f'{s_}_{n_}']]*=0.
    NT[AI[f'{s_}_thumb2_rz']]=.15
def base_(**k):
    m=NT.copy()
    for n,v in k.items():
        for q in ([n] if n in AI else ['l_'+n,'r_'+n]): m[AI[q]]=m[AI[q]]+v
    return m
def both(m,*a,**k): return arm(arm(m,'l',*a,**k),'r',*a,**k)
def build():
    O={};d=(0,-1,.05)
    O['Relaxed']=arm(arm(base_(root_rz=.045,spine_lean0=.05,spine_lean1=.03,l_upleg_ry=.085,r_upleg_ry=-.05,r_upleg_rz=-.20,r_knee_bend=.30,r_foot_bend=-.02,r_upleg_twist=-.10),'l',(.20,-1,-.06),(.05,-1,.20),(-.03,-1,.12),(-.25,0,1),clav=(-.16,-.2)),'r',(.24,-1,-.08),(.03,-1,.22),(-.02,-1,.15),(-.25,0,1),clav=(-.12,-.2))
    O['A-pose']=base_()
    O['T-pose']=both(base_(),(1,.0,0),(1,0,.02),(1,-.02,0),(0,0,1),clav=(.22,-.1),grip=.05)
    O['Walk']=arm(arm(base_(l_upleg_rz=-.42,l_knee_bend=.12,l_foot_bend=-.18,r_upleg_rz=.36,r_knee_bend=.38,r_foot_bend=.32,root_ry=.08,spine_twist0=-.10,spine_twist1=-.10,upleg_ry=.04),'l',(.18,-1,-.38),(.06,-1,.02),(0,-1,.10),(-.25,0,1),clav=(-.13,-.3)),'r',(.16,-1,.26),(-.02,-1,.75),(-.05,-1,.6),(-.35,.3,1),clav=(-.13,-.1))
    O['Hands on hips']=both(base_(l_upleg_ry=-.05,r_upleg_ry=-.05),(.80,-1,-.22),(-.80,-.30,.16),(-.62,-.72,.30),(-.2,.5,1),clav=(-.02,-.25),grip=.45)
    O['Arms up']=both(base_(spine_bend1=-.08),(.40,1,.02),(-.08,1,.08),(-.05,1,.05),(-.35,.0,1),clav=(.5,-.12),grip=.15)
    O['Wave']=arm(arm(base_(root_rz=-.03,spine_lean0=-.03,r_upleg_ry=.05),'r',(.95,-.18,.12),(.18,1,.22),(.12,1,.05),(-1,0,.15),clav=(.1,-.12),grip=.08),'l',(.20,-1,-.06),(.05,-1,.20),(-.03,-1,.12),(-.25,0,1),clav=(-.16,-.2))
    O['Sit']=both(base_(upleg_rz=-1.48,knee_bend=1.42,upleg_ry=.0,upleg_twist=.02,spine_bend0=.08,spine_bend1=.05),(.14,-1,.26),(-.10,-.60,1),(-.10,-.22,1),(-1,.12,.0),clav=(-.13,-.15),grip=.25)
    return O
if __name__=='__main__':
    O=build();np.savez('poses.npz',**{k:v for k,v in O.items()});from showv import rend
    W8=sw*(sw>1e-5);rows=[]
    for n,m in O.items():
        D,t=delta(m);X=np.einsum('vj,vjab,vb->va',W8,D[si],V)+np.einsum('vj,vja->va',W8,t[si]);X[:,1]+=23.2-X[:,1].min();rend(X,[25,115] if n not in('A-pose','T-pose') else [0,90],'t.png',H=560,W=330,c=(0,100,0),h=195);im=cv2.imread('t.png',0);cv2.putText(im,n,(8,24),0,.7,255,2);rows.append(im)
    cv2.imwrite('../p.png',np.vstack([np.hstack(rows[:4]),np.hstack(rows[4:])]))
