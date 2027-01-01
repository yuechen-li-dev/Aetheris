using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Geometry.Intersections;

/// <summary>
/// The curve two surfaces share between two known points, following a guide that says which branch is meant. Lines, circles
/// and ellipses are found from the surfaces themselves and come back exact. Any other regular crossing is traced: points are
/// settled on both surfaces, joined by cubics that carry the true tangent, and a span is split until its own interior lies on
/// both. The accepted spans are the result; they are never refitted. Surfaces that touch without crossing are refused,
/// because there the curve is not determined by the two distances.
/// </summary>
internal static class SurfacePairCurve
{
    /// <summary>Distance from either surface that an accepted curve may have, millimetres.</summary>
    internal const double Fit = 1e-6;
    private const double Exact = 1e-7, Touching = 1e-4;
    private const double Astray = 1e5; // a step this long, millimetres, is a solve without an answer
    private const int Depth = 14;

    /// <summary>A curve running from the first point to the last as its parameter grows over the interval.</summary>
    internal readonly record struct Span(CurveGeometry Curve, ParameterInterval Interval);

    /// <param name="guide">Runs from near <paramref name="start"/> at 0 to near <paramref name="end"/> at 1.</param>
    /// <param name="slack">How far the end points themselves may be from the surfaces; the curve is then held to that instead.</param>
    internal static Span? Between(SurfaceField a, SurfaceField b, Point3D start, Point3D end, Func<double, Point3D> guide, double slack = 0, double accuracy = Fit)
    {
        var (fit, exact) = (double.Max(accuracy, slack), double.Max(Exact, slack));
        Vector3D Heading(double s) => guide(double.Min(s + 1e-4, 1)) - guide(double.Max(s - 1e-4, 0));
        Point3D? At(double s) => Settle(a, b, guide(s), Heading(s));
        var closed = (end - start).Length < 1e-9;
        if (At(closed ? .25 : .5) is not { } through) return null;
        foreach (var curve in Conics(a.Surface, b.Surface, start, end, through))
            if (Bounded(curve, start, end, through, closed, double.Max(1e-6, 2 * slack)) is { } span && Lies(span, a, b) is var off && off <= exact)
                return span;

        // Traced: (point, unit tangent) at the ends of each span, then split where the cubic between leaves a surface.
        var ends = new List<(double S, Point3D P, Vector3D T)>();
        const int first = 4;
        for (var i = 0; i <= first; i++)
        {
            var s = i / (double)first;
            var p = i == 0 ? start : i == first ? end : At(s);
            if (p is not { } point || (Tangent(a, b, point, Heading(s)) ?? Arriving(i)) is not { } tangent) return null;
            ends.Add((s, point, tangent));
        }
        var spans = new List<((double S, Point3D P, Vector3D T) A, (double S, Point3D P, Vector3D T) B)>();
        for (var i = 0; i < first; i++) if (!Split(ends[i], ends[i + 1], 0)) return null;

        var controls = new List<Point3D> { spans[0].A.P }; var knots = new List<double> { 0 };
        foreach (var (from, to) in spans)
        {
            var length = (to.P - from.P).Length;
            controls.AddRange([from.P + from.T * (length / 3), to.P - to.T * (length / 3), to.P]);
            knots.Add(knots[^1] + length);
        }
        var multiplicities = knots.Select((_, i) => i == 0 || i == knots.Count - 1 ? 4 : 3).ToArray();
        return new(CurveGeometry.FromBSpline(new(3, controls, multiplicities, knots, "UNSPECIFIED", closed, false, "UNSPECIFIED")), new(0, knots[^1]));

        // Two rounds that run into one wall touch where their mitre ends. The curve has a direction there all the same: the
        // one it arrives with.
        Vector3D? Arriving(int i)
        {
            if (closed || i is not (0 or first)) return null;
            const double h = 4e-3;
            var (p, near, far) = i == 0 ? (start, At(h), At(2 * h)) : (end, At(1 - h), At(1 - 2 * h));
            if (near is not { } q || far is not { } r || !((q - p) * 4 - (r - p)).TryNormalizeNonzero(out var way)) return null;
            return i == 0 ? way : -way;
        }

        bool Split((double S, Point3D P, Vector3D T) from, (double S, Point3D P, Vector3D T) to, int depth)
        {
            var length = (to.P - from.P).Length;
            if (length < 1e-9) return false;
            var (p1, p2) = (from.P + from.T * (length / 3), to.P - to.T * (length / 3));
            if (new[] { .15, .35, .5, .65, .85 }.All(t => Cubic(from.P, p1, p2, to.P, t) is var q && a.DistanceAt(q) <= fit && b.DistanceAt(q) <= fit))
            { spans.Add((from, to)); return true; }
            if (depth == Depth) return false;
            var s = (from.S + to.S) / 2;
            return At(s) is { } middle && Tangent(a, b, middle, Heading(s)) is { } tangent
                && Split(from, (s, middle, tangent), depth + 1) && Split((s, middle, tangent), to, depth + 1);
        }
    }

