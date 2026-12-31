"""Run in FreeCAD Python. Check the three sheets emitted by blade-root or fender."""
import argparse
import json
import math
from pathlib import Path

import FreeCAD
import Part
from step_surface_jets import derivatives, curvature_residual


def join(first, second):
    # Independent of the native sample count. Approach both sides of each break.
    stations = {i/509 for i in range(510)}
    for surface in (first, second):
        for u in surface.getUKnots()[1:-1]:
            stations.update((u-1e-10, u+1e-10))
    worst = {}
    for u in sorted(stations):
        a = derivatives(first, u, 1.)
        b = derivatives(second, u, 0.)
        n, m = a[0].cross(a[1]), b[0].cross(b[1])
        angle = math.degrees(math.atan2(n.cross(m).Length, n.dot(m)))
        gap = (first.value(u, 1.)-second.value(u, 0.)).Length
        for key, value in [("gap_mm", gap), ("normal_deg", angle),
                           ("curvature_per_mm", curvature_residual(a, b))]:
            if not math.isfinite(value):
                raise ValueError(f"Non-finite {key} at {u}")
            if key not in worst or value > worst[key]["value"]:
                worst[key] = dict(value=value, u=u)
    worst["samples"] = len(stations)
    return worst


def check(step, fixture, points):
    shape = Part.read(str(step.resolve()))
    if not shape.isValid() or shape.Solids or len(shape.Faces) != 3:
        raise ValueError("Expected three valid open faces")
    for face in shape.Faces:
        if face.ParameterRange != (0., 1., 0., 1.) or len(face.Edges) != 4:
            raise ValueError("Expected four untrimmed boundary edges on each unit square")
        if face.Orientation != ("Reversed" if fixture == "blade" else "Forward"):
            raise ValueError("Unexpected face orientation")
    surfaces = [face.Surface for face in shape.Faces]
    middle, = [s for s in surfaces if s.VDegree == 5 and s.UDegree in (3, 5)]
    left, right = sorted([s for s in surfaces if (s.UDegree, s.VDegree) == (3, 3)],
                         key=lambda s: (s.value(.5, 1)-middle.value(.5, 0)).Length)
    rails = [join(left, middle), join(middle, right)]
    internal = max((curvature_residual(derivatives(middle, k-1e-10, v/137),
                                       derivatives(middle, k+1e-10, v/137))
                    for k in middle.getUKnots()[1:-1] for v in range(138)), default=0)
    print(json.dumps(dict(fixture=fixture, occt=Part.OCC_VERSION, rails=rails,
                          max_internal_jump_per_mm=internal), indent=2))
    for rail in rails:
        if (rail["gap_mm"]["value"] > 1e-7 or rail["normal_deg"]["value"] > .001
                or rail["curvature_per_mm"]["value"] > 1e-6):
            raise ValueError("G2 check failed")
    if internal > 1e-4:
        raise ValueError("Unexpected internal curvature jump")
    if points:
        if points.suffix != ".json" or fixture != "fender":
            raise ValueError("Use a separate .json file for the fender samples")
        def sample(s, u, v):
            normal = s.getDN(u, v, 1, 0).cross(s.getDN(u, v, 0, 1)).normalize()
            return [*s.value(u, v), *normal]
        with points.open("w") as output:
            json.dump([[[sample(s, i/53, j/211) for j in range(212)] for i in range(54)]
                       for s in (left, middle, right)], output, allow_nan=False)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture", choices=["blade", "fender"])
    parser.add_argument("step", type=Path)
    parser.add_argument("--points", type=Path)
    args = parser.parse_args()
    check(args.step, args.fixture, args.points)
