import numpy as np
from surf import *
class Coupe:
    """An original rear-engined fastback. Few numbers, each a named curve."""
    L=4.42; FA=(.985,.333); RA=(3.425,.345); RF=.366; RR=.380
    def __init__(s,wide=0.0):
        s.wide=wide
        s.hood=curve((.0,.50),(.35,.645),(.75,.752),(1.15,.83),(1.5,.88),(2.2,.915),(3.0,.915),(3.5,.905),(3.95,.872),(4.25,.868),(4.45,.872))
        s.ridge=curve((.0,.115),(.35,.118),(.7,.108),(1.05,.078),(1.5,.030),(2.0,.0),(2.8,.0),(3.3,.008),(4.0,.0),(4.5,-.01))
        s.halfw=curve((.0,.83),(.45,.872),(.985,.905),(1.55,.872),(2.1,.866),(2.7,.888),(3.35,.946),(3.9,.922),(4.45,.83))
        s.roof=curve((1.5,1.165),(1.95,1.26),(2.35,1.293),(2.75,1.272),(3.15,1.198),(3.55,1.085),(3.95,.955),(4.2,.880),(4.45,.81))
        s.belt=curve((1.2,.66),(1.6,.735),(2.1,.768),(2.6,.755),(3.0,.700),(3.4,.605),(3.8,.49),(4.2,.37),(4.5,.28))
        s.nosez=curve((.05,.10),(.18,.045),(.32,.008),(.45,.0),(.56,.018),(.68,.10),(.80,.25),(.95,.50))
        s.tailz=curve((.05,.20),(.18,.11),(.32,.045),(.5,.008),(.64,.0),(.76,.025),(.86,.085),(1.0,.22))
        s.top=unit(s._top); s.side=unit(s._side); s.front=unit(s._front); s.rear=unit(s._rear); s.screen=unit(s._screen); s.lid=unit(s._lid); s.pane=unit(s._pane)
    def r(s,p,a): return np.hypot(p[...,0]-a[0],p[...,2]-a[1])
    def _top(s,p):
        x,y,z=p[...,0],p[...,1],p[...,2]
        u=y/.665; bump=np.where(u<1.9,.5-.5*np.cos(np.pi*np.clip(u,0,2)),0)
        return z-(s.hood(x)+s.ridge(x)*bump**1.35-.028*(y/.7)**2)
    def _side(s,p):
        x,y,z=p[...,0],p[...,1],p[...,2]
        w=s.halfw(x)+s.wide*(np.exp(-((x-.985)/.5)**4)*.7+np.exp(-((x-3.42)/.62)**4)); d=z-.50
        crown=np.where(d>0,.30*d*d+.55*np.maximum(d,0)**3,.42*d*d)
        door=np.exp(-((x-2.18)/.62)**4); scoop=-.024*door*np.exp(-((z-.30)/.105)**2)
        fl=lambda a,R,g:g*np.exp(-(np.maximum(s.r(p,a)-R,0)/.085)**2)*smooth(-.35,.05,z-a[1]+.0)
        return y-(w-crown+scoop+fl(s.FA,s.RF,.020)+fl(s.RA,s.RR,.022))
    def _front(s,p):
        x,y,z=p[...,0],p[...,1],p[...,2]; u=y/.88
        return -(x-(.0+.13*u**2+.30*u**4+s.nosez(z)))
    def _rear(s,p):
        x,y,z=p[...,0],p[...,1],p[...,2]; u=y/.9
        return x-(s.L-.10*u**2-.24*u**4-s.tailz(z))
    def _screen(s,p):
        x,y,z=p[...,0],p[...,1],p[...,2]; t=x-1.255-.30*y*y
        return z-(.852+.585*t-.09*t*t)
    def _lid(s,p):
        x,y,z=p[...,0],p[...,1],p[...,2]
        return z-(s.roof(x)-.085*(y/.6)**2-.03*(y/.6)**4)
    def _pane(s,p):
        x,y,z=p[...,0],p[...,1],p[...,2]; d=z-.92
        return y-(s.belt(x)-.34*d-.42*d*np.abs(d))
    def lower(s,p):
        x,y,z=p[...,0],p[...,1],p[...,2]
        k=.20+.10*smooth(2.6,3.4,x)
        f=smax(s.top(p),s.side(p),k); f=smax(f,s.front(p),.17); f=smax(f,s.rear(p),.13-.085*smooth(.66,.84,z))
        return smax(f,(.135+.02*smooth(3.6,4.4,x))-z,.05)
    def cabin(s,p):
        f=smax(s.lid(p),s.screen(p),.17); f=smax(f,s.pane(p),.15)
        return smax(smax(f,.80-p[...,2],.05),s.rear(p),.05)
    def __call__(s,p):
        x=p[...,0]; k=.035+.13*smooth(2.75,3.9,x)+.02*smooth(1.6,1.2,x)
        return smin(s.lower(p),s.cabin(p),k)
    box=(np.array([-.05,0,.08]),np.array([4.5,1.02,1.36]))
