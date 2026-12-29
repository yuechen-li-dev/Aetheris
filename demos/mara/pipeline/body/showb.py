from fitb import *
def sheet(Vs,cs,out,sel=range(10)):
    rows=[]
    for i in sel:
        V=Vs[i in TP];_,m,h=outline(V,cs[i]) if i not in TP else outline(V,cs[i],3,faces[FNA]);h=np.where(h>=0,FI[np.maximum(h,0)],-1) if i in TP else h;im=cv2.imread(f'b{i+1}.jpg');a=cv2.resize(im,(m.shape[1],m.shape[0]));a[cv2.morphologyEx(m,cv2.MORPH_GRADIENT,np.ones((2,2)))>0]=(0,255,0)
        n=np.cross(V[faces][:,1]-V[faces][:,0],V[faces][:,2]-V[faces][:,0]);n/=np.linalg.norm(n,axis=1)[:,None]+1e-9;n=n@Ro.from_euler('YXZ',[-cs[i][0],cs[i][1],cs[i][2]]).as_matrix().T;g=np.where(h>=0,np.clip(n[h]@[-.4,.5,.77],0,1)*190+45,20).astype(np.uint8);rows.append(np.vstack([a,cv2.cvtColor(g,8)]))
    cv2.imwrite(out,np.hstack(rows))
if __name__=='__main__':
    z=np.load('fitb.npz')['z'];x,cs=z[:NB],z[NB:].reshape(NV,6);Vs=[skin(rest(x),*fk(x,t)[:2]) for t in(0,1)];sheet(Vs,cs,'../p.png',[6,8,5,1,9,0]);print(np.degrees(cs[:,:3]).round(1),np.exp(cs[:,5]).round(2));print('height',np.ptp(Vs[0][:,1]).round(1),'ids',x[:nI].round(1))
