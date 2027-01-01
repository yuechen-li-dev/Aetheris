"""Rebuild the editable coupe survey from the original demo equations. Distances in metres here."""
from pathlib import Path
import sys
import numpy as np
sys.path.insert(0, str(Path(__file__).resolve().parents[1]/"demos/cars/pipeline"))
from coupe import Coupe
from surf import smooth, smax


class Skin(Coupe):
    # Continue the skin past the sill so the open sheet can be trimmed there.
    def lower(self, p):
        x, z = p[..., 0], p[..., 2]
        f = smax(self.top(p), self.side(p), .20+.10*smooth(2.6, 3.4, x))
        f = smax(smax(f, self.front(p), .17), self.rear(p), .13-.085*smooth(.66, .84, z))
        return f


skin = Skin()
eye = np.array([2.21, 0., -1.])


def solve(origin, direction, lo, hi):
    for _ in range(30):
        t = (lo+hi)/2
        p = origin+direction*np.asarray(t)[..., None]
        inside = skin(p) < 0
        lo, hi = np.where(inside, t, lo), np.where(inside, hi, t)
    return p


def survey(n=480, m=134):
    u, v = np.mgrid[-2.05:2.05:complex(n+1), 0:.85:complex(m+1)]
    return solve(eye, np.stack((u, v, np.ones_like(u)), -1), .6, 2.4)[..., 2]


def chart(p):
    return (p[:, :2]-eye[:2])/(1+p[:, 2:])


def sill():
    # Stop at the cladding, before the field blends into the underside.
    # Keep 10 mm beyond the 50 mm transition even between trim vertices.
    def hem(x):
        return .195+.020*smooth(3.6,4.4,x)
    # Keep the last edge of each opening on the sill. Sample each arch
    # in its own side elevation, then lift the intervening rockers.
    def arch(a, r):
        x=np.array([a[0]-r,a[0]+r])
        for _ in range(8):
            t=np.arcsin((a[1]-hem(x))/r)
            x=a[0]+np.array([-1,1])*r*np.cos(t)
        angle = np.linspace(np.pi+t[0], -t[1], 81)
        return np.c_[a[0]+r*np.cos(angle), angle*0, a[1]+r*np.sin(angle)]
    a, b = arch(skin.FA, skin.RF), arch(skin.RA, skin.RR)
    middle = np.linspace(a[-1], b[0], 41)[1:-1]
    middle[:,2]=hem(middle[:,0])
    sides = solve(np.vstack((a, middle, b)), np.array([0, 1, 0]), .4, 1.)
    def end(angle, stop):
        t = np.linspace(angle, stop, 65)[:-1]
        z=hem(2.21+2*np.cos(t))
        for _ in range(4):
            p=solve(np.c_[2.21+0*t,0*t,z], np.c_[np.cos(t), np.sin(t), 0*t], .3, 2.6)
            z=hem(p[:,0])
        return p
    def az(p):
        return np.arctan2(p[1], p[0]-2.21)
    half = chart(np.vstack((end(np.pi, az(sides[0])), sides, end(0, az(sides[-1]))[::-1])))
    return symmetric(half)


def symmetric(a):
    a = np.array(a)
    return np.vstack((a, a[-2:0:-1]*[1, -1]))


