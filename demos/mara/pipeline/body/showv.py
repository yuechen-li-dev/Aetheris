from fitb import *
def rend(V,yaws,out,H=900,W=620,n0=None,c=(0,82,0),h=185,F=faces):
    vn=np.zeros_like(V);pn=np.cross(V[F][:,1]-V[F][:,0],V[F][:,2]-V[F][:,0])
    for k in range(3): np.add.at(vn,F[:,k],pn)
    vn/=np.linalg.norm(vn,axis=1)[:,None]+1e-9;sc=scene(V,F);rows=[]
    for y in yaws:
        t=np.radians(y);r=np.array([np.cos(t),0,-np.sin(t)]);f=np.array([np.sin(t),0,np.cos(t)]);u,w=np.meshgrid((np.arange(W)-W/2)*h/H,(H/2-np.arange(H))*h/H);o=np.array(c)+u.reshape(-1,1)*r+w.reshape(-1,1)*np.array([0,1,0])+f*200;d=np.tile(-f,(len(o),1));q=sc.run(o.astype(np.float32),d.astype(np.float32),query='INTERSECT');n=vn[F[np.maximum(q,0)]].mean(1);g=np.clip(n@(r*-.45+np.array([0,.5,0])+f*.74),0,1)*185+42;g[q<0]=20;rows.append(g.reshape(H,W).astype(np.uint8))
    cv2.imwrite(out,np.hstack(rows))
if __name__=='__main__': rend(np.load('bodyA.npz')['V'],[0,40,90,180],'../p.png')
