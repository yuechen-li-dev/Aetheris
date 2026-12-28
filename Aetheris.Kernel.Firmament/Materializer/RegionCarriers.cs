using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

internal enum CarrierKind { Plane, Cylinder, Cone, Sphere, Torus }

/// <summary>
/// An unbounded surface with its signed distance, positive on the side of its normal. The distance never grows faster than the way
/// travelled, and that is what makes the root search along a curve complete.
/// </summary>
/// <param name="Origin">A point of the plane or the axis, the apex, or the centre.</param>
/// <param name="Axis">The normal of a plane, or the way in which a cone opens. A sphere has none.</param>
/// <param name="R">Radius, or the major radius of a torus.</param>
/// <param name="S">Minor radius of a torus, or the half angle of a cone.</param>
internal sealed record Carrier(CarrierKind Kind, Point3D Origin, Vector3D Axis, double R, double S, string Name)
{
    internal double Size => Kind switch { CarrierKind.Plane => double.PositiveInfinity, CarrierKind.Torus => S, CarrierKind.Cone => double.PositiveInfinity, _ => R };

    private (double Rho, double H, Vector3D Radial) Polar(Point3D p)
    {
        var v = p - Origin; var h = v.Dot(Axis); var radial = v - Axis * h; return (radial.Length, h, radial);
    }

    internal double Value(Point3D p)
    {
        if (Kind == CarrierKind.Plane) return (p - Origin).Dot(Axis);
        if (Kind == CarrierKind.Sphere) return (p - Origin).Length - R;
        var (rho, h, _) = Polar(p);
        return Kind switch
        {
            CarrierKind.Cylinder => rho - R,
            CarrierKind.Cone => rho * double.Cos(S) - h * double.Sin(S),
            _ => double.Sqrt((rho - R) * (rho - R) + h * h) - S,
        };
    }

    internal Vector3D Normal(Point3D p)
    {
        if (Kind == CarrierKind.Plane) return Axis;
        if (Kind == CarrierKind.Sphere) return Unit(p - Origin);
        var (rho, h, radial) = Polar(p); var outward = rho > 1e-11 ? radial * (1 / rho) : Unit(Across(Axis));
        return Kind switch
        {
            CarrierKind.Cylinder => outward,
            CarrierKind.Cone => outward * double.Cos(S) - Axis * double.Sin(S),
            _ => Unit(outward * (rho - R) + Axis * h),
        };
    }

    internal Point3D Project(Point3D p) { for (var i = 0; i < 6; i++) { var f = Value(p); if (double.Abs(f) < 1e-15) break; p -= Normal(p) * f; } return p; }

    /// <summary>1 for the same surface with the same side out, -1 for a plane that looks the other way, and 0 for another surface.</summary>
    internal int Same(Carrier other)
    {
        const double near = 1e-9, turn = 1e-11;
        if (Kind != other.Kind) return 0;
        var along = Axis.Dot(other.Axis); var apart = other.Origin - Origin;
        switch (Kind)
        {
            case CarrierKind.Plane: return Axis.Cross(other.Axis).Length < turn && double.Abs(apart.Dot(Axis)) < near ? double.Sign(along) : 0;
            case CarrierKind.Sphere: return apart.Length < near && double.Abs(R - other.R) < near ? 1 : 0;
            case CarrierKind.Cylinder: return Axis.Cross(other.Axis).Length < turn && (apart - Axis * apart.Dot(Axis)).Length < near && double.Abs(R - other.R) < near ? 1 : 0;
            case CarrierKind.Cone: return along > 0 && Axis.Cross(other.Axis).Length < turn && apart.Length < near && double.Abs(S - other.S) < turn ? 1 : 0;
            default: return Axis.Cross(other.Axis).Length < turn && apart.Length < near && double.Abs(R - other.R) < near && double.Abs(S - other.S) < near ? 1 : 0;
        }
    }

    /// <param name="reference">Where the angle about the axis is zero, away from any seam.</param>
    /// <param name="near">A cone whose apex is far from here is placed at the station of this point instead.</param>
    internal SurfaceGeometry Geometry(Vector3D axis, Vector3D reference, Point3D near, double reach)
    {
        var a = Direction3D.Create(axis); var x = Direction3D.Create(reference);
        return Kind switch
        {
            CarrierKind.Plane => SurfaceGeometry.FromPlane(new PlaneSurface(Origin, a, x)),
            CarrierKind.Cylinder => SurfaceGeometry.FromCylinder(new CylinderSurface(Origin, a, R, x)),
            CarrierKind.Cone when (near - Origin).Dot(Axis) is var h && h > 10 * reach => SurfaceGeometry.FromCone(new ConeSurface(Origin + Axis * h, a, h * double.Tan(S), S, x)),
            CarrierKind.Cone => SurfaceGeometry.FromCone(new ConeSurface(Origin, a, S, x)),
            CarrierKind.Sphere => SurfaceGeometry.FromSphere(new SphereSurface(Origin, a, R, x)),
            _ => SurfaceGeometry.FromTorus(new TorusSurface(Origin, a, R, S, x)),
        };
    }

