"""Measure and render the exchanged STEP nets. Python, SciPy, Pillow, ModernGL."""
import json
from pathlib import Path
import runpy
import sys
import numpy as np
from scipy.interpolate import BSpline
from PIL import Image, ImageDraw

design=runpy.run_path(str(Path(__file__).with_name("fit-coupe.py")))
from surf import grad


def unit(a):
    return a/np.linalg.norm(a,axis=-1,keepdims=True)


def evaluate(net,u,v):
    poles=np.array(net["poles"])*.001
    def along(a,k,t):
        s=BSpline(net[k],a,3)
        return s(t),s(t,1)
    row,du=along(poles,"u",u)
    p,dv=along(row.transpose(1,0,2),"v",v)
    du=BSpline(net["v"],du.transpose(1,0,2),3)(v)
    return p,unit(np.cross(du,dv))


def mask(loops):
    image=Image.new("L",(4096,2048),255)
    draw=ImageDraw.Draw(image)
    for i,loop in enumerate(loops):
        xy=[(round(u*4096),round(v*2048)) for u,v in loop]
        draw.polygon(xy,fill=i)
        if i:
            draw.line(xy+[xy[0]],fill=19,width=4 if i in (1,2,4,5) else 2)
    return image


def inspect(net,loops,*,holdout=False):
    if holdout:
        u,v=(np.arange(699)+.73)/699,(np.arange(372)+.27)/372
    else:
        u,v=(np.arange(486)+.37)/486,(np.arange(243)+.61)/243
    p,n=evaluate(net,u,v)
    # Use the wire coordinates for measurement. The texture is only for
    # presentation. Include the midspan of every trim in the error survey.
    from scipy.interpolate import NdBSpline
    x,y=np.meshgrid(u,v)
    use=np.zeros(x.shape,dtype=bool)
    rim=np.asarray(loops[0])
    for (a,b),(c,d) in zip(rim,np.roll(rim,-1,axis=0)):
        if b!=d:
            use^=((y>b)!=(y>d)) & (x<a+(y-b)*(c-a)/(d-b))
    mid=np.vstack([.5*(np.array(r)+np.roll(r,-1,axis=0)) for r in loops])
    support=NdBSpline((np.asarray(net["u"]),np.asarray(net["v"])),np.array(net["poles"])*.001,(3,3))
    edge_n=unit(np.cross(support(mid,nu=(1,0)),support(mid,nu=(0,1))))
    p,n=np.vstack((p[use],support(mid))),np.vstack((n[use],edge_n))
    n[:,1]*=np.where(p[:,1]<0,-1,1)
    p[:,1]=abs(p[:,1])
    c=design["Coupe"]()
    g=grad(c,p,eps=.00002)
    gap=abs(c(p))*1000/np.linalg.norm(g,axis=1)
    ref=unit(g)
    def angle(a,b):
        return np.degrees(np.arccos(np.clip((a*b).sum(1),-1,1)))
    eye=unit(np.array([-.69,.7,.25]))
    def highlight(a):
        return 2*(a@eye)[:,None]*a-eye
    print(len(p),"grid and edge samples. Median, p95, p99, max and worst location (mm)")
    for key,values in [("normal distance estimate mm",gap),("normal deg",angle(n,ref)),
                       ("reflection deg",angle(highlight(n),highlight(ref)))]:
        print(key,np.percentile(values,[50,95,99,100]),1000*p[values.argmax()])
    # A regression screen for this particular nominal survey, not a
    # qualification for modified designs or an interval bound.
    rays=angle(highlight(n),highlight(ref))
    if not (gap.max()<.1 and np.percentile(rays,99)<.3 and rays.max()<2):
        raise ValueError("Check the tight blends, station spacing and cladding cut")
    if np.any((n*ref).sum(1)<=0):
        raise ValueError("Reversed body normal")


