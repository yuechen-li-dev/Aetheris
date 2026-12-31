"""FreeCAD Python check for the positive-Y door, its skin opening and side glass.
Run with the STEP export schema set to AP242. Output goes to a review directory.
"""
import argparse
import json
import math
import re
from pathlib import Path

import FreeCAD
import Part


def require(condition, message):
    if not condition:
        raise ValueError(message)


def within(poly, x, z):
    return sum((a[1] > z) != (b[1] > z) and
               x < a[0] + (b[0]-a[0])*(z-a[1])/(b[1]-a[1])
               for a,b in zip(poly, poly[1:]+poly[:1])) % 2 == 1


def edge_key(e):
    return tuple(sorted(tuple(round(v,5) for v in p.Point) for p in e.Vertexes))


def inspect(path, outline, frame):
    require("AP242" in path.read_text(errors="replace")[:2048], "Expected AP242")
    s = Part.read(str(path.resolve()))
    require(s.isValid() and len(s.Faces)==(1 if frame else 2) and len(s.Wires)==2
            and not s.Solids and all(w.isClosed() for w in s.Wires), "Invalid trimmed sheet")
    shared = [e for e in s.Edges if len(s.ancestorsOfType(e,Part.Face))==2]
    require(len(shared)==(0 if frame else 1), "Missing or duplicated seam")
    if shared:
        require(len(s.Shells)==1, "Disconnected panels")
    kept, outside, peak, angle = [], 0, 0, 0
    for face in s.Faces:
        require(face.normalAt(.5,.5).y>0 and face.getTolerance(1)<=1e-6, "Orientation or tolerance changed")
        for i in range(79):
            for j in range(61):
                u,v = (i+.5)/79,(j+.5)/61
                p = face.valueAt(u,v)
                accepted = face.isPartOfDomain(u,v)
                require(accepted==(within(outline,p.x,p.z)!=frame), f"Wrong side of contour at {p}")
                if accepted:
                    kept.append(list(p))
                else:
                    outside += 1
        for edge in face.Edges:
            uv,lo,hi = face.curveOnSurface(edge)
            require(uv is not None and hi>lo, "Missing surface trace")
            for i in range(97):
                t = i/96
                a = uv.value(lo+t*(hi-lo))
                p = edge.valueAt(edge.FirstParameter+t*(edge.LastParameter-edge.FirstParameter))
                gap = (face.valueAt(a.x,a.y)-p).Length
                require(math.isfinite(gap) and gap<1e-6, f"Trace drift {gap}")
                peak = max(peak,gap)
    require(len(kept)>0 and outside>0, "Classification did not exercise both sides")
    if shared:
        traces = [face.curveOnSurface(shared[0]) for face in s.Faces]
        for i in range(101):
            normals = []
            for face,(uv,lo,hi) in zip(s.Faces,traces):
                p = uv.value(lo+(hi-lo)*i/100)
                normals.append(face.normalAt(p.x,p.y))
            angle = max(angle,math.degrees(normals[0].getAngle(normals[1])))
        require(angle<1e-4, f"Normal jump of {angle} degrees on split support")
    data = {}
    for e in s.Edges:
        key = edge_key(e)
        require(key not in data, "Duplicate spatial edges")
        line = [list(e.valueAt(e.FirstParameter+(e.LastParameter-e.FirstParameter)*j/96)) for j in range(97)]
        if math.dist(line[-1],key[0]) < math.dist(line[0],key[0]):
            line.reverse()
        data[key] = line
    report = dict(faces=len(s.Faces),edges=len(s.Edges),wires=len(s.Wires),area_mm2=s.Area,
                  seam_mm=shared[0].Length if shared else None,peak_normal_angle_deg=angle,
                  worst_lift_mm=peak,kept=len(kept),excluded=outside)
    return s,report,data,kept,edge_key(shared[0]) if shared else None