    /// <summary>The point on both surfaces in the plane through <paramref name="guess"/> square to <paramref name="heading"/>.</summary>
    internal static Point3D? Settle(SurfaceField a, SurfaceField b, Point3D guess, Vector3D heading)
    {
        if (!heading.TryNormalizeNonzero(out var along)) return null;
        var p = guess;
        for (var i = 0; i < 40; i++)
        {
            if (!a.TryAt(p, out var da, out var na) || !b.TryAt(p, out var db, out var nb)) return null;
            if (na.Cross(nb).Length < Touching) return null;
            var dc = (p - guess).Dot(along);
            if (double.Abs(da) < 1e-11 && double.Abs(db) < 1e-11 && double.Abs(dc) < 1e-9) return p;
            if (Solve(na, nb, along, -da, -db, -dc) is not { } step || !(step.Length < Astray)) return null;
            p += step;
            if (step.Length < 1e-12) break;
        }
        return a.DistanceAt(p) < Exact && b.DistanceAt(p) < Exact ? p : null;
    }

    /// <summary>The point nearest <paramref name="guess"/> on every surface at once: two or more that cross there.</summary>
    internal static Point3D? Meet(IReadOnlyList<SurfaceField> surfaces, Point3D guess)
    {
        var p = guess;
        for (var i = 0; i < 60; i++)
        {
            // Smallest step that zeroes the linearized distances: (N Nᵀ) y = −d, step = Nᵀ y, lightly damped for shared normals.
            double xx = 1e-12, yy = 1e-12, zz = 1e-12, xy = 0, xz = 0, yz = 0; var pull = new Vector3D(0, 0, 0); var worst = 0d;
            foreach (var surface in surfaces)
            {
                if (!surface.TryAt(p, out var d, out var n)) return null;
                xx += n.X * n.X; yy += n.Y * n.Y; zz += n.Z * n.Z; xy += n.X * n.Y; xz += n.X * n.Z; yz += n.Y * n.Z;
                pull -= n * d; worst = double.Max(worst, double.Abs(d));
            }
            if (worst < 1e-11) return p;
            if (Solve(new(xx, xy, xz), new(xy, yy, yz), new(xz, yz, zz), pull.X, pull.Y, pull.Z) is not { } step || !(step.Length < Astray)) return null;
            p += step;
            if (step.Length < 1e-13) break;
        }
        return p;
    }

    private static Vector3D? Tangent(SurfaceField a, SurfaceField b, Point3D p, Vector3D heading)
    {
        if (!a.TryAt(p, out _, out var na) || !b.TryAt(p, out _, out var nb) || na.Cross(nb) is var t && t.Length < Touching) return null;
        t *= 1 / t.Length;
        return t.Dot(heading) < 0 ? -t : t;
    }

    private static IEnumerable<CurveGeometry> Conics(SurfaceGeometry a, SurfaceGeometry b, Point3D start, Point3D end, Point3D through)
    {
        if ((end - start).TryNormalizeNonzero(out var chord)) yield return CurveGeometry.FromLine(new(start, Direction3D.Create(chord)));
        // A sphere turns about any axis through its centre, so it shares the axis of whatever meets it.
        var axis = SurfaceField.Axis(a) ?? SurfaceField.Axis(b);
        if (a.Sphere is { } ball && (SurfaceField.Axis(b)?.Direction ?? b.Plane?.Normal.ToVector()) is { } one) axis = (ball.Center, one);
        else if (b.Sphere is { } other && (SurfaceField.Axis(a)?.Direction ?? a.Plane?.Normal.ToVector()) is { } two) axis = (other.Center, two);
        if (a.Sphere is { } s1 && b.Sphere is { } s2 && (s2.Center - s1.Center).TryNormalizeNonzero(out var line)) axis = (s1.Center, line);
        if (axis is { } turn && Around(turn.Point + turn.Direction * (start - turn.Point).Dot(turn.Direction), turn.Direction, start) is { } ring) yield return ring;
        var (plane, round) = a.Plane is { } p ? (p, b) : b.Plane is { } q ? (q, a) : default;
        if (round is null) yield break;
        var n = plane.Normal.ToVector();
        if (round.Torus is { } torus && Around(torus.Center + Flat(through - torus.Center, torus.Axis.ToVector()) * torus.MajorRadius, n, start) is { } tube) yield return tube;
        if (round.Cylinder is { } cylinder)
        {
            var d = cylinder.Axis.ToVector(); var cosine = d.Dot(n);
            if (double.Abs(cosine) < 1e-9 || double.Abs(cosine) > 1 - 1e-14) yield break;
            var centre = cylinder.Origin + d * ((plane.Origin - cylinder.Origin).Dot(n) / cosine);
            yield return CurveGeometry.FromEllipse(new(centre, plane.Normal, cylinder.Radius / double.Abs(cosine), cylinder.Radius, Direction3D.Create(d - n * cosine)));
        }
        if (round.Cone is { } cone)
        {
            var d = cone.Axis.ToVector(); var (sin, cos) = double.SinCos(cone.SemiAngleRadians); var cosine = d.Dot(n);
            if (double.Abs(cosine) <= sin + 1e-9 || double.Abs(cosine) > 1 - 1e-14) yield break;
            var side = Flat(n, d); var h = (plane.Origin - cone.Apex).Dot(n);
            Point3D Generator(double sign) { var g = d * cos + side * (sign * sin); return cone.Apex + g * (h / g.Dot(n)); }
            var (near, far) = (Generator(1), Generator(-1)); var centre = near + (far - near) * .5;
            var axial = (centre - cone.Apex).Dot(d); var off = (centre - cone.Apex - d * axial).Length;
            var minor = double.Sqrt(double.Max(0, double.Pow(axial * sin / cos, 2) - off * off)); var major = (far - near).Length / 2;
            if (minor > 1e-9 && major >= minor) yield return CurveGeometry.FromEllipse(new(centre, plane.Normal, major, minor, Direction3D.Create(far - near)));
        }
    }

