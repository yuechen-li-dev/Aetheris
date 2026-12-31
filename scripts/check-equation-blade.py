"""Run with FreeCAD's Python against the STEP built from EquationSurfaces/blade.firmament."""

import argparse
import cmath
import json
import math
from pathlib import Path

import FreeCAD as App
import Part


def reference(r, t):
    """Independent section law in complex coordinates and analytic outward normal."""
    x = r * r
    section = complex(x - .25, .28*x*(1-x) + .16*r*(1-1.29*x+.323*x*x))
    tangent = complex(2*r, .56*r*(1-2*x) + .16*(1-3*1.29*x+5*.323*x*x))
    angle = math.radians(35)
    rotation = cmath.exp(1j*angle*t)
    chord = 80-35*t
    xy = complex(8*t*t, 3*t) + chord*rotation*section
    dr = chord*rotation*tangent
    dt = complex(16*t, 3) + rotation*section*(-35 + 1j*angle*chord)
    normal = App.Vector(dt.real, dt.imag, 120).cross(App.Vector(dr.real, dr.imag, 0))
    return App.Vector(xy.real, xy.imag, 120*t), normal.normalize()


def reference_derivatives(u, v):
    # Polynomial section derivatives in the STEP parameter frame, r = 2u - 1.
    r = 2*u-1
    x = r*r
    theta = math.radians(35)
    rot = cmath.exp(1j*theta*v)
    chord = 80-35*v
    q = complex(x-.25, .28*x*(1-x)+.16*r*(1-1.29*x+.323*x*x))
    dq = 2*complex(2*r, .56*r*(1-2*x)+.16*(1-3*1.29*x+5*.323*x*x))
    ddq = 4*complex(2, .56*(1-6*x)+.16*r*(-6*1.29+20*.323*x))
    def vec(z, height=0):
        return App.Vector(z.real, z.imag, height)
    return (vec(chord*rot*dq), vec(complex(16*v,3)+rot*q*(-35+1j*theta*chord),120),
            vec(chord*rot*ddq), vec(rot*dq*(-35+1j*theta*chord)), vec(16+rot*q*(-70j*theta-theta**2*chord)))


def curvature_check(spline, observe):
    """Use OCCT derivatives at independent stations, approaching knots on both sides."""
    def derivatives(u, v):
        return tuple(spline.getDN(u, v, i, j) for i, j in [(1,0), (0,1), (2,0), (1,1), (0,2)])

    def form(jet, n, x, y):
        du, dv, duu, duv, dvv = jet
        area = du.cross(dv).Length
        def uv(direction):
            return (direction.cross(dv).dot(n)/area, du.cross(direction).dot(n)/area)
        a, b = uv(x), uv(y)
        def curvature(p, q):
            return (duu.dot(n)*p[0]*q[0] + duv.dot(n)*(p[0]*q[1]+p[1]*q[0]) + dvv.dot(n)*p[1]*q[1])
        return (curvature(a, a), math.sqrt(2)*curvature(a, b), curvature(b, b))

    def residual(a, b):
        n = a[0].cross(a[1]).normalize()
        m = b[0].cross(b[1]).normalize()
        x = App.Vector(a[0]).normalize()
        y = x-(n+m)*(m.dot(x)/(1+n.dot(m)))
        return math.dist(form(a, n, x, n.cross(x)), form(b, m, y, m.cross(y)))

    us, vs = spline.getUKnots(), spline.getVKnots()
    eye = App.Vector(-.36, -.8, .48)
    def ray(j):
        normal = j[0].cross(j[1]).normalize()
        return normal*(2*normal.dot(eye))-eye
    for u in sorted(set(us+[i/509 for i in range(510)])):
        for v in sorted(set(vs+[i/71 for i in range(72)])):
            actual = derivatives(u,v)
            design = reference_derivatives(u,v)
            observe("curvature_per_mm", residual(design,actual), v, 2*u-1)
            observe("reflection_deg", math.degrees(ray(design).getAngle(ray(actual))), v, 2*u-1)
    eps = 1e-10
    for axis, knots, other in [(0, us, vs), (1, vs, us)]:
        for k in knots[1:-1]:
            for t in sorted(set(other+[i/137 for i in range(138)])):
                u,v = (k,t) if axis == 0 else (t,k)
                du,dv = (eps,0) if axis == 0 else (0,eps)
                a, b = derivatives(u-du,v-dv), derivatives(u+du,v+dv)
                observe("jump_per_mm", residual(a,b), v, 2*u-1)
                observe("curvature_per_mm", residual(reference_derivatives(u-du,v-dv),a),v,2*u-1)
                observe("curvature_per_mm", residual(reference_derivatives(u+du,v+dv),b),v,2*u-1)


