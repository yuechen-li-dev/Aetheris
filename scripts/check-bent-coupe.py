"""Check the formed coupe fixtures using FreeCAD with AP242 surface curves."""
import argparse
import json
import runpy
from pathlib import Path

import FreeCAD
import Part

checks = runpy.run_path(str(Path(__file__).with_name("check-formed-coupe.py")))
require = checks["require"]


def sections(part, hem):
    # Recover the section from both rails and the mid-arc, independently of
    # the sweep formula. Include every span boundary and the tight corners.
    radii, legs, transverse, widths = [], [], [], []
    for face in part.Faces:
        s = face.Surface
        if s.VDegree == 3:
            continue
        arc = s.VDegree == 5
        leg = s.VDegree == 1 and abs((s.value(.5,1)-s.value(.5,0)).Length-6) < .01
        if not (arc or leg):
            continue
        if leg:
            # The projection at a single end is not the separation of
            # the two curved rails. Check the actual pair on each strip.
            widths.append(s.vIso(0).toShape().distToShape(s.vIso(1).toShape())[0])
        knots = s.getUKnots()
        for u in knots + [(a+b)/2 for a,b in zip(knots,knots[1:])]:
            a,b = s.value(u,0),s.value(u,1)
            if arc:
                m = s.value(u,.5)
                radius = (m-a).Length*(b-m).Length*(b-a).Length/(2*(m-a).cross(b-m).Length)
                radii.append(radius)
            if leg:
                legs.append((b-a).Length)
                transverse.append((b-a).cross(s.tangent(u,0)[0]).Length)
    inner = [r for r in radii if r<1.2]
    outer = [r for r in radii if r>=1.2]
    def limits(values):
        return [min(values),max(values)]
    result = dict(sections=len(radii),inside_radius_mm=limits(inner),outside_radius_mm=limits(outer))
    if hem:
        require(len(widths)==12 and min(widths)>0,"Missing or collapsed folded leg")
        result.update(leg_mm=limits(legs),local_projection_mm=limits(transverse),
                      minimum_rail_distance_mm=min(widths))
    require(max(abs(r-.8) for r in inner)<.01 and max(abs(r-1.6) for r in outer)<.01,str(result))
    require(not hem or max(abs(r-6) for r in legs)<.001,str(result))
    return result


def check(folder,name,bop):
    frame = Part.read(str((folder/"frame.step").resolve()))
    face = frame.Faces[0]
    rim = next(w for w in face.Wires if not w.isSame(face.OuterWire))
    original = folder/f"{name}.step"
    count = {"tight":46,"round":34,"hem":58}[name]
    part = Part.read(str(original.resolve()))
    first = checks["inspect"](part,count)
    path = folder/f"{name}-exchange.step"
    part.exportStep(str(path.resolve()))
    for file in [original,path]:
        text = file.read_text()
        require("AP242" in text[:2048] and "PCURVE(" in text,"Lost AP242 surface curves")
    reopened = Part.read(str(path.resolve()))
    second = checks["inspect"](reopened,count)
    require(abs(first["volume_mm3"]-second["volume_mm3"])<.01,"Volume drift")
    result = dict(first=first,second=second,bend=sections(reopened,name!="round"))
    print(name,result,flush=True)
    if bop:
        reopened.check(True)
        result["bop_check"] = "passed"
    result["global_mm"] = reopened.distToShape(frame)[0]
    print("global",result["global_mm"],flush=True)
    # Sample each edge by parameter and by distance. Knot stations give
    # extra resolution on the much shorter high-curvature corner spans.
    samples = []
    for edge in rim.Edges:
        knots = edge.Curve.getKnots()
        params = sorted(set(knots+[edge.FirstParameter+(edge.LastParameter-edge.FirstParameter)*j/32 for j in range(33)]))
        probes = [edge.valueAt(t) for t in params if edge.FirstParameter<=t<=edge.LastParameter]
        probes.extend(edge.discretize(Number=33))
        for point in probes:
            distance = Part.Vertex(point).distToShape(reopened)[0]
            samples.append([*point,distance])
        print(name,len(samples),flush=True)
    gaps = [s[-1] for s in samples]
    result.update(samples=len(samples),gap_mm=[min(gaps),max(gaps)])
    print(name,result,flush=True)
    (folder/f"{name}-probes.json").write_text(json.dumps(samples))
    (folder/f"{name}-report.json").write_text(json.dumps(result,indent=2,allow_nan=False))
    require(max(abs(d-4.2) for d in gaps+[result["global_mm"]])<.001,"Lost physical clearance")


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder",type=Path)
    parser.add_argument("models",nargs="+",choices=["round","tight","hem"])
    parser.add_argument("--bop",action="store_true")
    args = parser.parse_args()
    Part.setStaticValue("write.surfacecurve.mode",1)
    for model in args.models:
        check(args.folder,model,args.bop)