    private static Vector3D Flat(Vector3D v, Vector3D axis) { var flat = v - axis * v.Dot(axis); return flat.TryNormalizeNonzero(out var unit) ? unit : flat; }

    private static CurveGeometry? Around(Point3D centre, Vector3D axis, Point3D through) =>
        (through - centre) is var arm && (arm - axis * arm.Dot(axis)).TryNormalizeNonzero(out var x) && arm.Length > 1e-9
            ? CurveGeometry.FromCircle(new(centre, Direction3D.Create(axis), arm.Length, Direction3D.Create(x))) : null;

    /// <summary>The curve cut to run from start to end through the middle point, turned over if it ran the other way.</summary>
    internal static Span? Bounded(CurveGeometry curve, Point3D start, Point3D end, Point3D through, bool closed, double near)
    {
        if (curve.Line3 is { } line)
        {
            var along = line.Direction.ToVector(); var length = (end - start).Dot(along);
            if (closed || length <= 0 || (start - line.Origin).Cross(along).Length > near || (end - line.Origin).Cross(along).Length > near || (through - line.Origin).Cross(along).Length > near) return null;
            return new(CurveGeometry.FromLine(new(start, line.Direction)), new(0, length));
        }
        foreach (var flip in new[] { false, true })
        {
            var turned = curve.Circle3 is { } c ? CurveGeometry.FromCircle(new(c.Center, flip ? Direction3D.Create(-c.Normal.ToVector()) : c.Normal, c.Radius, c.XAxis))
                : curve.Ellipse3 is { } e ? CurveGeometry.FromEllipse(new(e.Center, flip ? Direction3D.Create(-e.Normal.ToVector()) : e.Normal, e.MajorRadius, e.MinorRadius, e.XAxis)) : null;
            if (turned is null) return null;
            var (from, middle, to) = (Angle(turned, start), Angle(turned, through), Angle(turned, end));
            if (new[] { (from, start), (middle, through), (to, end) }.Any(x => (Evaluate(turned, x.Item1) - x.Item2).Length > near)) return null;
            static double After(double value, double low) { while (value <= low) value += double.Tau; while (value > low + double.Tau) value -= double.Tau; return value; }
            to = closed ? from + double.Tau : After(to, from); middle = After(middle, from);
            if (closed ? middle - from < double.Pi : middle < to) return new(turned, new(from, to));
        }
        return null;
    }

    internal static double Angle(CurveGeometry curve, Point3D p)
    {
        if (curve.Circle3 is { } c) { var v = p - c.Center; return double.Atan2(v.Dot(c.YAxis.ToVector()), v.Dot(c.XAxis.ToVector())); }
        var e = curve.Ellipse3!.Value; var w = p - e.Center;
        return double.Atan2(w.Dot(e.YAxis.ToVector()) / e.MinorRadius, w.Dot(e.XAxis.ToVector()) / e.MajorRadius);
    }

    internal static Point3D Evaluate(CurveGeometry curve, double t) => Brep.BrepExportPreflight.Evaluate(curve, t) ?? throw new ArgumentException($"A {curve.Kind} edge cannot be followed.");

    private static double Lies(Span span, SurfaceField a, SurfaceField b) => Enumerable.Range(0, 17)
        .Select(i => Evaluate(span.Curve, span.Interval.Start + (span.Interval.End - span.Interval.Start) * i / 16)).Max(p => double.Max(a.DistanceAt(p), b.DistanceAt(p)));

    private static Point3D Cubic(Point3D a, Point3D b, Point3D c, Point3D d, double t)
    {
        var s = 1 - t;
        return a + (b - a) * (3 * s * s * t) + (c - a) * (3 * s * t * t) + (d - a) * (t * t * t);
    }

    /// <summary>x with r1·x = b1, r2·x = b2, r3·x = b3.</summary>
    private static Vector3D? Solve(Vector3D r1, Vector3D r2, Vector3D r3, double b1, double b2, double b3)
    {
        var det = r1.Dot(r2.Cross(r3));
        return double.Abs(det) < 1e-30 || !double.IsFinite(det) ? null : (r2.Cross(r3) * b1 + r3.Cross(r1) * b2 + r1.Cross(r2) * b3) * (1 / det);
    }
}