    internal static Vector3D Unit(Vector3D v) => v.Length is > 1e-14 and var length ? v * (1 / length) : new(0, 0, 1);
    internal static Vector3D Across(Vector3D a) { var x = double.Abs(a.X) > 0.8 ? new Vector3D(0, 1, 0) : new Vector3D(1, 0, 0); return Unit(x - a * x.Dot(a)); }
}

/// <summary>A curve where two carriers meet.</summary>
internal sealed record RegionCurve(CurveGeometry Geometry, double From, double To, bool Closed, double Speed, Func<double, Point3D> At, Func<double, Vector3D> Tangent)
{
    /// <summary>A closed spline, whose start cannot lie inside an edge.</summary>
    internal bool Fixed { get; init; }
    /// <summary>Where it meets another curve of the same two carriers, or ends.</summary>
    internal IReadOnlyList<double> Stops { get; init; } = [];

    internal static RegionCurve Line(Point3D origin, Vector3D direction, double from, double to)
    {
        var line = new Line3Curve(origin, Direction3D.Create(direction)); var d = line.Direction.ToVector();
        return new(CurveGeometry.FromLine(line), from, to, false, 1, line.Evaluate, _ => d);
    }

    internal static RegionCurve Circle(Point3D centre, Vector3D normal, double radius)
    {
        var circle = new Circle3Curve(centre, Direction3D.Create(normal), radius, Direction3D.Create(Carrier.Across(normal)));
        return new(CurveGeometry.FromCircle(circle), 0, double.Tau, true, radius, circle.Evaluate, circle.Tangent);
    }

    internal static RegionCurve Ellipse(Point3D centre, Vector3D normal, double major, double minor, Vector3D along)
    {
        if (major - minor < 1e-10) return Circle(centre, normal, major);
        var ellipse = new Ellipse3Curve(centre, Direction3D.Create(normal), major, minor, Direction3D.Create(along)); var (x, y) = (ellipse.XAxis.ToVector() * major, ellipse.YAxis.ToVector() * minor);
        return new(CurveGeometry.FromEllipse(ellipse), 0, double.Tau, true, major, ellipse.Evaluate, t => y * double.Cos(t) - x * double.Sin(t));
    }
}

/// <summary>Where two carriers meet: in closed form when they have one, and otherwise followed step by step and fitted.</summary>
internal static class CarrierIntersection
{
    private const double Near = 1e-9;
    /// <summary>What a fitted curve may be off the true one, in millimetres. Where the two are nearly tangent they must be met more closely for that.</summary>
    private const double Fit = 2e-8;

    internal sealed class Unresolved(string message) : Exception(message);

