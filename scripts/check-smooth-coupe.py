"""FreeCAD Python AP242 read, rewrite and measurement of the smooth coupe sheets."""
import argparse
import json
import math
from pathlib import Path

import FreeCAD
import Part


def require(condition, message):
    if not condition:
        raise ValueError(message)


def at(edge, t):
    return edge.valueAt(edge.FirstParameter+t*(edge.LastParameter-edge.FirstParameter))


def key(p):
    return tuple(round(c, 5) for c in p)


def inspect(path, door, *, stripped=False):
    require("AP242" in path.read_text(errors="replace")[:2048], "Set STEP schema to AP242")
    shape = Part.read(str(path.resolve()))
    require(shape.isValid() and not shape.Solids and len(shape.Faces)==(3 if door else 2)
            and len(shape.Wires)==(4 if door else 2) and all(w.isClosed() for w in shape.Wires),
            f"Invalid face or wire in {path.name}")
    shared = [e for e in shape.Edges if len(shape.ancestorsOfType(e, Part.Face))==2]
    require(len(shared)==1 and len(shape.Shells)==(2 if door else 1), "Lost seam or disconnected shell")
    seam, = shared
    frame = [f for f in shape.Faces if len(f.Wires)>1]
    require(len(frame)==int(door), "Lost internal cutout")
    rim = next((w for f in frame for w in f.Wires if not w.isSame(f.OuterWire)), None)
    lift = 0
    edges, groups, vertices = {}, {"insert": [],"opening": []}, {}
    for f in shape.Faces:
        require(f.getTolerance(1)<=1e-6 and f.normalAt(.5,.5).y>0, "Wrong orientation or loose face")
        for e in f.Edges:
            uv,lo,hi = f.curveOnSurface(e)
            require(uv is not None and hi>lo, "Missing trace")
            for i in range(151):
                t = i/150
                a = uv.value(lo+t*(hi-lo))
                gap = (f.valueAt(a.x,a.y)-at(e,t)).Length
                if not stripped:
                    require(gap<1e-6, f"Curve misses its face by {gap} mm")
                lift = max(lift,gap)
    for edge in shape.Edges:
        k = tuple(sorted((key(at(edge,0)),key(at(edge,1)))))
        require(k not in edges, "Duplicated endpoints")
        points = [list(at(edge,i/1024)) for i in range(1025)]
        if key(points[0])!=k[0]:
            points.reverse()
        edges[k] = points
        if edge.isSame(seam):
            continue
        group = "insert"
        if frame and any(edge.isSame(e) for e in frame[0].Edges):
            if not any(edge.isSame(e) for e in rim.Edges):
                continue
            group = "opening"
        groups[group].append(points)
        for t in [0,1]:
            tangent = edge.tangentAt(edge.FirstParameter if t==0 else edge.LastParameter)
            vertices.setdefault(key(at(edge,t)),[]).append(tangent)
    require(all(len(pair)==2 for pair in vertices.values()), "Unpaired rim ends")
    turn = max(math.degrees(math.acos(min(1.,abs(a.dot(b))))) for a,b in vertices.values())
    require(turn<.001, f"Rim kink of {turn} degrees")
    return shape,edges,groups,dict(faces=len(shape.Faces),edges=len(edges),seam_mm=seam.Length,
                                  area_mm2=shape.Area,lift_mm=lift,tangent_deg=turn)


def ordered(shape):
    return sorted(shape.Faces,key=lambda f:f.valueAt(.5,.5).x)


def depth_check(shape, flush, depth):
    values = []
    for f,master in zip(ordered(shape),ordered(flush),strict=True):
        def check(u,v):
            p = master.valueAt(u,v)
            delta = p-f.valueAt(u,v)
            n = master.normalAt(u,v)
            values.append((delta.dot(n),(delta-n*depth).Length))
        for e in f.Edges:
            curve,first,last = f.curveOnSurface(e)
            for j in range(251):
                uv = curve.value(first+(last-first)*j/250)
                check(uv.x,uv.y)
        for i in range(53):
            for j in range(39):
                u,v = (i+.5)/53,(j+.5)/39
                if master.isPartOfDomain(u,v):
                    require(f.isPartOfDomain(u,v),"Pane UV region changed")
                    check(u,v)
    error = max(v[1] for v in values)
    require(error<.01, f"Glass missed the normal target by {error} mm")
    return dict(samples=len(values),minimum_mm=min(v[0] for v in values),
                maximum_mm=max(v[0] for v in values),peak_vector_error_mm=error)


