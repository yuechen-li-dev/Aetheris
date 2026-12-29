using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public static partial class BoundedSurfaceIntersector
{
    private static SurfaceIntersectionResult PlaneCylinder(SurfaceIntersectionRequest request, bool reverse)
    {
        var r = reverse ? Swap(request) : request;
        var plane = r.SurfaceA.Plane!.Value;
        var tube = r.SurfaceB.Cylinder!.Value;
        var window = r.DomainA;
        var trim = r.DomainB;
        var axis = tube.Axis.ToVector();
        var n = plane.Normal.ToVector();
        var dz = n.Dot(axis);
        var nx = n.Dot(tube.XAxis.ToVector());
        var ny = n.Dot(tube.YAxis.ToVector());
        var radial = double.Hypot(nx, ny);
        var phase = double.Atan2(ny, nx);
        var offset = (plane.Origin - tube.Origin).Dot(n);
        var budget = double.Min(r.IntersectionTolerance, r.PcurveTolerance);
        var branches = new List<SurfaceIntersectionBranch>();
        if (trim.UMax - trim.UMin > double.Tau + 1e-12)
            return Failure(request, SurfaceIntersectionClassification.Unsupported, "surf-cylinder-multiple-turns");

        // The plane equation on the cylinder is dz*v + R*radial*cos(u-phase) = offset.
        // For an axial plane solve for u instead. A double root is a contact line.
        if (double.Abs(dz) <= 1e-14)
        {
            if (double.Abs(dz) * double.Max(double.Abs(trim.VMin), double.Abs(trim.VMax)) > budget)
                return Uncertain();
            var amplitude = tube.Radius * radial;
            var gap = double.Abs(offset) - amplitude;
            if (gap > r.IntersectionTolerance) return Complete(request, branches);
            // Do not collapse distinct roots just because their radial separation is small.
            var tangent = gap == 0;
            if (!tangent && double.Abs(gap) <= r.IntersectionTolerance)
                return Failure(request, SurfaceIntersectionClassification.Ambiguous, "surf-cylinder-near-generator-contact");
            var theta = tangent ? (offset < 0 ? double.Pi : 0) : double.Acos(offset / amplitude);
            foreach (var angle in tangent ? new[] { phase + theta } : new[] { phase + theta, phase - theta })
            {
                var u = angle + double.Tau * double.Ceiling((trim.UMin - angle) / double.Tau);
                if (u > trim.UMax + 1e-13) continue;
                var origin = tube.Evaluate(u, 0);
                var uv = PlaneUv(plane, origin);
                double lo = trim.VMin, hi = trim.VMax;
                if (!Clip(uv.U, axis.Dot(plane.UAxis.ToVector()), window.UMin, window.UMax, ref lo, ref hi) ||
                    !Clip(uv.V, axis.Dot(plane.VAxis.ToVector()), window.VMin, window.VMax, ref lo, ref hi)) continue;
                if (tangent) return Failure(request, SurfaceIntersectionClassification.TangentContact, "surf-cylinder-generator-contact");
                var interval = new ParameterInterval(lo, hi);
                var line = new Line3Curve(origin, tube.Axis);
                var a = PcurveGeometry.Line(interval, PlaneUv(plane, line.Evaluate(lo)), PlaneUv(plane, line.Evaluate(hi)));
                var b = PcurveGeometry.Line(interval, new(u, lo), new(u, hi));
                if (!Add("generator", CurveGeometry.FromLine(line), interval, a, b)) return Uncertain();
            }
            return Complete(request, branches);
        }

        // Choose the major axis in the plane of both normals. Parameter t=u-phase
        // increases with cylinder longitude even if the plane normal is reversed.
        var height = offset / dz;
        var rise = -tube.Radius * radial / dz;
        var center = tube.Origin + axis * height;
        var circle = radial == 0;
        if (circle) phase = 0;
        var x = tube.XAxis.ToVector() * double.Cos(phase) + tube.YAxis.ToVector() * double.Sin(phase);
        var y = axis.Cross(x);
        var cosine = x * tube.Radius + axis * rise;
        var sine = y * tube.Radius;
        if (!double.IsFinite(cosine.Length) || !double.IsFinite(height)) return Uncertain();
        var curve = circle
            ? CurveGeometry.FromCircle(new(center, tube.Axis, tube.Radius, tube.XAxis))
            : CurveGeometry.FromEllipse(new(center, Direction3D.Create(n * double.Sign(dz)), cosine.Length,
                tube.Radius, Direction3D.Create(cosine)));
        SurfaceParameterPoint Project(Vector3D v) => new(v.Dot(plane.UAxis.ToVector()), v.Dot(plane.VAxis.ToVector()));
        var c = PlaneUv(plane, center);
        var p = Project(cosine);
        var q = Project(sine);
        var start = trim.UMin - phase;
        var end = trim.UMax - phase;
        var cuts = new SortedSet<double> { start, end };
        (double Origin, double Cosine, double Sine, double Min, double Max)[] limits = [ (c.U, p.U, q.U, window.UMin, window.UMax), (c.V, p.V, q.V, window.VMin, window.VMax),
            (height, rise, 0d, trim.VMin, trim.VMax) ];
        foreach (var (origin, a, b, min, max) in limits)
        {
            var radius = double.Hypot(a, b);
            if (radius == 0) continue;
            // A window touching only an extremum has no positive-length arc.
            // Otherwise the sole midpoint sample can coincide with that point.
            if (origin + radius <= min || origin - radius >= max) return Complete(request, branches);
            foreach (var bound in new[] { min, max })
            {
                var k = (bound - origin) / radius;
                if (double.Abs(k) >= 1) continue; // touching a trim does not split an arc
                var angle = double.Atan2(b, a);
                foreach (var root in new[] { angle + double.Acos(k), angle - double.Acos(k) })
                {
                    var t = root + double.Tau * double.Ceiling((start - root) / double.Tau);
                    if (t > start && t < end) cuts.Add(t);
                }
            }
        }
        var sorted = cuts.ToArray();
        for (int i = 1; i < sorted.Length; ++i)
        {
            var interval = new ParameterInterval(sorted[i - 1], sorted[i]);
            var mid = Mid(interval);
            if (limits.Any(l => {
                var v = l.Origin + l.Cosine * double.Cos(mid) + l.Sine * double.Sin(mid);
                return v < l.Min || v > l.Max;
            })) continue;
            if (interval.End - interval.Start < 1e-13) return Uncertain();
            var onPlane = PcurveGeometry.Ellipse(interval, c, p, q);
            var onTube = SectionHeight(interval, phase, height, rise, budget);
            if (onTube is null || !Add(circle ? "circle" : "ellipse", curve, interval, onPlane, onTube))
                return Uncertain();
        }
        return Complete(request, branches);

        SurfaceIntersectionResult Uncertain() =>
            Failure(request, SurfaceIntersectionClassification.NumericalFailure, "surf-cylinder-section-tolerance-exhausted");

        bool Add(string kind, CurveGeometry geometry, ParameterInterval interval, PcurveGeometry a, PcurveGeometry b)
        {
            var suffix = branches.Count == 0 ? kind : kind + "-" + branches.Count;
            var branch = Branch(request, suffix, geometry, interval, reverse ? b : a, reverse ? a : b);
            if (!(branch.Evidence.MaximumResidual <= budget)) return false;
            branches.Add(branch);
            return true;
        }
    }

    // Cubic Hermite interpolation of v(t)=h+r*cos(t) has error <= |r|*step^4/384.
    // Linear u(t) is reproduced exactly. Reserve half the tolerance for roundoff.
    private static PcurveGeometry? SectionHeight(ParameterInterval domain, double phase, double h, double r, double tolerance)
    {
        if (r == 0) return PcurveGeometry.Line(domain, new(domain.Start + phase, h), new(domain.End + phase, h));
        var span = domain.End - domain.Start;
        var required = span * double.Sqrt(double.Sqrt(double.Abs(r) / (192 * tolerance)));
        if (!(required <= 4096)) return null;
        var count = int.Max(1, (int)double.Ceiling(required));
        var knots = Enumerable.Range(0, count + 1).Select(i => i == count ? domain.End : domain.Start + span * i / count).ToArray();
        var multiplicities = Enumerable.Repeat(3, count + 1).ToArray();
        multiplicities[0] = multiplicities[^1] = 4;
        var points = new List<Point3D>();
        for (int i = 0; i <= count; ++i)
        {
            var t = knots[i];
            var pt = new Point3D(t + phase, h + r * double.Cos(t), 0);
            var tangent = new Vector3D(1, -r * double.Sin(t), 0);
            if (i > 0) points.Add(pt - tangent * ((t - knots[i - 1]) / 3));
            points.Add(pt);
            if (i < count) points.Add(pt + tangent * ((knots[i + 1] - t) / 3));
        }
        return PcurveGeometry.Polynomial(domain, new(3, points, multiplicities, knots, "UNSPECIFIED", false, false, "UNSPECIFIED"));
    }
}
