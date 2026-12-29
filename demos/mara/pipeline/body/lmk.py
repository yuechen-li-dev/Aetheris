import mediapipe as mp,cv2,numpy as np
o={};ims=[]
pm=mp.solutions.pose.Pose(static_image_mode=True,model_complexity=1);fm=mp.solutions.face_mesh.FaceMesh(static_image_mode=True,refine_landmarks=True,min_detection_confidence=.2)
for i in range(1,11):
    im=cv2.imread(f'b{i}.jpg');H,W=im.shape[:2];r=pm.process(im[:,:,::-1].copy());f=im.astype(float)
    edge=np.concatenate([f[:,:25].mean(1,keepdims=True),f[:,-25:].mean(1,keepdims=True)],1);t=np.linspace(0,1,W)[None,:,None];bg=cv2.GaussianBlur(edge,(1,61),0);bg=bg.reshape(H,2,3);bg=bg[:,:1]*(1-t)+bg[:,1:]*t;d=np.abs(f-bg);m=((d.max(2)>16)|((d.max(2)-d.min(2))>9)).astype(np.uint8);m[1505:]=0
    m=cv2.morphologyEx(m,cv2.MORPH_OPEN,np.ones((3,3)));m=cv2.morphologyEx(m,cv2.MORPH_CLOSE,np.ones((5,5)));n,l,s,_=cv2.connectedComponentsWithStats(m);m=(l==1+s[1:,4].argmax()).astype(np.uint8);inv=1-m;n,l,s,_=cv2.connectedComponentsWithStats(inv)
    for k in range(1,n):
        if s[k,4]<350: m[l==k]=1
    o[f'm{i}']=m
    if r.pose_landmarks: o[f'p{i}']=np.array([[q.x*W,q.y*H,q.visibility] for q in r.pose_landmarks.landmark])
    c=cv2.resize(im[:320,300:720],None,fx=2,fy=2,interpolation=2);q=fm.process(c[:,:,::-1].copy()).multi_face_landmarks
    if q: o[f'f{i}']=np.array([[a.x*c.shape[1]/2+300,a.y*c.shape[0]/2] for a in q[0].landmark])
    v=im.copy();v[m==0]=v[m==0]//3
    if r.pose_landmarks:
        for x,y,_ in o[f'p{i}']: cv2.circle(v,(int(x),int(y)),6,(0,255,0),-1)
    print(i,'pose' if r.pose_landmarks else '-', 'face' if q else '-',m.sum(),np.argwhere(m.any(1)).ravel()[[0,-1]]);ims.append(cv2.resize(v,(410,615)))
np.savez('obs.npz',**o);cv2.imwrite('../p.png',np.vstack([np.hstack(ims[:5]),np.hstack(ims[5:])]))
