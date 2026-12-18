using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using static Aetheris.Kernel.Firmament.Materializer.RuledBoundaryLoft;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundaryOvalPrism(Point3D Base, double X, double Y, double Height);

internal static partial class BoundaryComposePlanner
{
    // Evaluate the normal cone of each rim. Each generator contributes a circular arc
    // between the wall normal and the cap normal, even when the cap is oblique.
    internal static KernelResult<BoundaryComposePlan> PlanOvalOffset(string name, string guide, BoundaryOvalPrism stock,
        BoundaryPlane? clip, double distance)
    {
        var z = new Vector3D(0, 0, 1);
        var normal = clip?.Normal.ToVector() ?? z;
        var a = double.Max(stock.X, stock.Y);
        var b = double.Min(stock.X, stock.Y);
        var x = stock.X >= stock.Y ? new Vector3D(1, 0, 0) : new Vector3D(0, 1, 0);
        var y = z.Cross(x);
        var bottom = stock.Base;
        var height = stock.Height;
        if (clip is { } plane)
        {
            if (distance < 0 || normal.Z <= 1e-6)
                return Fail("offset-cap", "An oblique end needs positive growth and an upward cap normal.");
            height = (plane.Origin - bottom).Dot(normal) / normal.Z;
            var rise = a * double.Hypot(normal.X, normal.Y) / normal.Z;
            if (height - rise <= LinearTolerance || height + rise > stock.Height + LinearTolerance)
                return Fail("offset-cap", "The plane must cut the whole cylinder above its base and within its span.");
        }
        if (!double.IsFinite(a + b + height + distance) || double.Min(b + distance, height + 2 * distance) <= LinearTolerance
            || b <= LinearTolerance || height <= LinearTolerance)
            return Fail("offset-collapse", "The moved caps and side must leave a positive span and width.");

        // Past the least radius of curvature the inward parallel crosses the major
        // axis twice on each end. Stop at that crossing, before the normal folds.
        var cut = 0d;
        if (distance < 0 && -distance >= b * b / a)
        {
            var speed = -distance * a / b;
            cut = double.Asin(double.Sqrt((speed - b) * (speed + b) / ((a - b) * (a + b))));
            if (!(cut > 0 && cut < double.Pi / 2))
                return Fail("offset-cusp", "The inward parallel is singular at the end of the major axis.");
        }
        var ends = new[] { cut, double.Pi / 2, double.Pi - cut, double.Pi + cut, 3 * double.Pi / 2, double.Tau - cut };
        var faces = new List<BoundaryComposeFace>();
        var baseLoop = new List<BoundaryUse>();
        var lidLoop = new List<BoundaryUse>();
        var first = new BoundaryEdge?[3];
        var last = new BoundaryEdge?[3];
        var cap = bottom + z * height;
        var grow = distance > 0;
        for (var i = 0; i < 4; i++)
        {
            var index = i < 2 ? i : i + 1;
            var start = ends[index];
            var sweep = ends[index + 1] - start;

            (Point3D P, Point3D Q, Vector3D Side) Rail(double u)
            {
                var angle = u == 1 ? ends[index + 1] : start + sweep * u;
                var (sin, cos) = angle == double.Tau ? (0d, 1d) : double.SinCos(angle);
                var radial = x * (a * cos) + y * (b * sin);
                var side = (x * (b * cos) + y * (a * sin)) * (1 / double.Hypot(b * cos, a * sin));
                return (bottom + radial, cap + radial - z * (normal.Dot(radial) / normal.Z), side);
            }
            Point3D At(double u, double v, bool upper)
            {
                var (p, q, side) = Rail(u);
                if (!grow)
                {
                    // Both trimmed branches must share the very same vertex on the
                    // major axis. Its signed coordinate follows from speed = -d*a/b.
                    if (cut > 0 && (u == 0 && i % 2 == 0 || u == 1 && i % 2 == 1))
                    {
                        var reach = double.Sqrt((a - b) * (a + b) * (1 - distance * distance / (b * b)));
                        return (upper ? cap : bottom) + x * (i is 0 or 3 ? reach : -reach) + z * (upper ? distance : -distance);
                    }
                    return (upper ? q : p) + (side + z * (upper ? 1 : -1)) * distance;
                }
                var from = upper ? side : -z;
                var to = upper ? normal : side;
                var angle = double.Acos(double.Clamp(from.Dot(to), -1, 1));
                var direction = (from * double.Sin((1 - v) * angle) + to * double.Sin(v * angle)) * (1 / double.Sin(angle));
                return (upper ? q : p) + direction * distance;
            }

            var low = FitParallel((u, v) => At(u, v, false), grow);
            var high = FitParallel((u, v) => At(u, v, true), grow);
            if (low is null || high is null) return Fail("offset-fit", "The parallel rim exceeded the polynomial patch budget.");
            BoundaryEdge Edge(BSplineSurfaceWithKnots patch, int column) => SplineEdge(null,
                patch.ControlPoints.Select(row => row[column]).ToArray(), patch.KnotValuesU.ToArray(), patch.KnotMultiplicitiesU.ToArray(), 5);
            var lower = Edge(low, 0);
            var upper = Edge(high, high.ControlPoints[0].Count - 1);
            baseLoop.Add(lower.Backward);
            lidLoop.Add(upper.Forward);
            var wallStart = grow ? Edge(low, low.ControlPoints[0].Count - 1) : lower;
            var wallEnd = grow ? Edge(high, 0) : upper;

            (BoundaryEdge Left, BoundaryEdge Right) Seams(int band, Func<bool, BoundaryEdge> make)
            {
                var left = last[band] ??= first[band] = make(false);
                var right = i == 3 ? first[band]! : make(true);
                last[band] = right;
                return (left, right);
            }
            void Rim(int band, string role, BSplineSurfaceWithKnots patch, BoundaryEdge lo, BoundaryEdge hi)
            {
                var (left, right) = Seams(band, end => SplineEdge(null, patch.ControlPoints[end ? ^1 : 0].ToArray(),
                    patch.KnotValuesV.ToArray(), patch.KnotMultiplicitiesV.ToArray(), 5));
                faces.Add(RectangularPatch($"{role}.{i}", guide, SurfaceGeometry.FromBSplineSurfaceWithKnots(patch),
                    lo, hi, left, right));
            }
            if (grow)
            {
                Rim(0, "Heel", low, lower, wallStart);
                Rim(2, "Crown", high, wallEnd, upper);
            }
            var (startEdge, endEdge) = Seams(1, end => end ? Line(wallStart.End, wallEnd.End) : Line(wallStart.Start, wallEnd.Start));
            faces.Add(Strip($"Wall.{i}", guide, wallStart, wallEnd, startEdge, endEdge));
        }
        baseLoop.Reverse();
        faces.Add(new("Base", guide, SurfaceGeometry.FromPlane(new(bottom - z * distance, Direction3D.Create(-z), Direction3D.Create(x))), [], baseLoop));
        var tangent = x - normal * normal.Dot(x);
        faces.Add(new("Lid", guide, SurfaceGeometry.FromPlane(new(cap + normal * distance, Direction3D.Create(normal), Direction3D.Create(tangent))), [], lidLoop));
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));
    }

    private static BSplineSurfaceWithKnots? FitParallel(Func<double, double, Point3D> at, bool round)
    {
        // Quintic Hermite spans interpolate the same boundary data as the coil
        // patches. Check off-knot residuals on the actual surface before admission.
        static double[] Knots(int spans) => Enumerable.Range(0, spans + 1).Select(i => (double)i / spans).ToArray();
        static BSpline3Curve Fit(double[] knots, Func<double, Point3D> f) => FitQuinticBoundary(knots, t =>
        {
            const double h = 0.0002;
            var p = f(t);
            var a = f(t - h) - p;
            var b = f(t + h) - p;
            var c = f(t - 2 * h) - p;
            var d = f(t + 2 * h) - p;
            return (p, ((b - a) * 8 - (d - c)) * (1 / (12 * h)), ((b + a) * 16 - (d + c)) * (1 / (12 * h * h)));
        });
        for (var n = 8; n <= 128; n *= 2)
        {
            var us = Knots(n);
            var vs = Knots(round ? int.Min(n, 16) : 1);
            var samples = new Dictionary<double, BSpline3Curve>();
            BSpline3Curve Section(double u)
            {
                if (!samples.TryGetValue(u, out var curve)) samples[u] = curve = Fit(vs, v => at(u, v));
                return curve;
            }
            var section = Section(0);
            var columns = Enumerable.Range(0, section.ControlPoints.Count).Select(j => Fit(us, u => Section(u).ControlPoints[j])).ToArray();
            var net = Enumerable.Range(0, columns[0].ControlPoints.Count).Select(k => columns.Select(col => col.ControlPoints[k]).ToArray()).ToArray();
            var patch = new BSplineSurfaceWithKnots(5, 5, net, "UNSPECIFIED", false, false, false,
                columns[0].KnotMultiplicities, section.KnotMultiplicities, us, vs, "UNSPECIFIED");
            if (Enumerable.Range(0, n * 3).All(i => Enumerable.Range(0, vs.Length * 2 - 1).All(j =>
            {
                var u = (i + 0.5) / (n * 3);
                var v = j * 0.5 / (vs.Length - 1);
                return (patch.Evaluate(u, v) - at(u, v)).Length <= 1e-7;
            }))) return patch;
        }
        return null;
    }
}
