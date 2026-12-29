import mediapipe as mp,cv2,numpy as np
fm=mp.solutions.face_mesh.FaceMesh(static_image_mode=True,refine_landmarks=True,min_detection_confidence=.2)
o={}
for n,p in [('c','c.png')]+[(str(i),f'ref/{i}.jpg') for i in range(1,7)]:
    im=cv2.imread(p);
    for pad in (0,300,600):
        q=cv2.copyMakeBorder(im,pad,pad,pad,pad,cv2.BORDER_REPLICATE);h,w=q.shape[:2]
        r=fm.process(cv2.cvtColor(q,cv2.COLOR_BGR2RGB)).multi_face_landmarks
        if r: break
    if not r: print(n,'none');continue
    a=np.array([[l.x*w-pad,l.y*h-pad,l.z*w] for l in r[0].landmark]);o[n]=a;print(n,a.shape,a.min(0).round(),a.max(0).round())
    for x,y,_ in a: cv2.circle(im,(int(x),int(y)),2,(0,255,0),-1)
    cv2.imwrite(f'lm_{n}.png',cv2.resize(im,(561,int(561*im.shape[0]/im.shape[1]))))
np.savez('lm.npz',**o)
fs=[f'lm_{n}.png' for n in o];im=[cv2.resize(cv2.imread(f),(450,562)) for f in fs];cv2.imwrite('lm_all.png',np.hstack(im))