    /// <param name="centre">Of a ball that holds the whole region.</param>
    internal static List<RegionCurve> Curves(Carrier a, Carrier b, Point3D centre, double reach, List<Point3D>? contacts = null)
    {
        if (a.Kind > b.Kind) (a, b) = (b, a);
        if (SharedAxis(a, b) is { } axis) return Coaxial(a, b, axis.Origin, axis.Direction);
        if (Tubes(a, b) is { } shared) return [shared];
        if (Crossing(a, b) is { } crossed) return crossed;
        var curves = new List<RegionCurve>();
        void Line(Point3D p, Vector3D d) { d = Carrier.Unit(d); var t = (centre - p).Dot(d); if ((p + d * t - centre).Length < reach) curves.Add(RegionCurve.Line(p + d * t, d, -reach, reach)); }
        switch (a.Kind, b.Kind)
        {
            case (CarrierKind.Plane, CarrierKind.Plane):
            {
                var d = a.Axis.Cross(b.Axis); if (d.Length < 1e-11) return curves;
                var c = a.Axis.Dot(b.Axis); var (p, q) = (a.Value(centre), b.Value(centre)); var k = 1 - c * c;
                Line(centre - a.Axis * ((p - q * c) / k) - b.Axis * ((q - p * c) / k), d); return curves;
            }
            case (CarrierKind.Plane, CarrierKind.Cylinder):
            {
                var c = a.Axis.Dot(b.Axis);
                if (double.Abs(c) < 1e-11)
                {
                    var off = a.Value(b.Origin); if (double.Abs(off) > b.R + Near) return curves;
                    var half = double.Sqrt(double.Max(0, b.R * b.R - off * off)); var side = b.Axis.Cross(a.Axis);
                    foreach (var s in off * off > (b.R - Near) * (b.R - Near) ? [0d] : new[] { -half, half }) Line(b.Origin - a.Axis * (s == 0 ? double.Sign(off) * b.R : off) + side * s, b.Axis);
                    return curves;
                }
                curves.Add(OnCylinder(b, b.Origin - b.Axis * (a.Value(b.Origin) / c), a.Axis)); return curves;
            }
            case (CarrierKind.Plane, CarrierKind.Cone) when PlaneCone(a, b, centre, reach) is { } conic: return conic;
            case (CarrierKind.Plane, CarrierKind.Torus) when double.Abs(a.Axis.Dot(b.Axis)) < 1e-11 && double.Abs(a.Value(b.Origin)) < Near:
            {
                var side = b.Axis.Cross(a.Axis); return [RegionCurve.Circle(b.Origin + side * b.R, a.Axis, b.S), RegionCurve.Circle(b.Origin - side * b.R, a.Axis, b.S)];
            }
            case (CarrierKind.Cylinder, CarrierKind.Cylinder):
            {
                var cross = a.Axis.Cross(b.Axis); var between = b.Origin - a.Origin;
                if (cross.Length < 1e-11)
                {
                    var flat = between - a.Axis * between.Dot(a.Axis); var d = flat.Length;
                    if (d > a.R + b.R + Near || d < double.Abs(a.R - b.R) - Near || d < Near) return curves;
                    var u = flat / d; var along = (d * d + a.R * a.R - b.R * b.R) / (2 * d); var touches = d > a.R + b.R - Near || d < double.Abs(a.R - b.R) + Near;
                    var half = double.Sqrt(double.Max(0, a.R * a.R - along * along)); var side = a.Axis.Cross(u);
                    foreach (var s in touches ? [0d] : new[] { -half, half }) Line(a.Origin + u * (touches ? double.Sign(along) * a.R : along) + side * s, a.Axis);
                    return curves;
                }
                if (double.Abs(a.R - b.R) < Near && double.Abs(between.Dot(Carrier.Unit(cross))) < Near)
                {
                    // Two of one size whose axes meet: a pair of ellipses in the planes halfway between the axes.
                    var t = between.Cross(b.Axis).Dot(cross) / cross.Dot(cross); var meet = a.Origin + a.Axis * t;
                    return [OnCylinder(a, meet, Carrier.Unit(a.Axis - b.Axis)) with { Stops = [double.Pi / 2, double.Pi * 1.5] }, OnCylinder(a, meet, Carrier.Unit(a.Axis + b.Axis)) with { Stops = [double.Pi / 2, double.Pi * 1.5] }];
                }
                break;
            }
        }
        return Trace(a, b, centre, reach, contacts);
    }

    /// <summary>
    /// Two tubes of one size, one of which goes on where the other ends, as a round does from a side to a corner. They touch along the
    /// circle between them. Further on they part, and where they still cross there, one of them is no boundary.
    /// </summary>
    private static RegionCurve? Tubes(Carrier a, Carrier b)
    {
        if (b.Kind != CarrierKind.Torus) return a.Kind == CarrierKind.Torus ? Tubes(b, a) : null;
        var v = a.Origin - b.Origin; var h = v.Dot(b.Axis); const double near = 1e-8;
        switch (a.Kind)
        {
            case CarrierKind.Cylinder:
                if (double.Abs(a.R - b.S) > near || double.Abs(a.Axis.Dot(b.Axis)) > 1e-10 || double.Abs(h) > near) return null;
                var foot = v - a.Axis * v.Dot(a.Axis); return double.Abs(foot.Length - b.R) < near ? RegionCurve.Circle(b.Origin + foot, a.Axis, b.S) : null;
            case CarrierKind.Sphere:
                return double.Abs(a.R - b.S) < near && double.Abs(h) < near && double.Abs(v.Length - b.R) < near ? RegionCurve.Circle(a.Origin, Carrier.Unit(b.Axis.Cross(v)), b.S) : null;
            case CarrierKind.Torus:
                if (double.Abs(a.S - b.S) > near || a.Axis.Cross(b.Axis).Length > 1e-10 || double.Abs(h) > near) return null;
                var d = v.Length; if (d < near || double.Abs(d - a.R - b.R) > near && double.Abs(d - double.Abs(a.R - b.R)) > near) return null;
                var to = v * (1 / d); return RegionCurve.Circle(b.Origin + to * (d > double.Max(a.R, b.R) + near || b.R > a.R ? b.R : -b.R), Carrier.Unit(b.Axis.Cross(to)), b.S);
            default: return null;
        }
    }