def outlines():
    from scipy.interpolate import CubicSpline
    from surf import settle
    yield "SillAndArches", sill()

    def closed(a, n=64):
        p = np.vstack((a, a[0]))
        t = np.r_[0, np.linalg.norm(np.diff(p, axis=0), axis=1).cumsum()]
        return CubicSpline(t, p, bc_type="periodic")(np.linspace(0, t[-1], n, endpoint=False))

    def paired(name, p):
        yield name+"Left", p
        yield name+"Right", p*[1, -1]

    def top(points):
        a = closed(symmetric(points), 96)
        p = solve(np.c_[a[:, 0], abs(a[:, 1]), np.zeros(len(a))], np.array([0, 0, 1]), .3, 1.4)
        p[:, 1] = a[:, 1]
        return chart(p)

    yield "Windshield", top([(1.345,0),(1.352,.2),(1.392,.42),(1.452,.605),(1.50,.625),
                              (1.72,.575),(1.945,.505),(1.925,.3),(1.915,0)])
    yield "RearGlass", top([(2.93,0),(2.935,.25),(2.96,.445),(3.,.462),(3.35,.415),
                             (3.62,.350),(3.655,.30),(3.675,.15),(3.68,0)])
    yield "Hood", top([(.35,0),(.36,.29),(.40,.425),(.715,.47),(1.17,.51),(1.28,.48),
                       (1.26,.32),(1.232,0)])

    def side(points):
        a = closed(points, 96)
        return chart(solve(np.c_[a[:,0], a[:,0]*0, a[:,1]], np.array([0,1,0]), .36, 1.))

    yield from paired("Glass", side([(1.665,.952),(2.02,1.150),(2.30,1.200),(2.62,1.183),
                                     (2.92,1.110),(3.13,1.005),(3.10,.972),(2.60,.955),(2.1,.945)]))
    yield from paired("Door", side([(1.52,.85),(1.60,.895),(2.05,.897),(2.58,.896),(2.66,.86),
                                    (2.66,.72),(2.62,.41),(2.55,.295),(2.28,.28),(1.66,.275),
                                    (1.52,.30),(1.50,.44),(1.51,.70)]))
    axis = np.array([-.70,.20,.685])
    axis /= np.linalg.norm(axis)
    c = settle(skin, np.array([[.262,.655,.70]]),20)[0]
    u = np.cross([0,0,1.],axis)
    u /= np.linalg.norm(u)
    t = np.linspace(0, 2*np.pi, 64, endpoint=False)[:,None]
    p = c+.098*u*np.cos(t)+.126*np.cross(axis,u)*np.sin(t)
    yield from paired("Lamp", chart(solve(p,axis,-.16,.16)))

    def fascia(points, rear=False):
        a = closed(points)
        p = solve(np.c_[a[:,0]*0+2.21, abs(a[:,1]), a[:,0]], np.array([1 if rear else -1,0,0]), .98, 2.4)
        p[:,1] = a[:,1]
        return chart(p)
    yield "Intake", fascia(symmetric([(.222,0),(.232,.15),(.268,.29),(.352,.418),(.372,.43),
                                      (.372,.415),(.342,.28),(.326,.15),(.322,0)]))
    yield from paired("Duct", fascia([(.232,.56),(.248,.735),(.282,.755),(.320,.735),(.288,.62)]))
    yield "LightBar", fascia(symmetric([(.752,0),(.748,.45),(.722,.70),(.72,.755),(.76,.77),
                                        (.782,.70),(.778,.45),(.778,0)]), True)
    yield "Plate", fascia(symmetric([(.425,0),(.425,.245),(.447,.275),(.535,.273),(.555,.262),(.555,0)]), True)
    yield from paired("Vent", fascia([(.40,.625),(.415,.755),(.55,.772),(.56,.735),(.485,.662)], True))


def mm(x):
    return f"{1000*x:.5f}".rstrip("0").rstrip(".")+"mm"


def vector(p):
    return "["+",".join(map(mm,p))+"]"


def rows(a):
    return ",\n".join("                "+vector(p) for p in a)


def compact(z, boundary, tolerance_mm):
    from adaptive_stations import stations
    from scipy.ndimage import binary_dilation
    n,m=z.shape
    full=np.c_[z[:,:0:-1],z]
    u=np.linspace(-2.05,2.05,n)[:,None]
    v=np.linspace(-.85,.85,2*m-1)
    points=np.stack([eye[0]+u*(1+full),v*(1+full),full],-1)*1000
    # Three extra samples around the trim keep the interpolation stencil
    # inside the fitted region. Ignore remote parts of the discarded skirt.
    active=np.zeros_like(full,dtype=bool)
    for (a,b),(c,d) in zip(boundary,np.roll(boundary,-1,axis=0)):
        if b!=d:
            active ^= ((v>b)!=(v>d)) & (u<a+(v-b)*(c-a)/(d-b))
    active=binary_dilation(active,iterations=3)
    i=stations(points,active,tolerance_mm)
    j=stations(points.transpose(1,0,2),active.T,tolerance_mm,mirror=True)
    j=j[j>=m-1]-(m-1)
    print(f"Body: {len(i)+2} x {2*len(j)+1} poles")
    return z[i][:,j],(i/(n-1),j/(m-1))


