using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using static Aetheris.Surfacing.SectionBernstein;

namespace Aetheris.Surfacing;

public static partial class BoundedSurfaceIntersector
{
    private static SurfaceIntersectionResult SectionSpline(SurfaceIntersectionRequest r, bool reverse)
    {
        var original = reverse ? Swap(r) : r;
        var s = r.SurfaceB.BSplineSurfaceWithKnots!;
        var plane = r.SurfaceA.Plane!.Value;
        var tol = Math.Min(r.IntersectionTolerance, r.PcurveTolerance);
        var dist = s.ControlPoints.SelectMany(row => row.Select(p => (p - plane.Origin).Dot(plane.Normal.ToVector()))).ToArray();
        if (dist.All(d => d == 0)) return Failure(original, SurfaceIntersectionClassification.CoincidentRegion, "surf-intersection-coincident-region");
        if (dist.Min() > 0 || dist.Max() < 0)
        {
            var empty = Complete(original, []);
            return dist.Min() > tol || dist.Max() < -tol ? empty :
                empty with { Diagnostics = ["spline-section-separated-within-tolerance"] };
        }
        try
        {
            // A one-sided Bezier span can vanish only on its boundary (unless
            // identically zero). Internal knots may themselves carry contacts.
            if (dist.Min() >= 0 || dist.Max() <= 0)
            {
                var exact = PlaneSpline(r with { IntersectionTolerance = 0 }, reverse);
                if (exact is { Count: > 0 })
                {
                    // Every zero corner must belong to a complete boundary row.
                    // Otherwise the exact iso-curves could hide another contact.
                    var net = s.ControlPoints.Select(row => row.Select(p =>
                        (p - plane.Origin).Dot(plane.Normal.ToVector())).ToArray()).ToArray();
                    bool Covered(double u, double v) =>
                        u == s.DomainStartU && net[0].All(x => x == 0) ||
                        u == s.DomainEndU && net[^1].All(x => x == 0) ||
                        v == s.DomainStartV && net.All(row => row[0] == 0) ||
                        v == s.DomainEndV && net.All(row => row[^1] == 0);
                    foreach (var (rows, u0, u1) in Spans(net, s.FullKnotsU, s.DegreeU, r.DomainB.UMin, r.DomainB.UMax))
                        foreach (var (cols, v0, v1) in Spans(Transpose(rows), s.FullKnotsV, s.DegreeV, r.DomainB.VMin, r.DomainB.VMax))
                        {
                            if (cols.All(col => col.All(x => x == 0)))
                                return Failure(original, SurfaceIntersectionClassification.CoincidentRegion,
                                    "spline-section-coincident-span");
                            if (cols[0][0] == 0 && !Covered(u0, v0) || cols[0][^1] == 0 && !Covered(u1, v0) ||
                                cols[^1][0] == 0 && !Covered(u0, v1) || cols[^1][^1] == 0 && !Covered(u1, v1))
                                throw new Unresolved("additional-knot-contact");
                        }
                }
                if (exact is not null && exact.Any(b => (reverse ? b.PcurveOnB : b.PcurveOnA)
                    .PolynomialCurve!.Value.ControlPoints.Any(p => !Inside(p, r.DomainA))))
                    throw new Unresolved("boundary-needs-plane-clipping");
                if (exact is { Count: > 0 } && exact.All(b => b.Evidence.MaximumResidual <= tol))
                    return Complete(original, exact.Select(b => b with
                    {
                        Evidence = b.Evidence with
                        { IntersectionTolerance = r.IntersectionTolerance }
                    }).ToArray());
                throw new Unresolved("near-contact");
            }
            var arcs = new PlaneSplineDiscovery().Find(s, plane, r.DomainB);
            var edges = new List<SurfaceIntersectionBranch>();
            int budget = 8192;
            foreach (var path in Connect(arcs, r.DomainB))
            {
                var xyz = new List<Point3D>();
                var uv = new List<Point3D>();
                double worst = 0;
                int probes = 0;
                double fitLimit = tol;
                foreach (var f in path)
                {
                    // Absolute tolerance alone can flatten a small loop while
                    // all samples still pass both lift checks.
                    Point3D LiftAt(double t)
                    {
                        var q = f(t);
                        return s.Evaluate(q.X, q.Y);
                    }
                    var extent = (LiftAt(0) - LiftAt(.5)).Length + (LiftAt(.5) - LiftAt(1)).Length;
                    fitLimit = Math.Min(tol, extent * 1e-4);
                    Fit(f, 0, 1, 0);
                }
                int count = (xyz.Count - 1) / 3;
                var interval = new ParameterInterval(0, count);
                BSpline3Curve Curve(IReadOnlyList<Point3D> pts) =>
                    new(3, pts, Enumerable.Range(0, count + 1).Select(i => i == 0 || i == count ? 4 : 3).ToArray(),
                        Enumerable.Range(0, count + 1).Select(i => (double)i).ToArray(), "UNSPECIFIED", false, false, "UNSPECIFIED");
                var space = CurveGeometry.FromBSpline(Curve(xyz));
                var onPlane = PcurveGeometry.Polynomial(interval, Curve(xyz.Select(p =>
                {
                    var q = PlaneUv(plane, p);
                    return new Point3D(q.U, q.V, 0);
                }).ToArray()));
                var onSpline = PcurveGeometry.Polynomial(interval, Curve(uv));
                var branch = Branch(original, $"section-{edges.Count}", space, interval,
                    reverse ? onSpline : onPlane, reverse ? onPlane : onSpline);
                worst = Math.Max(worst, branch.Evidence.MaximumResidual);
                if (!(worst <= tol)) throw new Unresolved("dual-lift");
                edges.Add(branch with
                {
                    Evidence = new(r.IntersectionTolerance, r.PcurveTolerance, worst,
                    probes + 65, "bernstein-" + string.Join("-", arcs.Select(a => a.Method).Distinct()) + "-hermite")
                });

                void Fit(Func<double, Point3D> f, double left, double right, int depth)
                {
                    if (--budget < 0 || depth > 16) throw new Unresolved("fit-budget");
                    var h = right - left;
                    Point3D Param(double t) => f(left + h * t);
                    Point3D Lift(Point3D q) => s.Evaluate(q.X, q.Y);
                    Point3D World(double t) => Lift(Param(t));
                    var u = Hermite(Param);
                    var x = Hermite(World);
                    double gap = 0;
                    foreach (var t in new[] { .09, .25, .38, .5, .61, .75, .92 })
                    {
                        var p = Cubic(x, t);
                        var q = Cubic(u, t);
                        if (!Inside(q, r.DomainB)) { gap = double.PositiveInfinity; break; }
                        var a = PlaneUv(plane, p);
                        var point = plane.Evaluate(a.U, a.V);
                        var lifted = Lift(q);
                        gap = Math.Max(gap, Math.Max((World(t) - p).Length, Math.Max((p - lifted).Length,
                            Math.Max((p - point).Length, (lifted - point).Length))));
                        probes++;
                    }
                    if (!(gap <= fitLimit * .8))
                    {
                        Fit(f, left, (left + right) * .5, depth + 1);
                        Fit(f, (left + right) * .5, right, depth + 1);
                        return;
                    }
                    foreach (var p in x)
                    {
                        var a = PlaneUv(plane, p);
                        if (!Inside(new(a.U, a.V, 0), r.DomainA)) throw new Unresolved("plane-window");
                    }
                    worst = Math.Max(worst, gap);
                    if (xyz.Count == 0) { xyz.Add(x[0]); uv.Add(u[0]); }
                    else if ((xyz[^1] - x[0]).Length > tol * .1) throw new Unresolved("endpoint-gap");
                    xyz.AddRange(x[1..]);
                    uv.AddRange(u[1..]);
                }
            }
            return Complete(original, edges);
        }
        catch (Unresolved e) { return Failure(original, SurfaceIntersectionClassification.Ambiguous, "spline-section-" + e.Message); }
    }