    /// <summary>
    /// Two tubes of one size whose middle lines cross in one plane, as two rounds on one face do. They touch above and below the crossing,
    /// where four branches meet and none can be followed. But every point of a branch is as far from the one middle line as from the
    /// other, so the branch is known: at the height r·sin t it is r·cos t off both of them. Null where the lines do not cross plainly.
    /// </summary>
    private static List<RegionCurve>? Crossing(Carrier a, Carrier b)
    {
        if (b.Kind != CarrierKind.Torus || a.Kind is not (CarrierKind.Cylinder or CarrierKind.Torus)) return null;
        const double near = 1e-8; var n = b.Axis; var line = a.Kind == CarrierKind.Cylinder; var r = b.S; var v = a.Origin - b.Origin;
        if (double.Abs((line ? a.R : a.S) - r) > near || double.Abs(v.Dot(n)) > near || (line ? double.Abs(a.Axis.Dot(n)) : a.Axis.Cross(n).Length) > 1e-10) return null;
        // The other middle line seen from the middle of the torus: x towards it, y across.
        var apart = line ? v - a.Axis * v.Dot(a.Axis) : v; var off = apart.Length; var x = off > near ? apart * (1 / off) : line ? a.Axis.Cross(n) : default; if (x.Length < 0.5) return null; var y = n.Cross(x);
        double Height2(double s, int same, out double u)
        {
            var out2 = b.R + s; if (line) { u = off + same * s; return out2 * out2 - u * u; }
            var out1 = a.R + same * s; u = (off * off + out2 * out2 - out1 * out1) / (2 * off); return out2 * out2 - u * u;
        }
        foreach (var same in new[] { 1, -1 }) for (var i = 0; i <= 64; i++) if (Height2(r * (i / 32d - 1), same, out _) < 0.04 * r * r) return null;
        if (b.R < r || !line && a.R < r) return null;
        var curves = new List<RegionCurve>();
        foreach (var same in new[] { 1, -1 }) foreach (var side in new[] { 1, -1 })
            {
                Point3D At(double t) { var (sine, cosine) = double.SinCos(t); var h = double.Sqrt(Height2(r * cosine, same, out var u)); return b.Origin + x * u + y * (side * h) + n * (r * sine); }
                // As many points as the spline between them needs to stay on both tubes.
                var count = 32; List<(Point3D P, Vector3D T)> way;
                do { count *= 2; way = Enumerable.Range(0, count + 1).Select(i => i % count * double.Tau / count).Select(t => (At(t), Carrier.Unit(At(t + 1e-5) - At(t - 1e-5)))).ToList(); }
                while (count < 1024 && Enumerable.Range(0, count).Any(i => Hermite(way[i], way[i + 1], 0.5, out _) is var m && double.Max(double.Abs(a.Value(m)), double.Abs(b.Value(m))) > Fit));
                var curve = Spline(way, true); var knots = new double[count + 1]; for (var i = 1; i <= count; i++) knots[i] = knots[i - 1] + (way[i].P - way[i - 1].P).Length;
                curves.Add(curve with { Stops = [0, knots[count / 4], knots[count / 2], knots[3 * count / 4]] });
            }
        return curves;
    }

    private static RegionCurve OnCylinder(Carrier cylinder, Point3D centre, Vector3D normal)
    {
        var c = double.Abs(normal.Dot(cylinder.Axis)); var along = cylinder.Axis - normal * cylinder.Axis.Dot(normal);
        return along.Length < 1e-11 ? RegionCurve.Circle(centre, normal, cylinder.R) : RegionCurve.Ellipse(centre, normal, cylinder.R / c, cylinder.R, Carrier.Unit(along));
    }

    /// <summary>Null for an open conic, which is followed.</summary>
    private static List<RegionCurve>? PlaneCone(Carrier plane, Carrier cone, Point3D centre, double reach)
    {
        var n = plane.Axis; var c = n.Dot(cone.Axis); var flat = n - cone.Axis * c; var s = flat.Length; var x = flat / s; var off = -plane.Value(cone.Origin); var (sin, cos) = double.SinCos(cone.S);
        if (double.Abs(off) < Near)
        {
            // Through the apex: the generators whose direction lies in the plane.
            var turn = -c * cos / (s * sin); if (double.Abs(turn) > 1 + 1e-12) return [];
            var y = cone.Axis.Cross(x); var side = double.Sqrt(double.Max(0, 1 - turn * turn)); var lines = new List<RegionCurve>();
            foreach (var k in side < 1e-9 ? [0d] : new[] { -side, side }) lines.Add(RegionCurve.Line(cone.Origin, cone.Axis * cos + (x * turn + y * k) * sin, 0, (centre - cone.Origin).Length + reach) with { Stops = [0] });
            return lines;
        }
        double Along(double sign) => off / (c * cos + sign * s * sin);
        var (p, q) = (Along(1), Along(-1));
        if (double.Abs(c * cos) <= s * sin + 1e-9) return null;
        if (!(p > 0 && q > 0)) return [];
        var (a, b) = (cone.Origin + (cone.Axis * cos + x * sin) * p, cone.Origin + (cone.Axis * cos - x * sin) * q); var mid = a + (b - a) * 0.5; var v = mid - cone.Origin; var h = v.Dot(cone.Axis);
        var minor = double.Sqrt(double.Max(0, h * h * sin * sin / (cos * cos) - (v - cone.Axis * h).Dot(v - cone.Axis * h)));
        return [RegionCurve.Ellipse(mid, n, (a - b).Length / 2, minor, Carrier.Unit(a - b))];
    }