def model(z, paths, extras=(), parameters=None):
    yield """// Claude mobile. Edit the station scale, outline coordinates and component locations here.
// Survey provenance and repeatable regeneration in scripts/fit-coupe.py.
Record Stance { wheelbase: Length; frontTrack: Length; rearTrack: Length; widthScale: Float; heightScale: Float; roofLift: Length }
Function CrownWeight(t: Float) -> Float = 4*t*(1-t);
Model ClaudeMobile {
    units: mm
    Static Design: Stance = Stance {
        wheelbase: 2440mm
        frontTrack: 1542mm
        rearTrack: 1564mm
        widthScale: 1.0
        heightScale: 1.0\n        roofLift: 0mm
    }
    Concept Struct Body {
        Surface Skin {
            eye: [2210mm,0mm,-1000mm]
            rangeU: [-2050mm,2050mm]
            rangeV: [0mm,850mm]
            symmetry: MirrorV
            scale: [Design.wheelbase / 2440mm,Design.widthScale,Design.heightScale]
            lift: Design.roofLift * CrownWeight(u)^14 * CrownWeight(v)^18"""
    if parameters is not None:
        for key,knots in zip(("stationsU","stationsV"),parameters):
            yield "            "+key+": ["+",".join(f"{k:.12g}" for k in knots)+"]"
    yield "            depthRows: ["
    yield rows(z)
    yield "            ]\n        }"
    for name, a in paths:
        yield "        Outline2 "+name+" { on: XY; vertices: ["
        yield rows(a)
        yield "        ] }"
    panels = []
    for name, center, grid in extras:
        yield "        Surface "+name+" { offset: "+center+"; stationRows: ["
        yield ",\n".join("            ["+",".join(map(vector,row))+"]" for row in grid)
        yield "        ] }"
        panels.append("    Panel "+name+"Sheet { surface: Body."+name+" }")
    yield "    }"
    yield "    Panel Coachwork { surface: Body.Skin; chartBoundary: Body."+paths[0][0]
    if len(paths)>1:
        yield "        inlays: ["+", ".join("Body."+name for name,_ in paths[1:])+"]"
    yield "    }"
    yield from panels
    yield "}"


