"""One JSON request per line, in FreeCAD's Python. No GUI or open document."""
import hashlib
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
        def check_pin():
            if spec.get("sha256") is not None:
                digest = hashlib.sha256()
                with open(path, "rb") as stream:
                    for block in iter(lambda: stream.read(65536), b""):
                        digest.update(block)
                if digest.hexdigest() != spec["sha256"].lower():
                    raise ValueError("STEP SHA-256 mismatch. Restore or requalify the file")
        check_pin()
        result = Part.read(path)
        check_pin()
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


def properties(obj, tight=False):
    if obj.isNull() or not obj.Vertexes:
        return {"empty": True}
    # OCCT's ordinary box may overestimate extrema of trimmed curved faces.
    box = obj.optimalBoundingBox(False, False) if tight else obj.BoundBox
    return dict(empty=False, valid=obj.isValid(), closed=obj.isClosed(),
                solids=len(obj.Solids), shells=len(obj.Shells), faces=len(obj.Faces),
                edges=len(obj.Edges), vertices=len(obj.Vertexes), area=obj.Area,
                volume=obj.Volume if obj.Solids else None,
                centroid=list(obj.Solids[0].CenterOfMass) if len(obj.Solids) == 1 else None,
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


def boundary_samples(source, target):
    if not source.Faces or not target.Faces:
        raise ValueError("Boundary comparison requires faces on both shapes")
    # Measuring against a solid would count interior points as zero distance.
    boundary = Part.makeCompound(target.Faces)
    worst = directed(source, boundary, 8)
    samples = 0
    for index, face in enumerate(source.Faces):
        u0, u1, v0, v1 = face.ParameterRange
        start = samples
        for n in (5, 15):
            for i in range(n):
                for j in range(n):
                    point = face.valueAt(u0 + (u1-u0)*(i+.5)/n, v0 + (v1-v0)*(j+.5)/n)
                    if not face.isInside(point, 1e-7, False):
                        continue
                    distance = Part.Vertex(point).distToShape(boundary)[0]
                    if not math.isfinite(distance):
                        raise ValueError("Non-finite OCCT face distance")
                    worst = max(worst, distance)
                    samples += 1
            if samples > start:
                break
        if samples == start:
            raise ValueError(f"No interior sample on trimmed face {index + 1}")
    return dict(maxMm=worst, faceSamples=samples, edgeSamples=9*len(source.Edges))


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


def measure_ring_cut(solid):
    """Independent flux integral for contractible openings on one ring torus.

    Use the imported supports and OCCT edges. The two primitives have
    v-derivative p dot (p_u cross p_v) / 3 about the torus center. Orient
    each wire with the removed torus patch on its left. The cutter patch
    runs the other way. Generator seams contribute zero because du = 0.
    """
    solid.check()
    rings = [f.Surface for f in solid.Faces if f.Surface.TypeId == "Part::GeomToroid"]
    walls = [f.Surface for f in solid.Faces if f.Surface.TypeId == "Part::GeomCylinder"]
    if not rings or len(rings) + len(walls) != len(solid.Faces):
        raise ValueError("Expected ring torus and cylinder supports")
    ring = rings[0]
    major, minor = ring.MajorRadius, ring.MinorRadius
    stock = 2 * math.pi**2 * major * minor**2
    if not walls:
        return dict(boundaryVolume=stock, removedVolume=0, openings=0)
    wall = walls[0]
    radius = wall.Radius
    offset = wall.Center - ring.Center
    x_axis = (wall.value(0, 0) - wall.Center) * (1 / radius)
    y_axis = wall.Axis.cross(x_axis)
    cx, cy = offset.dot(x_axis), offset.dot(y_axis)
    edges = [edge for edge in solid.Edges
             if sorted(f.Surface.TypeId for f in solid.ancestorsOfType(edge, Part.Face))
             == ["Part::GeomCylinder", "Part::GeomToroid"]]
    if not edges:
        raise ValueError("Missing torus/cylinder edges")
    groups = Part.sortEdges(edges)
    loss = 0.0
    for group in groups:
        wire = Part.Wire(group)
        if not wire.isClosed():
            raise ValueError("Open intersection wire")
        samples = []
        for edge in wire.OrderedEdges:
            lo, hi = edge.ParameterRange
            if edge.Orientation == "Reversed":
                lo, hi = hi, lo
            for i in range(512):
                p = edge.valueAt(lo + (hi - lo) * i / 512)
                u, v = ring.parameter(p)
                a, h = wall.parameter(p)
                if samples:
                    v = samples[-1][1] + math.remainder(v - samples[-1][1], math.tau)
                r = minor / 3 * ((major**2 + minor**2) * math.sin(v)
                                 + major * minor * (1.5 * v + math.sin(2 * v) / 4))
                w = h * radius / 3 * (radius + cx * math.cos(a) + cy * math.sin(a))
                samples.append((u, v, a, r, w))

        def integral(stride):
            areas, flux = [], []
            for i in range(0, len(samples), stride):
                u, v, a, r, w = samples[i]
                up, vp, ap, rp, wp = samples[i - stride]
                du = math.remainder(u - up, math.tau)
                da = math.remainder(a - ap, math.tau)
                areas.append(-(v + vp) * du)
                flux.append((w + wp) * da - (r + rp) * du)
            return math.copysign(.5, math.fsum(areas)) * math.fsum(flux)

        # Richardson extrapolation on nested trapezoid rules.
        loss += (4 * integral(1) - integral(2)) / 3
    return dict(boundaryVolume=stock - loss, removedVolume=loss, openings=len(groups))


def require_solid(obj):
    if len(obj.Solids) != 1 or not obj.isValid() or not obj.isClosed() or obj.Volume <= 0:
        raise ValueError("Expected one valid, closed, positive-volume solid")
    solid = obj.Solids[0]
    if len(obj.Faces) != len(solid.Faces) or len(obj.Edges) != len(solid.Edges) or len(obj.Vertexes) != len(solid.Vertexes):
        raise ValueError("Unexpected extra geometry next to solid")
    return solid


def locate(obj, request):
    point = vector(request["point"])
    tolerance = positive(request["tolerance"])
    probe = Part.Vertex(point)
    boundary = Part.makeCompound(obj.Faces)
    distance = probe.distToShape(boundary)[0]
    location = "Boundary" if distance <= tolerance else (
        "Inside" if obj.isInside(point, tolerance, False) else "Outside")
    # Return all tied trimmed faces. At a sharp edge there is no unique normal.
    hits = []
    for index, face in enumerate(obj.Faces, 1):
        gap, pairs, _ = probe.distToShape(face)
        if gap > distance + 1e-8:
            continue
        for _, q in pairs:
            u, v = face.Surface.parameter(q)
            normal = face.normalAt(u, v)
            hits.append(dict(face=index, surface=face.Surface.TypeId, point=list(q), u=u, v=v,
                             normal=list(normal) if normal.Length > 1e-12 else None))
    if not hits:
        raise ValueError("No boundary projection")
    return dict(location=location, distance=distance, hits=hits)


def execute(request):
    op = request["op"]
    if op == "version":
        return dict(freecad=App.Version()[:3], occt=Part.OCC_VERSION)
    if op == "mesh":
        import Mesh
        path = os.path.abspath(request["path"])
        if not os.path.isfile(path) or not path.lower().endswith(".stl"):
            raise ValueError("Expected an existing STL file")
        mesh = Mesh.Mesh(path)
        points, triangles = mesh.Topology
        volume = math.fsum(points[i].dot(points[j].cross(points[k])) for i, j, k in triangles) / 6
        return dict(solid=mesh.isSolid(), consistent=not mesh.hasNonUniformOrientedFacets(), signedVolume=volume,
                    volume=mesh.Volume, triangles=mesh.CountFacets)
    a = shape(request["a"])

    def report(obj):
        stats = properties(obj, request.get("tightBounds", False))
        if request.get("ringCut"):
            stats.update(measure_ring_cut(obj))
            # Each regular face here is a disk with Wires - 1 holes.
            stats["euler"] = (len(obj.Vertexes) - len(obj.Edges)
                              + sum(2 - len(face.Wires) for face in obj.Faces))
        return stats

    if op == "inspect":
        return report(a)
    if op == "locate":
        return locate(require_solid(a), request)
    b = shape(request["b"])
    if op == "clearance":
        a, b = require_solid(a), require_solid(b)
        overlap = properties(a.common(b))
        if not overlap["empty"] and (not overlap["valid"] or
                (overlap["solids"] and (not overlap["closed"] or overlap["volume"] <= 0))):
            raise ValueError("Invalid common solid. Clearance unresolved")
        distance, pairs, _ = a.distToShape(b)
        return dict(distance=distance, closest=[[list(p), list(q)] for p, q in pairs],
                    commonVolume=overlap.get("volume") or 0.0)
    if op == "section":
        return section(request, a, b)
    if op == "compareBoundaries":
        return dict(forward=boundary_samples(a, b), reverse=boundary_samples(b, a))
    if op == "distance":
        distance, pairs, _ = a.distToShape(b)
        return dict(distance=distance, closest=[[list(p), list(q)] for p, q in pairs])
    if op in ("cut", "common", "fuse"):
        return report(getattr(a, op)(b))
    raise ValueError(f"Unknown operation {op}")


for line in sys.stdin.buffer:
    try:
        response = json.dumps({"result": execute(json.loads(line))}, allow_nan=False)
    except Exception as error:
        response = json.dumps({"error": f"{type(error).__name__}: {error}"})
    print(response, file=replies, flush=True)