    private static (Point3D Origin, Vector3D Direction)? SharedAxis(Carrier a, Carrier b)
    {
        if (a.Kind == CarrierKind.Plane && b.Kind == CarrierKind.Plane) return null;
        if (a.Kind == CarrierKind.Sphere && b.Kind == CarrierKind.Sphere) return (b.Origin - a.Origin) is var d && d.Length > Near ? (a.Origin, Carrier.Unit(d)) : (a.Origin, new(0, 0, 1));
        if (a.Kind == CarrierKind.Plane) return b.Kind == CarrierKind.Sphere ? (b.Origin, a.Axis) : a.Axis.Cross(b.Axis).Length < 1e-11 ? (b.Origin, b.Axis) : null;
        var (round, other) = a.Kind == CarrierKind.Sphere ? (b, a) : (a, b); var v = other.Origin - round.Origin;
        return (v - round.Axis * v.Dot(round.Axis)).Length < Near && (other.Kind == CarrierKind.Sphere || round.Axis.Cross(other.Axis).Length < 1e-11) ? (round.Origin, round.Axis) : null;
    }

    /// <summary>In the half plane of one meridian every carrier is a line or a circle.</summary>
    private static List<RegionCurve> Coaxial(Carrier a, Carrier b, Point3D origin, Vector3D axis)
    {
        var points = new List<(double Rho, double H)>(); var (p, q) = (Of(a), Of(b)); if (p.Circle && !q.Circle) (p, q) = (q, p);
        double Height(Carrier c) => (c.Origin - origin).Dot(axis);
        (bool Circle, double X, double Y, double C) Of(Carrier c) => c.Kind switch
        {
            // A line as x·rho + y·h = c, or a circle about (x, y).
            CarrierKind.Plane => (false, 0, 1, Height(c)),
            CarrierKind.Cylinder => (false, 1, 0, c.R),
            CarrierKind.Cone => (false, double.Cos(c.S), -double.Sin(c.S) * double.Sign(c.Axis.Dot(axis)), -double.Sin(c.S) * double.Sign(c.Axis.Dot(axis)) * Height(c)),
            CarrierKind.Sphere => (true, 0, Height(c), c.R),
            _ => (true, c.R, Height(c), c.S),
        };
        if (!q.Circle)
        {
            var det = p.X * q.Y - p.Y * q.X; if (double.Abs(det) > 1e-11) points.Add(((p.C * q.Y - q.C * p.Y) / det, (p.X * q.C - q.X * p.C) / det));
        }
        else
        {
            var (nx, ny, c) = (p.X, p.Y, p.C); var limit = q.C;
            if (p.Circle)
            {
                // The two circles share the chord on this line.
                var (dx, dy) = (q.X - p.X, q.Y - p.Y); var d = double.Sqrt(dx * dx + dy * dy); if (d < Near || d > p.C + q.C + Near || d < double.Abs(p.C - q.C) - Near) return [];
                (nx, ny) = (dx / d, dy / d); c = nx * p.X + ny * p.Y + (d * d + p.C * p.C - q.C * q.C) / (2 * d);
            }
            var off = c - nx * q.X - ny * q.Y; if (double.Abs(off) > limit + Near) return [];
            var half = double.Abs(off) > limit - Near ? 0 : double.Sqrt((limit - off) * (limit + off)); if (half == 0) off = double.Sign(off) * limit;
            foreach (var s in half == 0 ? [0d] : new[] { -half, half }) points.Add((q.X + nx * off - ny * s, q.Y + ny * off + nx * s));
        }
        return points.Where(x => x.Rho > 1e-7).DistinctBy(x => (double.Round(x.Rho, 8), double.Round(x.H, 8))).Select(x => (At: origin + axis * x.H, x.Rho))
            // Only the half of a cone where it opens.
            .Where(x => new[] { a, b }.All(c => double.Abs(c.Value(x.At + Carrier.Across(axis) * x.Rho)) < 1e-6)).Select(x => RegionCurve.Circle(x.At, axis, x.Rho)).ToList();
    }

