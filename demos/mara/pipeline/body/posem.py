from fitb import *
B=np.load('bodyA.npz');x_,Rb,sc,tr,V,Jp=B['x'],B['Rb'],float(B['sc']),B['tr'],B['V'],B['J']
def mvec(x,t=0):   # the fitted figure's full parameter vector
    global fkm;keep=fkm;r=[]
    import fitb
    def g(m): r.append(m.copy());return keep(m)
    fitb.fkm=g;fk(x,t);fitb.fkm=keep;return r[0]
M0=B['bind'] if 'bind' in B else mvec(x_)   # rebind.py stores its own reference pose
def world(m):
    jp=(PT@m).reshape(-1,7);A,b,T=fkm(m);S=np.cbrt(np.linalg.det(A)/IB[:,7]**3);G=np.einsum('nab,nbc->nac',A,np.linalg.inv(IBm*IB[:,7,None,None]));return G,T   # joint frames incl. scale
G0,T0=world(M0);G0i=np.linalg.inv(G0)
def delta(m,seat=None):   # page-space matrices bind -> posed
    G,T=world(m);D=np.einsum('nab,nbc->nac',G,G0i);t=T-np.einsum('nab,nb->na',D,T0)
    Dp=np.einsum('ba,nbc,cd->nad',Rb,D,Rb);a=-sc*tr@Rb.T   # X=sc*(p-tr)Rb^T
    X0=(sc*(-tr))@Rb.T;tp=((np.einsum('nab,b->na',D,X0)+t)@Rb)/sc+tr;return Dp,tp
