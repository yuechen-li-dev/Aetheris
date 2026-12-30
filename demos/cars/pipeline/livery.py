"""Artwork in the coupe's atlas (4096x4096). Positions are car metres through the same maps as build.charts."""
import io,os,letters,numpy as np
from PIL import Image,ImageDraw,ImageFont
S=4096,4096
X=lambda v:.02+.96*(v+2.25)/4.5
MAP=dict(right=lambda z,y:(X(-z),.27-.24*y/1.3),left=lambda z,y:(X(z),.55-.24*y/1.3),top=lambda z,x:(X(z)*.70,.79+.20*x/1.05),nose=lambda x,y:(.86-.12*x,.80-.18*y/1.3),tail=lambda x,y:(.86+.12*x,1-.18*y/1.3))
px=lambda c,a,b:(MAP[c](a,b)[0]*S[0],MAP[c](a,b)[1]*S[1])
rgb=lambda c:tuple(int(round(255*(12.92*v if v<.0031308 else 1.055*v**(1/2.4)-.055))) for v in c)
def png(im): b=io.BytesIO(); im.save(b,'PNG',optimize=True); return (b.getvalue(),'image/png')
def font(n):
    for f in ('DejaVuSans-BoldOblique','DejaVuSans-Bold'):
        for d in ('/usr/share/fonts/truetype/dejavu/',): 
            if os.path.exists(d+f+'.ttf'): return ImageFont.truetype(d+f+'.ttf',n)
    return ImageFont.load_default(n)
def poly(d,c,pts,fill): d.polygon([px(c,*p) for p in pts],fill=fill)
def stripe(d,x0,x1,fill,z0=-2.3,z1=2.3):
    for s in (1,-1): poly(d,'top',[(z0,s*x0),(z1,s*x0),(z1,s*x1),(z0,s*x1)],fill)
    a=np.linspace(0,1.3,2)
    for s in (1,-1):
        for c in ('nose','tail'): poly(d,c,[(s*x0,0 if c=='nose' else .766),(s*x1,0 if c=='nose' else .766),(s*x1,1.3),(s*x0,1.3)],fill)
def lettering(im,c,z,y,h,text,fill,flip=False):
    f=font(400); w=Image.new('L',(int(f.getlength(text))+80,520),0); ImageDraw.Draw(w).text((40,40),text,font=f,fill=255); w=w.crop(w.getbbox())
    H=h*.24/1.3*S[1]; Wd=h*w.width/w.height*.96/4.5*S[0]; w=w.resize((int(Wd),int(H)),Image.LANCZOS); p=px(c,z,y); im.paste(Image.new('RGB',w.size,fill),(int(p[0]-w.width/2),int(p[1]-w.height/2)),w)
def name(im,c,z,y,h,fill,track=.62):
    """The CLAUDE wordmark in the same letters as the tail badge."""
    w=letters.layout('CLAUDE',track)[1]; a,b=px(c,z,y); sx,sy=h*.96/4.5*S[0],h*.24/1.3*S[1]; n,m=int(w*sx)+4,int(sy)+4; U,V=np.meshgrid((np.arange(n)+.5-2)/sx,1-(np.arange(m)+.5-2)/sy)
    k=np.clip(.5-letters.distance('CLAUDE',U,V,track)*sy,0,1); im.paste(Image.new('RGB',(n,m),fill),(int(a-n/2),int(b-m/2)),Image.fromarray((k*255).astype(np.uint8)))
def images(style):
    if style=='street': return ()
    if style=='race':
        im=Image.new('RGB',S,rgb((.60,.61,.60))); d=ImageDraw.Draw(im); o=rgb((.80,.16,.02)); k=rgb((.012,.014,.018))
        stripe(d,.10,.235,k); stripe(d,.255,.28,o)
        for c,s in (('right',1),('left',-1)):
            poly(d,c,[(-.75,.28),(1.05,.28),(1.05,.36),(-.75,.33)],k); poly(d,c,[(-.75,.345),(1.05,.38),(1.05,.40),(-.75,.355)],o); lettering(im,c,.0,.52,.20,'07',k); name(im,c,.0,.311,.034,rgb((.8,.8,.8)))
        return (png(im),)
    im=Image.new('RGB',S,rgb((.68,.13,.045))); d=ImageDraw.Draw(im); cr=rgb((.86,.78,.62))
    stripe(d,.055,.150,cr,-2.3,2.3); stripe(d,.170,.185,cr)
    for c in ('right','left'):
        t=np.linspace(0,1,40); z=-.86+1.95*t; m=.47+.05*np.sin(t*np.pi*1.1); w=.075*np.sin(np.pi*np.clip(t*1.02,0,1))**.55
        poly(d,c,list(zip(z,m+w))+list(zip(z[::-1],(m-w)[::-1])),cr); lettering(im,c,.10,.515,.075,'Claude-mobile',rgb((.42,.07,.025)))
    # round cheeks either side of the smile
    for s in (1,-1):
        a,b=px('nose',s*.60,.47); 
    e=Image.new('RGB',(1024,1024),rgb((.90,.87,.80))); q=ImageDraw.Draw(e); C=lambda x,y,rx,ry,f:q.ellipse((x-rx,y-ry,x+rx,y+ry),fill=f)
    x,y=455,545; C(x,y,300,262,rgb((.01,.05,.055))); C(x,y,282,246,rgb((.03,.32,.33))); C(x,y+30,235,190,rgb((.07,.50,.48))); C(x,y,142,124,rgb((.004,.006,.008))); C(x-90,y-120,70,58,(255,255,255)); C(x+105,y+95,32,27,(235,250,250))
    return (png(im),png(e))