def accessories():
    # Open sheet components. Split turned surfaces into half shells to
    # avoid a zero-length edge at a collapsed pole or periodic boundary.
    def locate(x,y,z):
        return ("["+mm(x)+" * (Design.wheelbase / 2440mm),"+
                mm(y)+" * Design.widthScale,"+mm(z)+" * Design.heightScale]")

    for side, sign in (("Left",1), ("Right",-1)):
        def place(x,y,z):
            return locate(x,sign*y,z)

        def orient(g):
            return (g if sign>0 else g[::-1])*[1,sign,1]

        def turned(name, center, profile, count=25):
            r, y = np.array(profile).T
            for half in range(2):
                a = np.linspace(half*np.pi,(half+1)*np.pi,count)[:,None]
                g = np.stack([r*np.cos(a), y+0*a, r*np.sin(a)], -1)
                yield name+str(half), center, orient(g[::-1])

        for axle, (x,z), radius, w, rim in (("Front",skin.FA,skin.RF,.245,.248),
                                             ("Rear",skin.RA,skin.RR,.305,.258)):
            prefix = axle+side
            track = ("Design.frontTrack" if axle=="Front" else "Design.rearTrack")
            center = ("["+mm(x)+" * (Design.wheelbase / 2440mm),"+
                      ("0mm - " if sign<0 else "")+track+" / 2,"+mm(z)+"]")
            o = w/2
            half = [(rim-.003,-o+.018),(rim+.014,-o),(rim+.045,-o+.001),
                    (z-.012,-o+.02),(z-.002,-o+.04),(z,-o+.07)]
            yield from turned(prefix+"Tyre",center,half+[(z,0)]+[(r,-y) for r,y in half[::-1]])
            yield from turned(prefix+"Rim",center,[(rim-.034,-o+.02),(rim-.027,0),(rim-.025,o-.04),
                                                  (rim-.018,o-.01),(rim-.01,o),(rim,o),(rim+.004,o-.01)])
            yield from turned(prefix+"Brake",center,[(rim*.81,-.018),(rim*.81,0),(rim*.78,.01),
                                                     (rim*.5,.01),(.06,.01),(.01,.01)],17)
            yield from turned(prefix+"Hub",center,[(.072,.01),(.068,o-.068),(.053,o-.05),(.027,o-.042),(.001,o-.041)],13)
            for j in range(10):
                a = 2*np.pi*(j//2)/5
                d = 1 if j%2 else -1
                r = np.linspace(.048,rim-.015,6)[:,None]
                f = np.linspace(-1,1,5)
                b = d*(.016+.032*r/rim)+.014*f
                y = o-.014-.043*(.5+.5*np.cos(np.pi*r/rim))-.014*f**4
                g = np.stack([r*np.cos(a)-b*np.sin(a),y,r*np.sin(a)+b*np.cos(a)],-1)
                yield prefix+"Spoke"+str(j), center, orient(g[:,::-1])
            t = np.linspace(-.41,.41,11)[:,None]
            r = rim*.70+np.array([-.045,-.035,0,.035,.045])
            yield prefix+"Caliper",center,orient(np.stack([r*np.cos(t),.045+0*t-20*(r-rim*.70)**2,r*np.sin(t)],-1))
            # Dark arch return to the inner tub.
            t = np.linspace(-.42,np.pi+.42,49)[:,None]
            y = np.linspace(-.27,.10,4)
            g = np.stack([(radius+.003)*np.cos(t)+0*y, y+0*t, (radius+.003)*np.sin(t)+0*y],-1)
            yield prefix+"Liner",center,orient(g)
        for key, x,y,z,dx,dy,dz in (("Mirror",1.765,.955,1.005,.081,.115,.066),
                                    ("Handle",2.54,.858,.823,.07,.018,.012),
                                    ("Seat",2.28,.36,.54,.29,.235,.11),
                                    ("Backrest",2.51,.36,.80,.10,.235,.33),
                                    ("Headrest",2.62,.36,1.06,.07,.135,.095)):
            for j in range(2):
                u = np.linspace(j*np.pi,(j+1)*np.pi,13)[:,None]
                v = np.linspace(-1.565,1.565,11)
                height = dz*np.sin(v)
                g = np.stack((dx*np.cos(u)*np.cos(v)+(.36*height if key=="Backrest" else 0),
                              dy*np.sin(u)*np.cos(v),height+0*u),-1)
                yield side+key+str(j),place(x,y,z),orient(g)
        t = np.linspace(0,1,4)[:,None]
        for j in range(2):
            a = np.linspace(j*np.pi,(j+1)*np.pi,9)
            yield side+"Stalk"+str(j),place(1.735,.738,.917),orient(np.stack(
                (.024*np.cos(a)+.02*t, .19*t+0*a, .016*np.sin(a)+.077*t),-1))
            yield side+"Exhaust"+str(j),place(4.21,.45,.165),orient(np.stack(
                (.165*t+0*a,.062*np.cos(a)+0*t,.049*np.sin(a)+0*t),-1))
        for i in range(6):
            x = 3.73+.047*i
            y = np.linspace(.003,.315,9)[:,None]
            f = np.linspace(-1,1,5)
            z = solve(np.stack([x+f*.015+0*y,y+0*f,0*y+0*f],-1),np.array([0,0,1]),.55,1.2)[...,2]
            yield side+"Louver"+str(i),place(x,0,0),orient(np.stack([f*.015+0*y,y+0*f,z+.012-.01*f*f],-1)[:,::-1])
    a, b = np.mgrid[-1:1:9j,-1:1:7j]
    yield "Floor",locate(2.21,0,.173),np.stack([a*1.54,b*.74,0*a],-1)
    yield "Dash",locate(1.65,0,.83),np.stack([a*.19,b*.66,.06*(1-a*a)-.04*b*b],-1)
    for j in range(2):
        u = np.linspace(j*np.pi,(j+1)*np.pi,19)[:,None]
        v = np.linspace(0,2*np.pi-.002,11)
        r = .17+.014*np.cos(v)
        yield "Steering"+str(j), locate(1.90,-.36,.905), np.stack(
            [.014*np.sin(v)+.37*r*np.sin(u),r*np.cos(u),.93*r*np.sin(u)],-1)


if __name__ == "__main__":
    import argparse
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("target",type=Path)
    mode=parser.add_mutually_exclusive_group()
    mode.add_argument("--uniform",type=int,nargs=2,metavar=("U_SPANS","V_HALF_SPANS"))
    mode.add_argument("--axis-mm",type=float,default=.07)
    args=parser.parse_args()
    paths=list(outlines())
    if args.uniform:
        z,parameters=survey(*args.uniform),None
    else:
        z,parameters=compact(survey(),paths[0][1],args.axis_mm)
    text="\n".join(model(z,paths,accessories(),parameters))+"\n"
    args.target.write_text(text,encoding="utf8",newline="\n")