def render(data,regions,dest):
    import moderngl as gl
    ctx=gl.create_standalone_context()
    program=ctx.program(vertex_shader="""
        #version 330
        in vec3 pos, norm;
        in vec2 tex;
        out vec3 p,n;
        out vec2 uv;
        uniform vec3 eye, right, up;
        void main(){
            p=pos; n=norm; uv=tex;
            vec3 d=pos-vec3(2.21,0,.62);
            float z=dot(d,eye);
            gl_Position=vec4(dot(d,right)/2.52,dot(d,up)/1.42,-z/4.,1.-z*.056);
        }""",fragment_shader="""
        #version 330
        in vec3 p,n;
        in vec2 uv;
        out vec4 color;
        uniform sampler2D regions;
        uniform vec3 eye;
        uniform int mode,kind;
        void main(){
            int m=kind;
            if(kind==0){
                m=int(texture(regions,uv).r*255.+.5);
                if(m==255) discard;
            }
            vec3 N=normalize(n);
            vec3 E=normalize(eye-(p-vec3(2.21,0,.62))*.056);
            if(dot(E,N)<0.) N=-N;
            vec3 R=reflect(-E,N);
            float stripe=R.z+.21*R.x;
            float value=sin(stripe*37.);
            float zebra=smoothstep(-.12,.12,value);
            float light=.46+.54*max(0.,dot(N,normalize(vec3(-.4,.45,.86))));
            float rim=pow(1.-dot(N,E),3.);
            vec3 base=vec3(.94,.275,.112);
            if(kind==0 && (m==0||m==3||m==6||m==7)){
                if(abs(p.y)>.032 && abs(p.y)<.19) base=vec3(1.,.91,.70);
                if(p.z<.215) base=vec3(.095,.10,.12);
            }
            if(m==1||m==2||m==4||m==5){
                base=vec3(.061,.097,.127);
                if((m==4||m==5) && abs(p.x-2.665-.35*(p.z-.95))<.015)base=vec3(.01);
            }
            if(m==8||m==9){
                base=vec3(.96,.96,.94);
                vec3 d=vec3(p.x,abs(p.y),p.z)-vec3(.280772,.643805,.672728);
                vec2 xy=vec2(dot(d,vec3(.27472,.96152,0))+.017,
                             dot(d,vec3(.659,-.188,.728))*.78);
                if(length(xy)<.059)base=vec3(.12,.43,.65);
                if(length(xy)<.047)base=vec3(.01,.017,.035);
                if(length(xy-vec2(-.014,.023))<.014)base=vec3(1.);
            }
            if(m==10||m==11||m==12||m==15||m==16||m==19||m==20)base=vec3(.029,.037,.05);
            if(m==13||m==23)base=vec3(.92,.055,.025);
            if(m==14||m==22)base=vec3(.54,.57,.61);
            if(m==21)base=vec3(.95,.69,.29);
            if(m==24)base=vec3(.105,.11,.122);
            float shine=(m==20||m==19||m==10||m==24)? .04:.26;
            float softbox=smoothstep(.78,.81,stripe)*(1.-smoothstep(.90,.96,stripe));
            softbox+=.43*exp(-abs(stripe-.22)*15.);
            vec3 sky=mix(vec3(.20,.22,.27),vec3(.76,.87,1),smoothstep(-.2,.3,R.z));
            vec3 c=base*light+shine*(softbox+sky*(.20+rim*1.8));
            if(mode==1 && kind==0)c=mix(vec3(.042,.065,.10),vec3(.92,.96,1),zebra);
            if(mode==1 && kind!=0)c=vec3(.27,.30,.32)*light;
            color=vec4(c,1.);
        }""")
    texture=ctx.texture(regions.size,1,regions.tobytes())
    texture.filter=(gl.NEAREST,gl.NEAREST)
    texture.use()
    ctx.enable(gl.DEPTH_TEST)
    size=(2400,1350)
    fb=ctx.simple_framebuffer(size)
    fb.use()
    draws=[]
    names=["Skin"]+[n for n,_,_ in design["accessories"]()]
    if len(names)!=len(data["nets"]):
        raise ValueError("Panel inventory changed")
    for name,net in zip(names,data["nets"]):
        u,v=(np.linspace(0,1,k) for k in ((1281,641) if name=="Skin" else (65,33)))
        p,n=evaluate(net,u,v)
        uv=np.stack(np.meshgrid(u,v),-1)
        points=ctx.buffer(np.concatenate((p,n,uv),-1).astype("f4"))
        a=np.arange(len(u)*len(v),dtype="i4").reshape(len(v),len(u))[:-1,:-1].ravel()
        indices=ctx.buffer((a[:,None]+np.array([0,1,len(u),1,len(u)+1,len(u)],"i4")).astype("i4"))
        vao=ctx.vertex_array(program,[(points,"3f 3f 2f","pos","norm","tex")],indices)
        kind=next((k for s,k in [("Skin",0),("Tyre",24),("Hub",21),("Spoke",21),("Rim",21),
                                 ("Brake",22),("Exhaust",22),("Mirror",25),("Caliper",23),
                                 ("Handle",25)] if s in name),20)
        draws.append((vao,kind))
    for key,direction,mode in [("front",[-1.1,1,.30],0),("nose",[-1,.18,.18],0),("rear",[.85,-1,.46],0),
                               ("zebra",[-.52,1,.48],1),("tail",[.62,-1,.63],1),
                               ("side",[0,1,.045],1),("top",[0,.001,1],1)]:
        eye=unit(np.array(direction))
        right=unit(np.cross([0,0,1],eye))
        program["eye"].value=tuple(eye)
        program["right"].value=tuple(right)
        program["up"].value=tuple(np.cross(eye,right))
        program["mode"].value=mode
        fb.clear(.90,.92,.94)
        for vao,k in draws:
            program["kind"].value=k
            vao.render()
        image=Image.frombytes("RGB",size,fb.read(components=3)).transpose(Image.Transpose.FLIP_TOP_BOTTOM)
        image.save(dest/(key+".png"))
        image.thumbnail((740,420))
        image.save(dest/(key+"-small.png"))
    # A four-view reflection sheet on a single scale.
    review=Image.new("RGB",(3200,1800))
    for i,key in enumerate(("zebra","tail","side","top")):
        with Image.open(dest/(key+".png")) as view:
            review.paste(view.resize((1600,900),Image.Resampling.LANCZOS),((i%2)*1600,(i//2)*900))
    review.save(dest/"reflections.png")
    review.thumbnail((940,530))
    review.save(dest/"reflections-small.png")


if __name__=="__main__":
    path=Path(sys.argv[1])
    data=json.loads(path.read_text())
    if "--render-only" not in sys.argv:
        inspect(data["nets"][0],data["loops"],holdout="--holdout" in sys.argv)
    if "--measure-only" not in sys.argv:
        render(data,mask(data["loops"]),path.parent)