    /// <summary>
    /// Follows every branch. Cells of the first surface that the second cannot reach are dropped until the rest are small, so that no
    /// branch is missed, and each remaining cell starts a branch unless a found one runs through it.
    /// </summary>
    private static List<RegionCurve> Trace(Carrier a, Carrier b, Point3D centre, double reach, List<Point3D>? contacts)
    {
        var (seeds, fine) = Cells(ref a, ref b, centre, reach);
        var found = new List<(List<(Point3D P, Vector3D T)> Way, bool Closed)>(); var grid = new Dictionary<(int, int, int), List<Point3D>>(); var span = fine * 4;
        (int, int, int) Key(Point3D p) => ((int)double.Floor(p.X / span), (int)double.Floor(p.Y / span), (int)double.Floor(p.Z / span));
        // Where the two only touch, or branches cross each other, no branch can be followed through. Branches end there.
        var crossings = new List<Touch>();
        foreach (var (cone, other) in new[] { (a, b), (b, a) }) if (cone.Kind == CarrierKind.Cone && double.Abs(other.Value(cone.Origin)) < Near) crossings.Add(Apex(cone, other));
        foreach (var (seed, cell) in seeds)
            if (a.Normal(seed).Cross(b.Normal(seed)).Length < 0.5 && !crossings.Any(c => (c.At - seed).Length < 3 * cell) && Touching(a, b, seed) is { } touch && (touch.At - seed).Length < 3 * cell && !crossings.Any(c => (c.At - touch.At).Length < 1e-5)) crossings.Add(touch);
        contacts?.AddRange(crossings.Where(c => c.Ways.Count == 0).Select(c => c.At));
        foreach (var (seed, cell) in seeds)
        {
            if (crossings.Any(c => (c.At - seed).Length < fine * (c.Ways.Count == 0 ? 2.5 : 1))) continue;
            if (Settle(a, b, seed) is not { } start || (start - seed).Length > 3 * cell || (start - centre).Length > reach || crossings.Any(c => (c.At - start).Length < fine * (c.Ways.Count == 0 ? 0.5 : 0.05))) continue;
            var (i, j, k) = Key(start); var known = false;
            for (var n = 0; n < 27 && !known; n++) known = grid.TryGetValue((i + n % 3 - 1, j + n / 3 % 3 - 1, k + n / 9 - 1), out var near) && near.Any(p => (p - start).Length < fine);
            if (known) continue;
            var way = Follow(a, b, start, 1, centre, reach, crossings, out var closed);
            if (!closed) { var back = Follow(a, b, start, -1, centre, reach, crossings, out _); back.Reverse(); way = [.. back.SkipLast(1).Select(s => (s.P, s.T * -1)), .. way]; }
            found.Add((way, closed)); if (found.Count > 64) throw new Unresolved("they meet in too many places");
            // Points along the way, closer together than a cell.
            for (var s = 1; s < way.Count; s++)
            {
                var d = way[s].P - way[s - 1].P; var steps = (int)double.Ceiling(d.Length / (fine / 3));
                for (var t = 0; t <= steps; t++) { var p = Hermite(way[s - 1], way[s], (double)t / steps, out _); var key = Key(p); if (!grid.TryGetValue(key, out var list)) grid[key] = list = []; list.Add(p); }
            }
        }
        return found.Select(f => Spline(f.Way, f.Closed)).ToList();
    }

    /// <summary>Points on or close to every place where the two meet, however they do.</summary>
    internal static IEnumerable<Point3D> Places(Carrier a, Carrier b, Point3D centre, double reach) => Cells(ref a, ref b, centre, reach).Seeds.Select(s => Settle(a, b, s.At)).OfType<Point3D>();

    private static (List<(Point3D At, double Cell)> Seeds, double Fine) Cells(ref Carrier a, ref Carrier b, Point3D centre, double reach)
    {
        // The surface with the simplest chart carries the cells. A torus is only tried when there is nothing else.
        if (a.Kind == CarrierKind.Plane) (a, b) = (b, a); var (c, d) = (a, b);
        var x = Carrier.Across(c.Kind == CarrierKind.Sphere ? new(0, 0, 1) : c.Axis); var z = c.Kind == CarrierKind.Sphere ? new Vector3D(0, 0, 1) : c.Axis; var y = z.Cross(x); var mid = (centre - c.Origin).Dot(z);
        var (low, high) = c.Kind switch { CarrierKind.Sphere => (-double.Pi / 2, double.Pi / 2), CarrierKind.Torus => (0, double.Tau), CarrierKind.Cone => (double.Max(0, mid - reach), mid + reach), _ => (mid - reach, mid + reach) };
        if (high <= low) return ([], 1);
        Point3D Chart(double u, double v)
        {
            var out1 = x * double.Cos(u) + y * double.Sin(u);
            return c.Kind switch
            {
                CarrierKind.Sphere => c.Origin + (out1 * double.Cos(v) + z * double.Sin(v)) * c.R,
                CarrierKind.Torus => c.Origin + out1 * (c.R + c.S * double.Cos(v)) + z * (c.S * double.Sin(v)),
                CarrierKind.Cone => c.Origin + out1 * (v * double.Tan(c.S)) + z * v,
                _ => c.Origin + out1 * c.R + z * v,
            };
        }
        double Radius(double v, double dv) => c.Kind switch { CarrierKind.Torus => c.R + c.S, CarrierKind.Cone => (v + dv) * double.Tan(c.S), _ => c.R };
        double Up(double dv) => c.Kind switch { CarrierKind.Sphere => c.R * dv, CarrierKind.Torus => c.S * dv, CarrierKind.Cone => dv / double.Cos(c.S), _ => dv };
        var fine = double.Min(reach, double.Min(c.Size, d.Size)) / 24; var seeds = new List<(Point3D At, double Cell)>(); var cells = new Stack<(double U, double V, double Du, double Dv)>();
        for (var i = 0; i < 8; i++) cells.Push((double.Pi / 8 + i * double.Pi / 4, (low + high) / 2, double.Pi / 8, (high - low) / 2));
        while (cells.Count > 0)
        {
            var (u, v, du, dv) = cells.Pop(); var p = Chart(u, v); var wide = Radius(v, dv) * du; var tall = Up(dv); var size = double.Sqrt(wide * wide + tall * tall);
            if (double.Abs(d.Value(p)) > size || (p - centre).Length > reach + size) continue;
            if (size < fine) { seeds.Add((p, size)); if (seeds.Count > 200000) throw new Unresolved("the two surfaces run along each other"); continue; }
            if (wide > tall) { cells.Push((u - du / 2, v, du / 2, dv)); cells.Push((u + du / 2, v, du / 2, dv)); } else { cells.Push((u, v - dv / 2, du, dv / 2)); cells.Push((u, v + dv / 2, du, dv / 2)); }
        }
        return (seeds, fine);
    }

