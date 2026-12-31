"""Independent OCCT check of the sewn coupe grid. Use FreeCAD Python."""
import argparse
import json
import math
from pathlib import Path
import FreeCAD as App
import Part
from step_surface_jets import derivatives, curvature_residual


def inspect(shape, crop):
    expected = (4,12,9) if crop else (9,24,16)
    if (not shape.isValid() or shape.Solids or len(shape.Shells)!=1 or
            (len(shape.Faces),len(shape.Edges),len(shape.Vertexes))!=expected):
        raise ValueError(f"Expected one valid sheet with faces, edges and vertices {expected}")
    shape.check(True)
    uses = [len(shape.ancestorsOfType(e,Part.Face)) for e in shape.Edges]
    outer, shared = (8,4) if crop else (12,12)
    if sorted(uses)!=[1]*outer+[2]*shared:
        raise ValueError(f"Expected {shared} shared edges and {outer} perimeter edges")
    peak = 0.
    nets = {}
    for face in shape.Faces:
        s = face.Surface
        if s.UDegree!=3 or s.VDegree!=3 or face.normalAt(.5,.5).y<=0:
            raise ValueError("Unexpected support or orientation")
        p = s.value(0,0)
        nets[round(p.x),round(p.z)] = s
        for e in face.Edges:
            uv,lo,hi = face.curveOnSurface(e)
            for i in range(101):
                t=i/100
                q = uv.value(lo+(hi-lo)*t)
                peak=max(peak,(s.value(q.x,q.y)-e.valueAt(e.FirstParameter+(e.LastParameter-e.FirstParameter)*t)).Length)
    if peak>1e-6:
        raise ValueError("Invalid UV trim")
    return nets,peak


def compare(a,b,u):
    eye=App.Vector(-.36,-.8,.48)
    def reflected(n):
        return n*(2*n.dot(eye)/n.dot(n))-eye
    def angle(n,m):
        return math.degrees(math.atan2(n.cross(m).Length,n.dot(m)))
    errors=[]
    stations={i/256 for i in range(257)}
    for s in (a,b):
        for t in (s.getVKnots() if u else s.getUKnots())[1:-1]:
            stations.update([t-1e-10,t,t+1e-10])
    for t in sorted(stations):
        p,q=((1.,t),(0.,t)) if u else ((t,1.),(t,0.))
        x,y=derivatives(a,*p),derivatives(b,*q)
        n,m=x[0].cross(x[1]),y[0].cross(y[1])
        errors.append(((a.value(*p)-b.value(*q)).Length,angle(n,m),
                       curvature_residual(x,y),angle(reflected(n),reflected(m))))
    gap,normal,jump,ray=map(max,zip(*errors))
    if not (gap<=1e-7 and normal<=.001 and jump<=1e-6 and ray<=.002):
        raise ValueError(f"Lost G2 at {gap,normal,jump,ray}")
    return dict(samples=len(errors),gap_mm=gap,normal_deg=normal,curvature_per_mm=jump,
                reflected_deg=ray,peak_reflection_t=sorted(stations)[max(range(len(errors)),key=lambda i: errors[i][3])])


def check(path, crop):
    original=Part.read(str(path.resolve()))
    _,first=inspect(original,crop)
    rewrite=path.with_name(path.stem+"-exchange.step")
    original.exportStep(str(rewrite.resolve()))
    for f in [path,rewrite]:
        text=f.read_text()
        if "AP242" not in text[:2048] or text.count("PCURVE(")!=(16 if crop else 36):
            raise ValueError("Expected AP242 with both pcurves on each shared edge")
    exchanged=Part.read(str(rewrite.resolve()))
    nets,peak=inspect(exchanged,crop)
    if abs(original.Area-exchanged.Area)>1e-6:
        raise ValueError("Surface area changed on exchange")
    # Even on the crop, compare the full parent seam, including both
    # extensions of each retained shared edge.
    xs,zs=([396,424],[604,630]) if crop else ([396,424,508],[604,630,695])
    seams={}
    for i,x in enumerate(xs):
        for j,z in enumerate(zs):
            if i: seams[f"{x},{z} U"]=compare(nets[xs[i-1],z],nets[x,z],True)
            if j: seams[f"{x},{z} V"]=compare(nets[x,zs[j-1]],nets[x,z],False)
    report=dict(occt=Part.OCC_VERSION,faces=len(original.Faces),first_area_mm2=original.Area,
                second_area_mm2=exchanged.Area,first_lift_mm=first,second_lift_mm=peak,seams=seams)
    print(path,peak,max(d["curvature_per_mm"] for d in seams.values()))
    # Record actual rewritten B-splines for dense reflection comparison.
    report["nets"]=[dict(poles=[[list(p) for p in row] for row in s.getPoles()],
                        u=s.UKnotSequence,v=s.VKnotSequence) for s in nets.values()]
    path.with_suffix(".occt.json").write_text(json.dumps(report,allow_nan=False))


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("parts",type=Path,nargs="+")
    Part.setStaticValue("write.surfacecurve.mode",1)
    parser.add_argument("--crop",action="store_true",help="Check the four-face cropped outline")
    args=parser.parse_args()
    for part in args.parts:
        check(part,args.crop)
