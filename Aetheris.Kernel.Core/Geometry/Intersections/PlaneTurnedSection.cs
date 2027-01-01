using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Geometry.Intersections;

internal enum SectionVerdict { Complete, Contact, Singular, Unresolved }

/// <summary>
/// Every curve in which a plane cuts a cone, sphere or torus. At height v along its profile the surface is a circle, and the
/// plane meets a circle where cos(u) has one known value. So the whole section is read off one scalar: which v have a
/// solution. Its bounds are roots of a·cos v + b·sin v = c, or of a line for a cone, in closed form. That makes the list
/// complete, and an empty one proof that the plane misses. Tangency and a cut through a cone's apex are reported, not guessed at.
/// </summary>
internal static class PlaneTurnedSection
{
    internal readonly record struct Arc(SurfacePairCurve.Span Span, bool Closed);

    /// <param name="low">Bounds on v; a whole turn for a torus.</param>
    /// <param name="touch">Nearer to tangency than this, millimetres, is a contact.</param>
    internal static (SectionVerdict Verdict, IReadOnlyList<Arc> Arcs) Cut(PlaneSurface plane, SurfaceGeometry turned, double low, double high, double touch, double accuracy)
    {
        var (centre, axis, x, y) = turned.Cone is { } c ? (c.Apex, c.Axis.ToVector(), c.Evaluate(0, 1) - c.Apex - c.Axis.ToVector(), default(Vector3D))
            : turned.Sphere is { } s ? (s.Center, s.Axis.ToVector(), s.XAxis.ToVector(), s.YAxis.ToVector())
            : turned.Torus is { } t ? (t.Center, t.Axis.ToVector(), t.XAxis.ToVector(), t.YAxis.ToVector()) : throw new ArgumentException("Not a cone, sphere or torus.");
        if (turned.Cone is not null) { x *= 1 / x.Length; y = axis.Cross(x); }
        var n = plane.Normal.ToVector(); var offset = (plane.Origin - centre).Dot(n); var dz = n.Dot(axis);
        var tilt = (n - axis * dz).Length; if (tilt < 1e-12) tilt = 0;
        var phase = tilt == 0 ? 0 : double.Atan2(n.Dot(y), n.Dot(x));
        var slope = turned.Cone is { } k ? double.Tan(k.SemiAngleRadians) : 0;
        double Radius(double v) => turned.Cone is not null ? v * slope : turned.Sphere is { } o ? o.Radius * double.Cos(v) : turned.Torus!.Value.MajorRadius + turned.Torus.Value.MinorRadius * double.Cos(v);
        double Height(double v) => turned.Cone is not null ? v : (turned.Sphere?.Radius ?? turned.Torus!.Value.MinorRadius) * double.Sin(v);
        Point3D At(double u, double v) => centre + (x * double.Cos(u) + y * double.Sin(u)) * Radius(v) + axis * Height(v);

        var whole = turned.Torus is not null;
        if (turned.Cone is not null && low < 0) return (SectionVerdict.Unresolved, []);
        if (turned.Cone is not null && double.Abs(offset) <= touch) return (SectionVerdict.Singular, []);

        // Roots in [low, high] of offset = Height·dz + sign·Radius·tilt.
        var near = false;
        IEnumerable<double> Turns(double sign)
        {
            if (turned.Cone is not null)
            {
                var rate = dz + sign * tilt * slope;
                if (double.Abs(rate) * high < touch) yield break;
                if (offset / rate is var v && v > low && v < high) yield return v;
                yield break;
            }
            var r = turned.Sphere?.Radius ?? turned.Torus!.Value.MinorRadius;
            var level = offset - sign * tilt * (turned.Torus?.MajorRadius ?? 0);
            if (double.Abs(level) > r + touch) yield break;
            if (double.Abs(level) > r - touch) { near = true; yield break; }
            var middle = double.Atan2(dz, sign * tilt); var spread = double.Acos(level / r);
            foreach (var root in new[] { middle - spread, middle + spread })
            {
                var v = root - double.Tau * double.Floor((root - low) / double.Tau);
                if (v > low && v < high) yield return v;
            }
        }

        var field = (A: new SurfaceField(SurfaceGeometry.FromPlane(plane)), B: new SurfaceField(turned));
        var arcs = new List<Arc>(); var failed = false;
        void Trace(Func<double, Point3D> guide, bool closed)
        {
            Point3D? End(double at, double inward) => SurfacePairCurve.Settle(field.A, field.B, guide(at), guide(at + inward) - guide(closed ? 1 - inward * double.Sign(inward) : at));
            var start = End(0, 1e-4); var end = closed ? start : End(1, -1e-4);
            if (start is { } p && end is { } q && SurfacePairCurve.Between(field.A, field.B, p, q, guide, 0, accuracy) is { } span) arcs.Add(new(span, closed));
            else failed = true;
        }

        if (tilt == 0)
        {
            // Square to the axis: parallels.
            var level = offset * double.Sign(dz);
            if (turned.Cone is not null) { if (level > low && level < high) Ring(level); }
            else
            {
                var r = turned.Sphere?.Radius ?? turned.Torus!.Value.MinorRadius;
                if (double.Abs(double.Abs(level) - r) <= touch) return (SectionVerdict.Contact, []);
                if (double.Abs(level) < r)
                    foreach (var v in turned.Sphere is not null ? new[] { double.Asin(level / r) } : [double.Asin(level / r), double.Pi - double.Asin(level / r)])
                        if (whole || v > low && v < high) Ring(v);
            }
            void Ring(double v) => Trace(s => At(double.Tau * s, v), true);
            return failed ? (SectionVerdict.Unresolved, []) : (SectionVerdict.Complete, arcs);
        }

        // A sphere's poles have no longitude, but a plane cuts a whole sphere in one circle whatever the poles do.
        if (turned.Sphere is { } ball && low <= -double.Pi / 2 + 1e-12 && high >= double.Pi / 2 - 1e-12)
        {
            if (double.Abs(double.Abs(offset) - ball.Radius) <= touch) return (SectionVerdict.Contact, []);
            if (double.Abs(offset) > ball.Radius) return (SectionVerdict.Complete, []);
            var (u, w, reach) = (plane.UAxis.ToVector(), plane.VAxis.ToVector(), double.Sqrt(ball.Radius * ball.Radius - offset * offset)); var hub = ball.Center + n * offset;
            Trace(s => hub + (u * double.Cos(double.Tau * s) + w * double.Sin(double.Tau * s)) * reach, true);
            return failed ? (SectionVerdict.Unresolved, []) : (SectionVerdict.Complete, arcs);
        }
        if (turned.Sphere is not null && (low <= -double.Pi / 2 + 1e-12 && double.Abs(offset + dz * turned.Sphere.Value.Radius) <= touch || high >= double.Pi / 2 - 1e-12 && double.Abs(offset - dz * turned.Sphere.Value.Radius) <= touch))
            return (SectionVerdict.Singular, []);

        double Cosine(double v) => (offset - Height(v) * dz) / (Radius(v) * tilt);
        var turns = Turns(1).Concat(Turns(-1)).Order().ToArray();
        if (near) return (SectionVerdict.Contact, []);
        if (whole && turns.Length == 0)
        {
            if (double.Abs(Cosine(0)) < 1) foreach (var side in new[] { 1, -1 }) Trace(s => At(phase + side * double.Acos(double.Clamp(Cosine(double.Tau * s), -1, 1)), double.Tau * s), true);
            return failed ? (SectionVerdict.Unresolved, []) : (SectionVerdict.Complete, arcs);
        }
        var marks = whole ? turns.Append(turns.Length > 0 ? turns[0] + double.Tau : 0).ToArray() : [low, .. turns, high];
        for (var i = 1; i < marks.Length; i++)
        {
            var (a, b) = (marks[i - 1], marks[i]);
            if (!(b - a > 1e-9) || !(double.Abs(Cosine((a + b) / 2)) < 1)) continue;
            var (turnsAtA, turnsAtB) = (whole || i > 1, whole || i < marks.Length - 1);
            Point3D Side(double v, double side) => At(phase + double.CopySign(double.Acos(double.Clamp(Cosine(v), -1, 1)), side), v);
            // Near a turning point the angle runs like a square root of v. These parameters run evenly through it.
            if (turnsAtA && turnsAtB) Trace(s => Side((a + b) / 2 - (b - a) / 2 * double.Cos(double.Tau * s), double.Sin(double.Tau * s)), true);
            else if (turnsAtA) Trace(s => Side(a + (b - a) * (2 * s - 1) * (2 * s - 1), 2 * s - 1), false);
            else if (turnsAtB) Trace(s => Side(b - (b - a) * (2 * s - 1) * (2 * s - 1), 2 * s - 1), false);
            else foreach (var side in new[] { 1d, -1d }) Trace(s => Side(a + (b - a) * s, side), false);
        }
        return failed ? (SectionVerdict.Unresolved, []) : (SectionVerdict.Complete, arcs);
    }
}