    /// <param name="Ways">The two lines along which branches go through. None when the surfaces only touch.</param>
    private sealed record Touch(Point3D At, IReadOnlyList<Vector3D> Ways);

    /// <summary>An apex on the other surface. A branch comes to it along each generator that lies in the tangent plane there.</summary>
    private static Touch Apex(Carrier cone, Carrier other)
    {
        var n = other.Normal(cone.Origin); var along = n.Dot(cone.Axis); var across = n - cone.Axis * along; var (sine, cosine) = double.SinCos(cone.S);
        var turn = -along * cosine; var width = across.Length * sine;
        if (double.Abs(double.Abs(turn) - width) < 1e-7) throw new Unresolved("one touches the other along a line at its apex");
        if (double.Abs(turn) > width) return new(cone.Origin, []);
        var e = Carrier.Unit(across); var f = cone.Axis.Cross(e); var c = turn / width; var s = double.Sqrt(1 - c * c);
        return new(cone.Origin, [cone.Axis * cosine + (e * c + f * s) * sine, cone.Axis * cosine + (e * c - f * s) * sine]);
    }

    /// <summary>The nearest point where the two surfaces have one tangent plane.</summary>
    private static Touch? Touching(Carrier a, Carrier b, Point3D p)
    {
        var scale = double.Min(1e3, double.Min(a.Size, b.Size));
        double[] Residual(Point3D q) { var c = a.Normal(q).Cross(b.Normal(q)); return [a.Value(q), b.Value(q), c.X * scale, c.Y * scale, c.Z * scale]; }
        var h = scale * 1e-5; Vector3D[] units = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
        for (var i = 0; i < 40; i++)
        {
            var r = Residual(p); var j = units.Select(u => { var (x, y) = (Residual(p + u * h), Residual(p - u * h)); return x.Zip(y, (s, t) => (s - t) / (2 * h)).ToArray(); }).ToArray();
            double D(double[] u, double[] v) => u.Zip(v, (s, t) => s * t).Sum();
            Vector3D Row(int k) => new(D(j[k], j[0]), D(j[k], j[1]), D(j[k], j[2])); var (m0, m1, m2) = (Row(0), Row(1), Row(2)); var g = new Vector3D(D(j[0], r), D(j[1], r), D(j[2], r));
            var det = m0.Dot(m1.Cross(m2)); if (double.Abs(det) < 1e-12) return null;
            var step = (m1.Cross(m2) * g.X + m2.Cross(m0) * g.Y + m0.Cross(m1) * g.Z) * (1 / det); if (step.Length > scale) return null; p -= step; if (step.Length < 1e-13 * scale) break;
        }
        if (Residual(p).Max(double.Abs) > 1e-8 * double.Max(1, scale)) return null;
        // How the gap between them grows in the tangent plane.
        var n = a.Normal(p); var sign = n.Dot(b.Normal(p)) < 0 ? -1 : 1; var e = Carrier.Across(n); var f = n.Cross(e); var d = scale * 1e-4;
        Vector3D Turn(Vector3D w) => (a.Normal(p + w * d) - a.Normal(p - w * d) - (b.Normal(p + w * d) - b.Normal(p - w * d)) * sign) * (1 / (2 * d));
        var (te, tf) = (Turn(e), Turn(f)); var (q, s, t2) = (te.Dot(e), (te.Dot(f) + tf.Dot(e)) / 2, tf.Dot(f)); var disc = s * s - q * t2; var size = double.Abs(q) + double.Abs(s) + double.Abs(t2);
        if (double.Abs(disc) < 1e-7 * size * size) throw new Unresolved("they touch along a line that has no closed form");
        if (disc < 0) return new(p, []);
        var root = double.Sqrt(disc); var ways = double.Abs(q) > double.Abs(t2) ? new[] { (-s + root) / q, (-s - root) / q }.Select(k => Carrier.Unit(e * k + f)) : new[] { (-s + root) / t2, (-s - root) / t2 }.Select(k => Carrier.Unit(e + f * k));
        return new(p, ways.ToArray());
    }

