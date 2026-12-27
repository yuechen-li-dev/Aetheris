using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>What a cut and a cut list need to know of a member's profile, in the profile's own millimetres.</summary>
internal sealed class AssemblyMemberSection
{
    internal required IReadOnlyList<LineArcProfileLoop2D> Loops { get; init; }
    internal required double AreaMm2 { get; init; }
    internal required (double X, double Y) Centroid { get; init; }
    /// <summary>The least material straight in from any side: the wall of a tube, the thickness of a bar.</summary>
    internal required double WallMm { get; init; }
    /// <summary>A quarter turn leaves the section as it was, as far as its second moments tell.</summary>
    internal required bool TurnsAlike { get; init; }

    internal LineArcProfileLoop2D Outer => Loops.Single(l => !l.IsHole);

    /// <summary>The one circle that the outside is, or null.</summary>
    internal ((double X, double Y) Center, double Radius)? Round
    {
        get
        {
            var rounds = Outer.Curves.Select(c => c switch { LineArcFullCircle2D f => (f.Center, f.Radius), LineArcCircularArc2D a => (a.Center, a.Radius), _ => default }).ToArray(); var one = rounds[0];
            return one.Radius > 0 && rounds.All(r => Math.Abs(r.Radius - one.Radius) + Math.Abs(r.Center.X - one.Center.X) + Math.Abs(r.Center.Y - one.Center.Y) < 1e-9) ? one : null;
        }
    }

    /// <summary>The section a Struct extrudes, or why it cannot stand along a line.</summary>
    internal static AssemblyMemberSection? Read(string catalog, string template, string application, double length, out string? refusal)
    {
        var declarations = AssemblyDeclarationScope.Closure(catalog, template, application) ?? catalog;
        var expanded = FirmamentTemplateSourceCompiler.Expand($"Model __Member {{\nUnits: mm\n{declarations}\nStruct __Section = {application}\n}}\n", out var errors);
        if (expanded is null || errors.Count > 0) { refusal = "could not be specialized: " + string.Join("; ", errors); return null; }
        var (profile, _, diagnostics) = ProfileAuthoringParser.Parse(expanded.ExpandedSource);
        if (profile is null) { refusal = "is not one Profile and one Extrude: " + string.Join("; ", diagnostics); return null; }
        var frame = profile.EffectiveConstructionPlane; var xy = ConstructionPlane.WorldXY;
        if (frame.Origin != xy.Origin || frame.AxisX != xy.AxisX || frame.AxisY != xy.AxisY || profile.Draft is not null || profile.Ends is not null
            || Math.Abs(profile.LocalStartDepth ?? double.NaN) > 1e-9 || !(Math.Abs((profile.LocalEndDepth ?? double.NaN) - length) <= 1e-9))
        { refusal = "must extrude its Profile, drawn in XY, from 0mm to its length with no draft"; return null; }
        var loops = profile.Loops.Select(l => new LineArcProfileLoop2D(l.Segments.Select(s => s.Geometry).ToArray(), !l.IsOuter)).ToArray();
        if (loops.SelectMany(l => l.Curves).Any(c => c is not (LineArcLineSegment2D or LineArcCircularArc2D or LineArcFullCircle2D)))
        { refusal = "has a Profile with an ellipse or a spline; a member's sides are straight or circular"; return null; }
        double area = 0, x = 0, y = 0, xx = 0, yy = 0, product = 0;
        foreach (var loop in loops)
        {
            double a = 0, mx = 0, my = 0, mxx = 0, myy = 0, mxy = 0;
            foreach (var curve in loop.Curves)
                foreach (var (p, d) in Walk(curve))
                { var twice = p.X * d.Y - p.Y * d.X; a += twice / 2; mx += p.X * twice / 3; my += p.Y * twice / 3; mxx += p.X * p.X * twice / 4; myy += p.Y * p.Y * twice / 4; mxy += p.X * p.Y * twice / 4; }
            var sign = Math.Sign(a) * (loop.IsHole ? -1 : 1);
            area += sign * a; x += sign * mx; y += sign * my; xx += sign * mxx; yy += sign * myy; product += sign * mxy;
        }
        refusal = null;
        return new() { Loops = loops, AreaMm2 = area, Centroid = (x / area, y / area), WallMm = Wall(loops),
            TurnsAlike = Math.Abs(xx - yy) + Math.Abs(product) < 1e-6 * (xx + yy) && Math.Abs(x) + Math.Abs(y) < 1e-6 * area * Math.Sqrt(area) };
    }

