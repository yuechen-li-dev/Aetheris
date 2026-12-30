"""Wide, square-shouldered capitals drawn as exact distances: cap height 1, one stroke weight, flat ends."""
import numpy as np
T=.185                      # stroke
def rr(u,v,x0,x1,y0,y1,r):  # rounded rectangle
    qx=np.abs(u-(x0+x1)/2)-(x1-x0)/2+r; qy=np.abs(v-(y0+y1)/2)-(y1-y0)/2+r
    return np.hypot(np.maximum(qx,0),np.maximum(qy,0))+np.minimum(np.maximum(qx,qy),0)-r
bx=lambda u,v,x0,x1,y0,y1:rr(u,v,x0,x1,y0,y1,1e-6)
def ring(u,v,x0,x1,y0,y1,r): return np.maximum(rr(u,v,x0,x1,y0,y1,r),-rr(u,v,x0+T,x1-T,y0+T*.92,y1-T*.92,max(r-T,.03)))
def C(u,v): return np.maximum(ring(u,v,0,1.36,0,1,.30),-bx(u,v,1.36-T*1.6,2,.315,.685))
def L(u,v): return np.minimum(bx(u,v,0,T,0,1),bx(u,v,0,1.10,0,T*.92))
def A(u,v):
    w=1.50; s=(w-.30)/2; n=np.hypot(1,s); h=np.abs(u-w/2); outer=(h-.15-s*(1-v))/n; inner=(h-.15-s*(1-v))/n+T*1.02
    legs=np.maximum(outer,-inner); bar=np.maximum(np.abs(v-.285)-T*.43,outer); return np.maximum(np.maximum(np.minimum(legs,bar),v-1),-v)
def U(u,v): return np.maximum(np.minimum(np.maximum(ring(u,v,0,1.32,0,1.6,.30),v-1),9),v-1)
def D(u,v):
    o=np.maximum(rr(u,v,-.6,1.38,0,1,.34),-u); i=np.maximum(rr(u,v,-.6,1.38-T,T*.92,1-T*.92,.17),T-u); return np.maximum(o,-i)
def E(u,v): return np.minimum(np.minimum(bx(u,v,0,T,0,1),bx(u,v,0,1.16,0,T*.92)),np.minimum(bx(u,v,0,1.16,1-T*.92,1),bx(u,v,0,1.08,.5-T*.43,.5+T*.43)))
W=dict(C=1.36,L=1.10,A=1.50,U=1.32,D=1.38,E=1.16); F=dict(C=C,L=L,A=A,U=U,D=D,E=E)
KERN={'LA':-.20,'AU':-.10}  # optical spacing: open shapes sit closer
def layout(text,track=.42):
    x=0; out=[]
    for i,ch in enumerate(text):
        if i: x+=track+KERN.get(text[i-1]+ch,0)
        out.append((ch,x)); x+=W[ch]
    return out,x
def distance(text,u,v,track=.42):
    """u runs from the start of the word."""
    f=np.full(np.shape(u),9.); 
    for ch,x in layout(text,track)[0]: f=np.minimum(f,F[ch](u-x,v))
    return f
