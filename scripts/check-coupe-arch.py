"""Check a Firmament wheel-arch sheet before and after an OCCT STEP rewrite.
Run using FreeCAD Python. Supply a separate output path for the second STEP.
"""
import argparse
import json
import math
from pathlib import Path

import FreeCAD
import Part


def require(condition, message):
    if not condition:
        raise ValueError(message)


def inspect(path, radius):
    shape = Part.read(str(path.resolve()))
    require(shape.isValid() and len(shape.Faces) == 1 and not shape.Solids, "Expected one valid sheet")
    face, = shape.Faces
    require(len(face.Wires) == 1 and face.OuterWire.isClosed() and len(face.Edges) == 6,
            "Expected six edges in a single closed outer loop")
    require(face.Orientation == "Reversed" and face.normalAt(.1, .9).y > 0, "Inverted outside")
    require(math.dist(face.ParameterRange, (0., 1., 0., 1.)) < 1e-12, "Lost normalized parameters")
    require(face.getTolerance(1) <= 1e-6, "Reader inflated the face tolerance")
    worst_lift = 0
    samples = []
    # The longest edge must be the full arch. Check all six pcurves, including
    # those on the short remnants of the original south edge.
    edges = sorted(face.Edges, key=lambda e: e.Length, reverse=True)
    for index, edge in enumerate(edges):
        trace, first, last = face.curveOnSurface(edge)
        require(trace is not None and first < last, "Missing pcurve")
        count = 4099 if index == 0 else 223
        for i in range(count+1):
            t = i/count
            uv = trace.value(first + t*(last-first))
            xyz = edge.valueAt(edge.FirstParameter + t*(edge.LastParameter-edge.FirstParameter))
            lift = (face.valueAt(uv.x, uv.y)-xyz).Length
            require(math.isfinite(lift) and lift < 1e-6, f"Lift error on edge {index} at {t}")
            worst_lift = max(worst_lift, lift)
            if index == 0:
                samples.append(list(xyz))
    radial = max(abs(math.hypot(x-985, z-333)-radius) for x, _, z in samples)
    require(radial < 1e-6, "Projected radius changed")
    require(abs(max(p[2] for p in samples)-(333+radius)) < .001, "Wrong arc retained")
    require(all(abs(p[2]-165) < 1e-6 for p in (samples[0], samples[-1])), "Endpoints left the sill")
    # Classify both sides independently. Do not accept a good curve on a face
    # that still covers the opening, or an inverted retained region.
    kept = []
    removed = 0
    for i in range(83):
        for j in range(59):
            u, v = (i+.5)/83, (j+.5)/59
            point = face.valueAt(u, v)
            outside = math.hypot(point.x-985, point.z-333) > radius
            require(face.isPartOfDomain(u, v) == outside, f"Wrong side at {u}, {v}")
            if outside:
                kept.append(list(point))
            else:
                removed += 1
    require(removed and kept, "Lost either the opening or the surrounding skin")
    report = dict(area_mm2=shape.Area, edge_length_mm=edges[0].Length,
                  edge_poles=edges[0].Curve.NbPoles, face_tolerance_mm=face.getTolerance(1),
                  peak_lift_mm=worst_lift, peak_radius_error_mm=radial,
                  outside_samples=len(kept), inside_samples=removed)
    return shape, report, samples, kept


def check(args):
    require(args.step.resolve() != args.output.resolve() and args.output.suffix.lower() in (".step", ".stp"),
            "Use a separate STEP output")
    shape, initial, edge, kept = inspect(args.step, args.radius)
    shape.exportStep(str(args.output.resolve()))
    _, result, reopened, points = inspect(args.output, args.radius)
    if math.dist(edge[0], reopened[-1]) < math.dist(edge[0], reopened[0]):
        reopened.reverse()
    drift = max(math.dist(p, q) for p, q in zip(edge, reopened, strict=True))
    area_delta = abs(initial["area_mm2"]-result["area_mm2"])
    require(drift < 1e-6 and area_delta < .01 and len(kept) == len(points), "Round trip changed the trim")
    require("AP242" in args.output.read_text(errors="replace")[:2048], "Set the FreeCAD STEP export schema to AP242")
    if args.points:
        require(args.points.suffix == ".json", "Use a JSON output for samples")
        args.points.write_text(json.dumps(dict(edge=reopened, skin=points), allow_nan=False))
    print(json.dumps(dict(occt=Part.OCC_VERSION, radius_mm=args.radius, first=initial, second=result,
                          max_edge_drift_mm=drift, area_change_mm2=area_delta), indent=2, allow_nan=False))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("step", type=Path)
    parser.add_argument("output", type=Path)
    parser.add_argument("--radius", type=float, default=366)
    parser.add_argument("--points", type=Path)
    check(parser.parse_args())