    /// <summary>The length of the outside edge of the section, laid on an end with this slope.</summary>
    internal double Around(ProfileEndSlope slope) => Outer.Curves.SelectMany(Walk).Sum(s => Math.Sqrt(s.D.X * s.D.X + s.D.Y * s.D.Y + slope.At(s.D) * slope.At(s.D)));

    /// <summary>The highest a sloped end reaches above its depth at the axis.</summary>
    internal double Reach(ProfileEndSlope slope) => Outer.Curves.Max(c => c switch
    {
        LineArcLineSegment2D line => Math.Max(slope.At(line.Start), slope.At(line.End)),
        LineArcFullCircle2D circle => slope.At(circle.Center) + circle.Radius * slope.Steepness,
        LineArcCircularArc2D arc => Peak(arc, slope),
        _ => 0d,
    });

    /// <summary>The first side met coming in along a ray: the point, the side's outward normal, or null for a curved side.</summary>
    internal ((double X, double Y) At, (double X, double Y)? Normal)? FirstMet((double X, double Y) from, (double X, double Y) toward)
    {
        var hit = Hits(from, toward, Outer.Curves).OrderBy(h => h.Distance).FirstOrDefault();
        if (hit.Curve is null) return null;
        (double X, double Y) at = (from.X + toward.X * hit.Distance, from.Y + toward.Y * hit.Distance);
        if (hit.Curve is not LineArcLineSegment2D side) return (at, null);
        double dx = side.End.X - side.Start.X, dy = side.End.Y - side.Start.Y, size = Math.Sqrt(dx * dx + dy * dy);
        (double X, double Y) normal = (dy / size, -dx / size);
        return (at, normal.X * toward.X + normal.Y * toward.Y > 0 ? (-normal.X, -normal.Y) : normal);
    }

    private static double Wall(IReadOnlyList<LineArcProfileLoop2D> loops)
    {
        var all = loops.SelectMany(l => l.Curves).ToArray(); var least = double.PositiveInfinity;
        foreach (var curve in loops.Single(l => !l.IsHole).Curves)
        {
            var (at, along) = Middle(curve);
            foreach (var side in new[] { 1d, -1d })
            {
                (double X, double Y) inward = (-along.Y * side, along.X * side);
                (double X, double Y) from = (at.X + inward.X * 1e-6, at.Y + inward.Y * 1e-6);
                // Inside the material, a ray crosses the boundary an odd number of times.
                var crossings = Hits(from, inward, all).Select(h => h.Distance).Order().ToArray();
                var distinct = crossings.Where((d, i) => i == 0 || d - crossings[i - 1] > 1e-7).ToArray();
                if (distinct.Length % 2 == 1) least = Math.Min(least, distinct[0] + 1e-6);
            }
        }
        return least;
    }

    private static IEnumerable<(double Distance, LineArcProfileCurve2D Curve)> Hits((double X, double Y) from, (double X, double Y) toward, IEnumerable<LineArcProfileCurve2D> curves)
    {
        foreach (var curve in curves)
        {
            if (curve is LineArcLineSegment2D line)
            {
                double ex = line.End.X - line.Start.X, ey = line.End.Y - line.Start.Y, cross = toward.X * ey - toward.Y * ex;
                if (Math.Abs(cross) < 1e-12) continue;
                double qx = line.Start.X - from.X, qy = line.Start.Y - from.Y, t = (qx * ey - qy * ex) / cross, s = (qx * toward.Y - qy * toward.X) / cross;
                if (t >= 0 && s is >= -1e-9 and <= 1 + 1e-9) yield return (t, curve);
                continue;
            }
            var (center, radius) = curve is LineArcFullCircle2D circle ? (circle.Center, circle.Radius) : (((LineArcCircularArc2D)curve).Center, ((LineArcCircularArc2D)curve).Radius);
            double ox = from.X - center.X, oy = from.Y - center.Y, b = ox * toward.X + oy * toward.Y, disc = b * b - (ox * ox + oy * oy - radius * radius);
            if (disc <= 0) continue;
            foreach (var t in new[] { -b - Math.Sqrt(disc), -b + Math.Sqrt(disc) })
                if (t >= 0 && (curve is not LineArcCircularArc2D arc || Holds(arc, Math.Atan2(oy + toward.Y * t, ox + toward.X * t)))) yield return (t, curve);
        }
    }