def check_clearance(folder,name,shape,groups):
    frame, = [f for f in shape.Faces if len(f.Wires)==2]
    rim = next(w for w in frame.Wires if not w.isSame(frame.OuterWire))
    probes = [p for line in groups["insert"] for p in line]
    def nearest(p,wire):
        distance,pairs,_ = Part.Vertex(FreeCAD.Vector(*p)).distToShape(wire)
        return distance,pairs[0][1]
    distances,opposite = zip(*(nearest(p,rim) for p in probes))
    target = 6. if name=="wide" else 4.2
    if name!="surface":
        require(min(distances)>=target-.001, "Spatial clearance below target")
    result = dict(probes=probes, distances_mm=distances)
    if name in ("surface","physical"):
        # Measure from both rims. Exclude the internal computational seam.
        insert = Part.makeCompound([e for e in shape.Edges
            if len(shape.ancestorsOfType(e, Part.Face))==1 and not any(e.isSame(b) for b in frame.Edges)])
        reverse_probes = [p for line in groups["opening"] for p in line]
        reverse,back = zip(*(nearest(p,insert) for p in reverse_probes))
        result["reverse_mm"] = reverse
        print(name,"3D clearance",min(distances),max(distances),min(reverse),max(reverse),flush=True)
        if name=="physical":
            require(max(abs(v-target) for v in distances+reverse)<.001, "Physical gap drift")
        if name=="surface":
            # Bracket intrinsic distance independently of the geodesic solver.
            # The shortest on-skin path is at least the nearest spatial chord and
            # at most the length of a particular connecting path. Integrate
            # a straight UV segment lifted onto the reopened untrimmed skin.
            net = frame.Surface
            origin,end = net.value(0,0),net.value(1,1)
            def uv(point):
                # Affine XZ domain of this height net. Check both lifts below.
                return (point[0]-origin.x)/(end.x-origin.x),(point[2]-origin.z)/(end.z-origin.z)
            def length(a,b):
                ua,va = uv(a)
                ub,vb = uv(b)
                require((net.value(ua,va)-FreeCAD.Vector(*a)).Length<1e-6 and
                        (net.value(ub,vb)-b).Length<1e-6, "Rim off the master")
                # Refine nested chord sums, then extrapolate the O(h^2) error.
                points = [net.value(ua+(ub-ua)*i/32,va+(vb-va)*i/32) for i in range(33)]
                def polyline(step):
                    return sum((p-q).Length for p,q in zip(points[::step],points[step::step]))
                a8,a16,a32 = map(polyline,(4,2,1))
                value = (4*a32-a16)/3
                require(abs(value-(4*a16-a8)/3)<1e-6, "Path length underresolved")
                return value
            upper = [length(p,q) for p,q in zip(probes+reverse_probes,opposite+back)]
            require(all(lo-1e-6<=hi for lo,hi in zip(distances+reverse,upper)), "Bad path bounds")
            result["lifted_path_mm"] = upper
            print("Surface distance bracket",min(distances+reverse),max(upper),flush=True)
            require(min(distances+reverse)>=target-.0001 and max(upper)<=target+.0001,
                    "Insufficient evidence of the requested surface distance")
    (folder/f"{name}-occt-clearance.json").write_text(json.dumps(result,allow_nan=False))


def check(folder,name,flush=None,depth=0):
    door = name in ("shutline","wide","projected","physical","surface")
    first,edges,_,a = inspect(folder/f"{name}.step",door)
    output = folder/f"{name}-reread.step"
    # Run an explicit negative control. Without PCURVEs the receiver must
    # reconstruct every UV trim. Never treat that file as the qualified one.
    Part.setStaticValue("write.surfacecurve.mode",0)
    control = folder/f"{name}-stripped.step"
    first.exportStep(str(control.resolve()))
    require("PCURVE(" not in control.read_text(), "Control unexpectedly retained pcurves")
    _,_,_,stripped = inspect(control,door,stripped=True)
    Part.setStaticValue("write.surfacecurve.mode",1)
    first.exportStep(str(output.resolve()))
    require("PCURVE(" in output.read_text(), "The qualified rewrite requires surface curves")
    second,reopened,groups,b = inspect(output,door)
    require(edges.keys()==reopened.keys(), "Topology changed in exchange")
    drift = max(math.dist(p,q) for k in edges for p,q in zip(edges[k],reopened[k]))
    require(drift<1e-6 and abs(a["area_mm2"]-b["area_mm2"])<.01,"Drift in exchange")
    report = dict(occt=Part.OCC_VERSION,first=a,second=b,peak_drift_mm=drift,without_pcurves=stripped)
    if door:
        check_clearance(folder,name,second,groups)
    if flush is not None:
        report["recess"] = depth_check(second,flush,depth)
    (folder/f"{name}-rim.json").write_text(json.dumps(groups,allow_nan=False))
    (folder/f"{name}-exchange.json").write_text(json.dumps(report,indent=2,allow_nan=False))
    print(name,report,flush=True)
    return second


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("folder",type=Path)
    parser.add_argument("--gaps",action="store_true",help="Compare the three door gap modes")
    args = parser.parse_args()
    if args.gaps:
        for name in ("projected","physical","surface"):
            check(args.folder,name)
        raise SystemExit(0)
    for name in ("shutline","wide"):
        check(args.folder,name)
    baseline = check(args.folder,"flush")
    check(args.folder,"pane",baseline,3.5)
    check(args.folder,"deeper",baseline,5)