def check(folder, name):
    source = (Path(__file__).resolve().parents[1]/"fixtures/Canonical/EquationSurfaces"/f"coupe-{name}.firmament").read_text()
    outline = [[float(x),float(z)] for x,z in re.findall(r"\[([\d.]+)mm,\s*([\d.]+)mm\]",source.split("Surface ")[0])]
    require(len(outline)>3, "Missing original outline")
    shape,first,edges,_,_ = inspect(folder/f"{name}.step",outline,name=="frame")
    output = folder/f"{name}-reread.step"
    shape.exportStep(str(output.resolve()))
    _,second,reread,kept,seam = inspect(output,outline,name=="frame")
    require(edges.keys()==reread.keys(), "Changed edge endpoints or connectivity")
    drift = max(math.dist(p,q) for k in edges for p,q in zip(edges[k],reread[k]))
    delta = abs(second["area_mm2"]-first["area_mm2"])
    report = dict(occt=Part.OCC_VERSION, first=first, second=second, peak_drift_mm=drift, area_delta_mm2=delta)
    (folder/f"{name}-roundtrip.json").write_text(json.dumps(report,indent=2,allow_nan=False))
    # Omit the four rectangular support edges of the frame.
    contour = [line for key,line in reread.items() if key!=seam and
               (name!="frame" or not any(all(abs(p[k]-d)<1e-6 for p in line)
                                         for k,d in [(0,1460),(0,2720),(2,200),(2,905)]))]
    samples = dict(boundary=contour,skin=kept,seam=reread.get(seam,[]))
    (folder/f"{name}-points.json").write_text(json.dumps(samples,allow_nan=False))
    print(name, report)
    require(drift<1e-6 and delta<.01, "Exchange changed the shape beyond the review budget")


def compare_opening(folder):
    # At each door edge sample, locate the corresponding projection on the
    # unsplit frame support. Check both the cut and the two independent nets.
    frame = Part.read(str((folder/"frame-reread.step").resolve())).Faces[0]
    points = json.loads((folder/"door-points.json").read_text())["boundary"]
    peak = max((frame.valueAt((x-1460)/1260,(z-200)/705)-FreeCAD.Vector(x,y,z)).Length
               for edge in points for x,y,z in edge)
    require(peak<1e-6, "The door no longer meets the frame support")
    result = dict(door_samples=sum(map(len,points)),peak_door_to_frame_support_mm=peak)
    (folder/"fit-check.json").write_text(json.dumps(result,indent=2,allow_nan=False))
    print(result)



def compare_rims(o, prefix=""):
    door=Part.read(str((o/(prefix+'door-reread.step')).resolve()))
    opening=Part.read(str((o/(prefix+'frame-reread.step')).resolve())).Faces[0]
    rim=next(w for w in opening.Wires if not w.isSame(opening.OuterWire))

    def project(e):
        a,b=(v.Point for v in e.Vertexes)
        if (a-e.valueAt(e.FirstParameter)).Length>1e-5:a,b=b,a
        def at(p):
            t=((p.x-a.x)*(b.x-a.x)+(p.z-a.z)*(b.z-a.z))/((b.x-a.x)**2+(b.z-a.z)**2)
            return e.valueAt(e.FirstParameter+(e.LastParameter-e.FirstParameter)*max(0,min(1,t)))
        return at
    def measure(source,dest):
        check=[project(e) for e in dest]
        worst=0
        for e in source:
            for i in range(51):
                p=e.valueAt(e.FirstParameter+(e.LastParameter-e.FirstParameter)*i/50)
                worst=max(worst,min((f(p)-p).Length for f in check))
        return worst
    perimeter=[e for e in door.Edges if len(door.ancestorsOfType(e,Part.Face))==1]
    result=dict(insert_to_opening_mm=measure(perimeter,rim.Edges),opening_to_insert_mm=measure(rim.Edges,perimeter))
    print(prefix,result)
    require(max(result.values())<1e-6,"Mismatched insert and opening rims")
    (o/(prefix+'rim-agreement.json')).write_text(json.dumps(result,indent=2))


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder",type=Path)
    args = parser.parse_args()
    for name in ("door","glazing","frame"):
        check(args.folder,name)
    compare_opening(args.folder)
    compare_rims(args.folder)