    private static bool Holds(LineArcCircularArc2D arc, double angle)
    {
        var turn = (angle - arc.StartAngleRadians) * Math.Sign(arc.SweepAngleRadians) % (2 * Math.PI);
        if (turn < 0) turn += 2 * Math.PI;
        return turn <= Math.Abs(arc.SweepAngleRadians) + 1e-9 || turn >= 2 * Math.PI - 1e-9;
    }

    private static double Peak(LineArcCircularArc2D arc, ProfileEndSlope slope)
    {
        (double X, double Y) On(double angle) => (arc.Center.X + arc.Radius * Math.Cos(angle), arc.Center.Y + arc.Radius * Math.Sin(angle));
        var up = Math.Atan2(slope.Y, slope.X);
        var ends = Math.Max(slope.At(On(arc.StartAngleRadians)), slope.At(On(arc.StartAngleRadians + arc.SweepAngleRadians)));
        return Holds(arc, up) ? Math.Max(ends, slope.At(On(up))) : ends;
    }

    private static ((double X, double Y) At, (double X, double Y) Along) Middle(LineArcProfileCurve2D curve)
    {
        if (curve is LineArcLineSegment2D line)
        {
            double dx = line.End.X - line.Start.X, dy = line.End.Y - line.Start.Y, size = Math.Sqrt(dx * dx + dy * dy);
            return (((line.Start.X + line.End.X) / 2, (line.Start.Y + line.End.Y) / 2), (dx / size, dy / size));
        }
        var (center, radius, angle) = curve is LineArcCircularArc2D arc ? (arc.Center, arc.Radius, arc.StartAngleRadians + arc.SweepAngleRadians / 2)
            : (((LineArcFullCircle2D)curve).Center, ((LineArcFullCircle2D)curve).Radius, 0.1);
        return ((center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)), (-Math.Sin(angle), Math.Cos(angle)));
    }

    // Points and weighted tangents along a curve: exact for a line, to rounding for an arc.
    private static IEnumerable<((double X, double Y) P, (double X, double Y) D)> Walk(LineArcProfileCurve2D curve)
    {
        if (curve is LineArcLineSegment2D line)
        {
            var d = (line.End.X - line.Start.X, line.End.Y - line.Start.Y);
            foreach (var t in new[] { .5 - Math.Sqrt(1 / 12d), .5 + Math.Sqrt(1 / 12d) })
                yield return ((line.Start.X + d.Item1 * t, line.Start.Y + d.Item2 * t), (d.Item1 / 2, d.Item2 / 2));
            yield break;
        }
        var (center, radius, start, sweep) = curve is LineArcCircularArc2D arc ? (arc.Center, arc.Radius, arc.StartAngleRadians, arc.SweepAngleRadians)
            : (((LineArcFullCircle2D)curve).Center, ((LineArcFullCircle2D)curve).Radius, 0d, 2 * Math.PI);
        (double At, double Weight)[] gauss = [(-.9602898564975363, .1012285362903763), (-.7966664774136267, .2223810344533745), (-.5255324099163290, .3137066458778873), (-.1834346424956498, .3626837833783620),
            (.1834346424956498, .3626837833783620), (.5255324099163290, .3137066458778873), (.7966664774136267, .2223810344533745), (.9602898564975363, .1012285362903763)];
        var pieces = (int)Math.Ceiling(Math.Abs(sweep) / (Math.PI / 4)); var step = sweep / pieces;
        for (var i = 0; i < pieces; i++)
            foreach (var (at, weight) in gauss)
            {
                var angle = start + step * (i + (at + 1) / 2); var size = radius * step * weight / 2;
                yield return ((center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle)), (-Math.Sin(angle) * size, Math.Cos(angle) * size));
            }
    }
}