    private static Point3D? Settle(Carrier a, Carrier b, Point3D p)
    {
        for (var i = 0; i < 30; i++)
        {
            var (f, g) = (a.Value(p), b.Value(p)); if (double.Abs(f) + double.Abs(g) < 1e-13) return p;
            var (m, n) = (a.Normal(p), b.Normal(p)); var c = m.Dot(n); var k = 1 - c * c; if (k < 1e-14) return null;
            var step = m * ((f - g * c) / k) + n * ((g - f * c) / k); p -= step; if (step.Length < 1e-15) break;
        }
        return double.Abs(a.Value(p)) + double.Abs(b.Value(p)) < 1e-10 ? p : null;
    }

    private static Point3D Hermite((Point3D P, Vector3D T) a, (Point3D P, Vector3D T) b, double s, out Vector3D slope)
    {
        var h = (b.P - a.P).Length; var d = b.P - a.P; var (p, q) = (a.T * h, b.T * h); var s2 = s * s;
        slope = (d * (6 * s - 6 * s2) + p * (1 - 4 * s + 3 * s2) + q * (3 * s2 - 2 * s)) / (h == 0 ? 1 : h);
        return a.P + d * (3 * s2 - 2 * s2 * s) + p * (s - 2 * s2 + s2 * s) + q * (s2 * s - s2);
    }

    private static List<(Point3D P, Vector3D T)> Follow(Carrier a, Carrier b, Point3D start, int sign, Point3D centre, double reach, IReadOnlyList<Touch> crossings, out bool closed)
    {
        Vector3D Heading(Point3D p) { var t = a.Normal(p).Cross(b.Normal(p)); return t.Length < 1e-5 ? throw new Unresolved("they touch where they cross") : t * (sign / t.Length); }
        var way = new List<(Point3D P, Vector3D T)> { (start, Heading(start)) }; var step = double.Min(reach, double.Min(a.Size, b.Size)) / 16; var least = step * 1e-5; closed = false;
        while (true)
        {
            var from = way[^1]; var home = start - from.P;
            foreach (var c in crossings)
            {
                var ahead = c.At - from.P; if (c.Ways.Count == 0 || ahead.Length > step * 1.6 || ahead.Dot(from.T) < 0.5 * ahead.Length) continue;
                var line = c.Ways.MaxBy(w => double.Abs(w.Dot(ahead))); var last = (c.At, line * double.Sign(line.Dot(ahead))); if (Good(from, last)) { way.Add(last); return way; }
            }
            // The last step goes home exactly.
            if (way.Count > 3 && home.Length <= step * 1.5 && home.Dot(from.T) > 0 && home.Dot(way[0].T) > 0 && Good(from, way[0])) { way.Add(way[0]); closed = true; return way; }
            if (Settle(a, b, from.P + from.T * step) is { } next && (next - from.P).Length is var gone && gone > step * 0.5 && gone < step * 1.5)
            {
                var to = (P: next, T: Heading(next));
                if (to.T.Dot(from.T) > 0.8 && Good(from, to))
                {
                    way.Add(to); if ((next - centre).Length > reach) return way; if (way.Count > 20000) throw new Unresolved("the curve is too long to follow"); step *= 1.3; continue;
                }
            }
            step *= 0.6; if (step < least) throw new Unresolved("they touch where they cross");
        }
        bool Good((Point3D P, Vector3D T) p, (Point3D P, Vector3D T) q)
        {
            foreach (var s in (ReadOnlySpan<double>)[0.25, 0.5, 0.75]) { var m = Hermite(p, q, s, out _); var fit = double.Max(1e-12, Fit * a.Normal(m).Cross(b.Normal(m)).Length); if (double.Abs(a.Value(m)) > fit || double.Abs(b.Value(m)) > fit) return false; }
            return true;
        }
    }

    private static RegionCurve Spline(List<(Point3D P, Vector3D T)> way, bool closed)
    {
        var knots = new double[way.Count]; for (var i = 1; i < knots.Length; i++) knots[i] = knots[i - 1] + (way[i].P - way[i - 1].P).Length;
        var index = knots.Select((k, i) => (k, i)).ToDictionary(p => p.k, p => p.i);
        var spline = BoundaryComposePlanner.FitBoundaryTrim(knots, way[0].P, way[^1].P, k => way[index[k]]);
        Point3D At(double t, out Vector3D slope)
        {
            var i = System.Array.BinarySearch(knots, t); if (i < 0) i = ~i - 1; i = int.Clamp(i, 0, knots.Length - 2);
            return Hermite(way[i], way[i + 1], (t - knots[i]) / (knots[i + 1] - knots[i]), out slope);
        }
        return new(CurveGeometry.FromBSpline(spline), 0, knots[^1], closed, 1.3, t => At(t, out _), t => { At(t, out var d); return d; }) { Fixed = closed, Stops = closed ? [0, knots[knots.Length / 2]] : [0, knots[^1]] };
    }
}
