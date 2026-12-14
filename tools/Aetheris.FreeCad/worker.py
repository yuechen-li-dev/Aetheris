"""One JSON request per line, in FreeCAD's Python. No GUI or open document."""
import json
import math
import os
import sys

# STEP readers and native libraries can write directly to fd 1. Reserve a
# duplicate pipe for protocol responses before importing any native modules.
replies = os.fdopen(os.dup(1), "w", encoding="utf-8")
os.dup2(2, 1)

import FreeCAD as App
import Part

V = App.Vector


def vector(xyz):
    if len(xyz) != 3 or not all(math.isfinite(v) for v in xyz):
        raise ValueError("Expected three finite coordinates")
    return V(*xyz)


def positive(x):
    if not math.isfinite(x) or x <= 0:
        raise ValueError("Expected a positive dimension")
    return x


def shape(spec):
    kind = spec["kind"]
    if kind == "step":
        path = os.path.abspath(spec["path"])
        if not os.path.isfile(path):
            raise FileNotFoundError(path)
        if os.path.splitext(path)[1].lower() not in (".step", ".stp"):
            raise ValueError("Expected a .step or .stp file")
        result = Part.read(path)
        if result.isNull() or not result.Vertexes:
            raise ValueError("STEP reader returned no geometry")
        return result
    if kind == "point":
        return Part.Vertex(vector(spec["position"]))
    if kind == "spline":
        curve = Part.BSplineCurve()
        curve.buildFromPolesMultsKnots([vector(p) for p in spec["poles"]],
                                       spec["multiplicities"], spec["knots"], False, spec["degree"])
        return curve.toShape()
    base = vector(spec.get("base", [0, 0, 0]))
    axis = vector(spec.get("axis", [0, 0, 1]))
    if axis.Length < 1e-12:
        raise ValueError("Axis must have a direction")
    axis.normalize()
    if kind == "cylinder":
        return Part.makeCylinder(positive(spec["radius"]), positive(spec["height"]), base, axis)
    if kind == "torus":
        return Part.makeTorus(positive(spec["major"]), positive(spec["minor"]), base, axis)
    if kind == "sphere":
        return Part.makeSphere(positive(spec["radius"]), base)
    if kind == "box":
        x, y, z = map(positive, spec["size"])
        return Part.makeBox(x, y, z, base, axis)
    raise ValueError(f"Unknown shape {kind}")


def properties(obj):
    if obj.isNull() or not obj.Vertexes:
        return {"empty": True}
    box = obj.BoundBox
    return dict(empty=False, valid=obj.isValid(), closed=obj.isClosed(),
                solids=len(obj.Solids), shells=len(obj.Shells), faces=len(obj.Faces),
                edges=len(obj.Edges), vertices=len(obj.Vertexes), area=obj.Area,
                volume=obj.Volume if obj.Solids else None,
                bounds=[box.XMin, box.YMin, box.ZMin, box.XMax, box.YMax, box.ZMax])


def directed(source, target, count):
    # Sample every edge, including short seam fragments.
    worst = 0.0
    for edge in source.Edges:
        lo, hi = edge.ParameterRange
        for i in range(count + 1):
            point = edge.valueAt(lo + (hi - lo) * i / count)
            distance = Part.Vertex(point).distToShape(target)[0]
            if not math.isfinite(distance):
                raise ValueError("Non-finite OCCT distance")
            worst = max(worst, distance)
    return worst


def section(request, a, b):
    supports = request.get("commonSupports")
    if supports is not None:
        # OCCT may return degree-one polylines from section(). The common
        # solid has its own fitted edge geometry. Select by face adjacency
        # rather than curve degree so that seam edges do not enter the test.
        if len(set(supports)) != 2:
            raise ValueError("Specify two distinct surface type IDs")
        common = a.common(b)
        selected = [] if common.isNull() else [
            edge for edge in common.Edges
            if sorted(face.Surface.TypeId for face in common.ancestorsOfType(edge, Part.Face)) == sorted(supports)
        ]
        result = Part.makeCompound(selected) if selected else Part.Shape()
    else:
        result = a.section(b)
    edges = result.Edges if not result.isNull() else []
    wires = [Part.Wire(group) for group in Part.sortEdges(edges)] if edges else []
    report = dict(edges=len(edges), vertices=0 if result.isNull() else len(result.Vertexes),
                  wires=[dict(length=w.Length, closed=w.isClosed()) for w in wires])
    if "curves" not in request:
        return report

    count = request.get("samples", 64)
    if not isinstance(count, int) or not 2 <= count <= 4096:
        raise ValueError("samples must be in 2..4096")
    candidates = [shape(spec) for spec in request["curves"]]
    if len(candidates) != len(wires):
        raise ValueError(f"Expected {len(wires)} curves, received {len(candidates)}")
    matches = []
    used = set()
    for curve in candidates:
        if curve.ShapeType != "Edge":
            raise ValueError("Comparison requires individual edges")
        # Reject duplicate nearest matches instead of forcing a bijection.
        anchor = Part.Vertex(curve.valueAt(curve.FirstParameter))
        index = min(range(len(wires)), key=lambda i: anchor.distToShape(wires[i])[0])
        if index in used:
            raise ValueError("Two curves matched the same wire")
        used.add(index)
        wire = wires[index]
        matches.append(dict(wire=index, length=curve.Length,
                            closure=(curve.valueAt(curve.LastParameter) - anchor.Point).Length,
                            toSection=directed(curve, wire, count),
                            fromSection=directed(wire, curve, count)))
    report.update(matches=matches, samplesPerEdge=count + 1)
    return report


def execute(request):
    op = request["op"]
    if op == "version":
        return dict(freecad=App.Version()[:3], occt=Part.OCC_VERSION)
    a = shape(request["a"])
    if op == "inspect":
        return properties(a)
    b = shape(request["b"])
    if op == "section":
        return section(request, a, b)
    if op == "distance":
        distance, pairs, _ = a.distToShape(b)
        return dict(distance=distance, closest=[[list(p), list(q)] for p, q in pairs])
    if op in ("cut", "common", "fuse"):
        return properties(getattr(a, op)(b))
    raise ValueError(f"Unknown operation {op}")


for line in sys.stdin.buffer:
    try:
        response = json.dumps({"result": execute(json.loads(line))}, allow_nan=False)
    except Exception as error:
        response = json.dumps({"error": f"{type(error).__name__}: {error}"})
    print(response, file=replies, flush=True)