def check(path, budget, curvature):
    shape = Part.read(str(path.resolve()))
    if not shape.isValid() or shape.Solids or len(shape.Faces) != 1 or len(shape.Edges) != 4:
        raise ValueError("Expected a valid open blade face with four boundary edges")
    face = shape.Faces[0]
    spline = face.Surface
    if (spline.UDegree, spline.VDegree) != (3, 3) or face.ParameterRange != (0., 1., 0., 1.):
        raise ValueError("Expected a bicubic support on the normalized square")
    worst = {}

    def observe(name, error, t, r=None):
        if not math.isfinite(error):
            raise ValueError(f"Non-finite {name} at r={r}, t={t}")
        if name not in worst or error > worst[name]["error"]:
            worst[name] = {"error": error, "t": t, "r": r}

    # Check the actual 3D trimming curves too. Identify each by its endpoints,
    # independently of the order and edge directions returned by the reader.
    sides = [lambda s: (s, 0), lambda s: (1, s), lambda s: (s, 1), lambda s: (0, s)]
    for edge in face.Edges:
        a, b = edge.ParameterRange
        def endpoint_error(candidate):
            side, reverse = candidate
            return sum((edge.valueAt(p)-face.valueAt(*side(abs(end-reverse)))).Length
                       for end, p in enumerate((a, b)))
        side, reverse = min(((side, flip) for side in sides for flip in (0, 1)), key=endpoint_error)
        sides.remove(side)
        for i in range(102):
            s = i/101
            u, t = side(abs(s-reverse))
            delta = edge.valueAt(a+(b-a)*s)-face.valueAt(u, t)
            observe("edge_to_support_mm", delta.Length, t, 2*u-1)

    # Prime interval counts walk through the knot phases. Include nose, tip,
    # root, both trailing edges and all internal knot lines as well.
    us = sorted(set([i/514 for i in range(515)] + spline.getUKnots()))
    ts = sorted(set([j/127 for j in range(128)] + spline.getVKnots()))
    for t in ts:
        lead = face.valueAt(.5, t)
        tail = (face.valueAt(0, t)+face.valueAt(1, t))*.5
        chord = tail-lead
        observe("chord_mm", abs(chord.Length-(80-35*t)), t)
        observe("twist_deg", abs(math.degrees(math.atan2(chord.y, chord.x))-35*t), t)
        observe("stack_mm", (lead+chord*.25-App.Vector(8*t*t, 3*t, 120*t)).Length, t)
        for u in us:
            r = 2*u-1
            exact, normal = reference(r, t)
            point = face.valueAt(u, t)
            observe("position_mm", (point-exact).Length, t, r)
            observe("normal_deg", math.degrees(normal.getAngle(face.normalAt(u, t))), t, r)
            if r > 0:
                thickness = (point-face.valueAt(1-u, t)).Length
                expected = .32*(80-35*t)*r*(1-.95*r*r)*(1-.34*r*r)
                observe("section_thickness_mm", abs(thickness-expected), t, r)
    limits = {"edge_to_support_mm": 1e-6, "position_mm": budget, "normal_deg": .05, "section_thickness_mm": 2*budget,
              "chord_mm": budget, "twist_deg": .01, "stack_mm": budget}
    if curvature is not None:
        curvature_check(spline, observe)
        limits.update(curvature_per_mm=curvature, jump_per_mm=curvature)
    failed = [key for key in limits if worst[key]["error"] > limits[key]]
    print(json.dumps({"freecad": App.Version()[:3], "shape": shape.ShapeType,
                      "poles": [spline.NbUPoles, spline.NbVPoles], "samples": len(us)*len(ts),
                      "sections": len(ts), "worst": worst, "limits": limits, "failed": failed}, indent=2))
    return int(bool(failed))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("step", type=Path)
    parser.add_argument("--budget-mm", type=float, default=.005)
    parser.add_argument("--curvature-per-mm", type=float, help="check curvature error and knot jumps against this limit")
    args = parser.parse_args()
    if args.curvature_per_mm is not None and not (0 < args.curvature_per_mm < math.inf):
        parser.error("curvature limit must be finite and positive")
    if not math.isfinite(args.budget_mm) or args.budget_mm <= 0:
        parser.error("budget must be finite and positive")
    raise SystemExit(check(args.step, args.budget_mm, args.curvature_per_mm))
