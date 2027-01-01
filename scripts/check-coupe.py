"""Read and rewrite the complete coupe with FreeCAD Python and extract the exchanged nets."""
import json
from pathlib import Path
import sys
import FreeCAD as App
import Part


def net(f):
    s = f.Surface
    if s.UDegree != 3 or s.VDegree != 3:
        raise ValueError("Unexpected change of degree")
    return dict(poles=[[list(p) for p in row] for row in s.getPoles()],
                u=s.UKnotSequence, v=s.VKnotSequence)


def inspect(shape):
    faces = shape.Faces
    skin = max(faces, key=lambda f: len(f.Wires))
    count = len(skin.Wires)
    if not shape.isValid() or count != 17 or len(faces) != 16+len(shape.Shells):
        raise ValueError((len(faces), len(shape.Shells), count, [i for i,f in enumerate(faces) if not f.isValid()]))
    coach = next(s for s in shape.Shells if len(s.Faces)==count)
    inner = sum(len(w.Edges) for w in skin.Wires)-len(skin.OuterWire.Edges)
    if len(coach.Edges)!=inner+len(skin.OuterWire.Edges):
        raise ValueError("Lost shared edges")
    metrics = dict(faces=len(faces),shells=len(shape.Shells),edges=len(shape.Edges),
                   shared=inner,area_mm2=shape.Area,coach_mm2=coach.Area)
    print(metrics,flush=True)
    return metrics, coach, skin


def check(path):
    original=Part.read(str(path.resolve()))
    first,coach,skin=inspect(original)
    # These are feasibility probes. A valid offset sheet and a local sill
    # extrusion say nothing about minimum draw radius or a die layout.
    offset=coach.makeOffsetShape(-.8,.001,False,False,0,2)
    edge=min(skin.OuterWire.Edges,key=lambda e:(e.CenterOfMass-App.Vector(2200,850,180)).Length)
    lip=edge.extrude(App.Vector(0,-12,0))
    print("Offset and sill strip",offset.isValid(),len(offset.Faces),offset.Area,lip.isValid(),lip.Area,flush=True)
    if not offset.isValid() or len(offset.Faces)!=17 or not lip.isValid() or lip.Area<=0:
        raise ValueError("Downstream sheet probe failed")
    rewrite=path.with_name(path.stem+"-exchange.step")
    original.exportStep(str(rewrite.resolve()))
    for file in (path,rewrite):
        text=file.read_text()
        print(file, text.count("PCURVE("),text.count("B_SPLINE_SURFACE_WITH_KNOTS("),flush=True)
        if "AP242" not in text[:2048] or text.count("PCURVE(")!=first["shared"]+first["edges"]:
            raise ValueError("Expected AP242 with all face traces")
    shape=Part.read(str(rewrite.resolve()))
    second,coach,skin=inspect(shape)
    for k,v in first.items():
        # OCCT integrates the trimmed area numerically. Use a relative
        # tolerance for that integral and compare the geometry separately.
        if abs(second[k]-v)>(1e-10*v if k.endswith("_mm2") else 0):
            raise ValueError(f"{k} changed: {v} -> {second[k]}")
    peak=0.
    original_skin=max(original.Faces,key=lambda f:len(f.Wires)).Surface
    original_net=original_skin.getPoles()
    for old,new in zip(original.Faces,shape.Faces):
        a,b=old.Surface,new.Surface
        if (old.Orientation!=new.Orientation or len(old.Wires)!=len(new.Wires)
                or a.isURational() or a.isVRational() or b.isURational() or b.isVRational()):
            raise ValueError("Support or face orientation changed")
        for knots,other in [(a.UKnotSequence,b.UKnotSequence),(a.VKnotSequence,b.VKnotSequence)]:
            if len(knots)!=len(other) or max(abs(i-j) for i,j in zip(knots,other))>1e-11:
                raise ValueError("Knot sequence changed")
        poles=original_net if a.NbUPoles==original_skin.NbUPoles else a.getPoles()
        peak=max(peak,max((p-q).Length for row,col in zip(poles,b.getPoles()) for p,q in zip(row,col)))
    print("Largest pole displacement (mm)",peak,flush=True)
    if peak>1e-6:
        raise ValueError("Exchanged control net moved")
    # Each skin boundary segment is straight in the station chart.
    def trace(face):
        path=[]
        for e in face.OuterWire.OrderedEdges:
            c,a,b=face.curveOnSurface(e)
            p=c.value(b if e.Orientation=="Reversed" else a)
            path.append([p.x,p.y])
        return path
    loops=[trace(skin)]+[trace(f) for f in coach.Faces if not f.isSame(skin)]
    nets=[net(skin)]+[net(s.Faces[0]) for s in shape.Shells if len(s.Faces)==1]
    path.with_suffix(".occt.json").write_text(json.dumps(dict(
        occt=Part.OCC_VERSION,max_pole_change_mm=peak,first=first,second=second,nets=nets,loops=loops),allow_nan=False))


if __name__=="__main__":
    Part.setStaticValue("write.surfacecurve.mode",1)
    check(Path(sys.argv[1]))
