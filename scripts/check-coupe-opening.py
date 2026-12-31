"""Read, check and rewrite a filled street coupe sheet using FreeCAD Python."""
import argparse
import json
import math
from pathlib import Path
import FreeCAD as App
import Part
from step_surface_jets import derivatives, curvature_residual


def angle(n,m):
    return math.degrees(math.atan2(n.cross(m).Length,n.dot(m)))


def ray(n):
    eye=App.Vector(-.36,-.8,.48)
    return n*(2*n.dot(eye)/n.dot(n))-eye


def inspect(shape,layout):
    faces=shape.Faces
    counts=(len(faces),len(shape.Edges),len(shape.Vertexes))
    if (not shape.isValid() or shape.Solids or len(shape.Shells)!=1 or
            len(faces)!=len(layout["quads"])+1 or len(shape.Edges)!=len(layout["joins"])+4):
        raise ValueError(f"Invalid sheet topology {counts}")
    shape.check(True)
    for node in layout["interiorVertices"]:
        p=node["location"]
        hits=[v for v in shape.Vertexes if math.hypot(v.Point.x-p["x"],v.Point.z-p["y"])<1e-6]
        if len(hits)!=1 or len(shape.ancestorsOfType(hits[0],Part.Face))!=node["valence"]:
            raise ValueError(f"Lost vertex {node}")
    nets=[]
    for f in faces:
        s=f.Surface
        if s.UDegree!=3 or s.VDegree!=3 or f.normalAt(.5,.5).y<=0:
            raise ValueError("Unexpected support or orientation")
        # Store each bounded sector with its own control net and projected wire.
        ring=[[v.Point.x,v.Point.z] for v in f.OuterWire.OrderedVertexes]
        nets.append(dict(poles=[[list(p) for p in row] for row in s.getPoles()],
                         u=s.UKnotSequence,v=s.VKnotSequence,polygon=ring,frame=len(f.Wires)==2))
    if sum(n["frame"] for n in nets)!=1:
        raise ValueError("Expected one surrounding face with a hole")
    peaks=[0.]*5
    samples=seams=0
    for edge in shape.Edges:
        uses=shape.ancestorsOfType(edge,Part.Face)
        if len(uses) not in (1,2):
            raise ValueError("Non-manifold edge")
        seams+=int(len(uses)==2)
        data=[(f.Surface,*f.curveOnSurface(edge)) for f in uses]
        for i in range(129):
            t=i/128
            p=edge.valueAt(edge.FirstParameter+(edge.LastParameter-edge.FirstParameter)*t)
            pair=[]
            for s,uv,lo,hi in data:
                q=uv.value(lo+(hi-lo)*t)
                a=s.value(q.x,q.y)
                peaks[0]=max(peaks[0],(a-p).Length)
                pair.append((a,derivatives(s,q.x,q.y)))
            if len(pair)==2:
                (a,x),(b,y)=pair
                n,m=x[0].cross(x[1]),y[0].cross(y[1])
                error=[(a-b).Length,angle(n,m),angle(ray(n),ray(m)),curvature_residual(x,y)]
                peaks[1:]=map(max,peaks[1:],error)
                samples+=1
    if seams!=len(layout["joins"]) or any(not 0<=v<=tol for v,tol in zip(peaks,[2e-7,1e-7,.001,.002,1e-6])):
        raise ValueError(f"Lost edge or differential continuity {seams}, {peaks}")
    return dict(entities=counts,area_mm2=shape.Area,seams=seams,samples=samples,lift_mm=peaks[0],
                gap_mm=peaks[1],normal_deg=peaks[2],reflection_deg=peaks[3],curvature_per_mm=peaks[4]),nets


def check(path):
    layout=json.loads(path.with_suffix(".json").read_text())["review"]["opening"]
    original=Part.read(str(path.resolve()))
    first,_=inspect(original,layout)
    rewrite=path.with_name(path.stem+"-exchange.step")
    original.exportStep(str(rewrite.resolve()))
    for file in (path,rewrite):
        text=file.read_text()
        if "AP242" not in text[:2048] or text.count("PCURVE(")!=2*first["seams"]+4:
            raise ValueError("Expected AP242 with all face traces")
    second,nets=inspect(Part.read(str(rewrite.resolve())),layout)
    if abs(first["area_mm2"]-second["area_mm2"])>1e-5:
        raise ValueError("Sheet area changed")
    print(path,second)
    path.with_suffix(".occt.json").write_text(json.dumps(dict(
        occt=Part.OCC_VERSION,first=first,second=second,nets=nets),allow_nan=False))


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("parts",type=Path,nargs="+")
    Part.setStaticValue("write.surfacecurve.mode",1)
    for part in parser.parse_args().parts:
        check(part)