    private static bool Inside(Point3D p, SurfaceParameterDomain d) =>
        p.X >= d.UMin - 1e-12 && p.X <= d.UMax + 1e-12 && p.Y >= d.VMin - 1e-12 && p.Y <= d.VMax + 1e-12;

    private static Point3D[] Hermite(Func<double, Point3D> f)
    {
        const double h = .001;
        Point3D Handle(double t, double d)
        {
            var p = f(t);
            return p + ((f(t + d) - p) * 48 - (f(t + 2 * d) - p) * 36 + (f(t + 3 * d) - p) * 16 - (f(t + 4 * d) - p) * 3) * (1 / (36 * h));
        }
        return [f(0), Handle(0, h), Handle(1, -h), f(1)];
    }

    private static Point3D Cubic(Point3D[] p, double t)
    {
        var u = 1 - t;
        return p[0] + (p[1] - p[0]) * (3 * t * u * u) + (p[2] - p[0]) * (3 * t * t * u) + (p[3] - p[0]) * (t * t * t);
    }

    // Associate ends only in the same parameter chart. A regular interior
    // event has two incident arcs. Never bridge a gap to a nearest neighbor.
    private static IEnumerable<List<Func<double, Point3D>>> Connect(
        List<PlaneSplineDiscovery.Arc> arcs, SurfaceParameterDomain d)
    {
        var nodes = new List<(Point3D P, List<(int Edge, bool Back)> Uses)>();
        int Node(Point3D q)
        {
            bool Same(Point3D a) => Math.Abs(a.X - q.X) <= 1e-10 * (d.UMax - d.UMin) &&
                                  Math.Abs(a.Y - q.Y) <= 1e-10 * (d.VMax - d.VMin);
            int j = nodes.FindIndex(n => Same(n.P));
            if (j >= 0) return j;
            nodes.Add((q, []));
            return nodes.Count - 1;
        }
        var ends = new (int A, int B)[arcs.Count];
        for (int i = 0; i < arcs.Count; i++)
        {
            int a = Node(arcs[i].At(0)), b = Node(arcs[i].At(1));
            if (a == b) throw new Unresolved("collapsed-arc");
            nodes[a].Uses.Add((i, false));
            nodes[b].Uses.Add((i, true));
            ends[i] = (a, b);
        }
        var seen = new HashSet<int>();
        foreach (var (p, uses) in nodes.OrderBy(n => n.Uses.Count))
        {
            if (uses.Count > 2 || uses.Count == 1 &&
                Math.Min(Math.Abs(p.X - d.UMin), Math.Abs(p.X - d.UMax)) > 1e-9 * (d.UMax - d.UMin) &&
                Math.Min(Math.Abs(p.Y - d.VMin), Math.Abs(p.Y - d.VMax)) > 1e-9 * (d.VMax - d.VMin))
                throw new Unresolved("incidence");
            var path = new List<Func<double, Point3D>>();
            var here = uses;
            while (here.Any(x => !seen.Contains(x.Edge)))
            {
                var (i, back) = here.First(x => !seen.Contains(x.Edge));
                seen.Add(i);
                var f = arcs[i].At;
                path.Add(back ? t => f(1 - t) : f);
                here = nodes[back ? ends[i].A : ends[i].B].Uses;
            }
            if (path.Count > 0) yield return path;
        }
    }
}
