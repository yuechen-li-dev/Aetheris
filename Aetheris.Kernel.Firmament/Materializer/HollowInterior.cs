using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// Interior features of a hollow body: ribs and standoffs grown from the cavity's closed end toward its opening.
/// Each is an <c>Add</c> of its footprint after the cavity is removed, so a rib that runs into a wall joins it and a
/// standoff's core hole (an inner loop of its footprint) stays part of the cavity. A drafted interior feature narrows
/// toward the opening from its full footprint at the closed end, so the core that forms it releases toward the
/// opening.
/// </summary>
public static class HollowInterior
{
    private const double Tol = 1e-7;

    public static bool IsInterior(PrismaticProfileOperation operation) => operation.SemanticFeatureKind is "Rib" or "Standoff";

    /// <summary>
    /// The interior features against a cavity from <paramref name="low"/> to <paramref name="high"/>: on the floor of
    /// a body open at the top, under the ceiling of one open at the bottom. Null, with the reason, when a feature
    /// has no closed end to grow from or is taller than the cavity.
    /// </summary>
    public static IReadOnlyList<PrismaticProfileOperation>? Place(PrismaticProfileCompositionFeature feature, PrismaticHollowIntent hollow,
        double low, double high, List<string> d)
    {
        var interior = feature.Operations.Where(IsInterior).ToArray();
        if (interior.Length == 0) return [];
        if (hollow.OpenTop && hollow.OpenBottom)
        {
            d.Add($"hollow-interior-needs-closed-end:{feature.Name}: {feature.Name} is open at both ends; its interior features ({string.Join(", ", interior.Select(o => o.Name))}) need a floor or ceiling to grow from.");
            return null;
        }
        var placed = new List<PrismaticProfileOperation>();
        foreach (var feature_ in interior)
        {
            var height = feature_.To - feature_.From;
            if (height >= high - low - Tol)
            {
                d.Add($"hollow-interior-too-tall:{feature_.SemanticFeatureKind}:{feature_.Name}: {feature_.SemanticFeatureKind} {feature_.Name} is {height:0.###} mm tall and reaches the opening of a cavity {high - low:0.###} mm deep.");
                continue;
            }
            // A closed bottom: from the floor up. A closed top: down from the ceiling.
            placed.Add(hollow.OpenBottom
                ? feature_ with { From = high - height, To = high, DraftNeutral = high, DraftNarrowsUpward = false }
                : feature_ with { From = low, To = low + height, DraftNeutral = low, DraftNarrowsUpward = true });
        }
        return d.Any(x => x.StartsWith("hollow-interior-", StringComparison.Ordinal)) ? null : placed;
    }

    /// <summary>
    /// What a molding review needs of each interior feature that was built, exactly from its declaration: the section
    /// at its root (the closed end) and tip, as the diameter of the largest circle inside its footprint (a rib's
    /// width, a standoff's wall), its height and draft, and its footprint in the Compose's frame for finding its faces.
    /// </summary>
    public static IReadOnlyList<FirmamentInteriorFeatureReport> Report(PrismaticProfileCompositionFeature feature,
        IReadOnlyDictionary<string, ResolvedProfile2D> profiles, ConstructionPlane frame)
    {
        var reports = new List<FirmamentInteriorFeatureReport>();
        foreach (var op in feature.Operations.Where(IsInterior))
        {
            if (!profiles.TryGetValue(op.ProfileReference, out var footprint)) continue;
            var downward = op.DraftNarrowsUpward == false;
            var root = op.DraftNeutral ?? (downward ? op.To : op.From);
            var tip = downward ? op.From : op.To;
            var height = op.To - op.From;
            var loops = footprint.Loops.Select(l => new FirmamentInteriorLoop(l.IsOuter, Polyline(l))).ToArray();
            var rootThickness = 2 * InscribedRadius(footprint.Loops, loops);
            var tipThickness = rootThickness - 2 * height * double.Tan(op.DraftRadians);
            static double[] V(Vector3D v) => [v.X, v.Y, v.Z];
            reports.Add(new(op.Name, op.SemanticFeatureKind!, feature.Name, op.ProfileReference, root, tip, height,
                op.DraftRadians * 180 / double.Pi, rootThickness, tipThickness,
                V(frame.Origin - Point3D.Origin), V(frame.AxisX.ToVector()), V(frame.AxisY.ToVector()), V(frame.AxisZ.ToVector()), loops));
        }
        return reports;
    }

    /// <summary>Each loop as a closed polyline, arcs and Béziers at 1° or finer, for point-in-footprint tests.</summary>
    private static double[][] Polyline(ResolvedProfileLoop2D loop)
    {
        var points = new List<double[]>();
        foreach (var segment in loop.Segments)
        {
            var geometry = Normalize(segment.Geometry);
            var n = geometry switch
            {
                LineArcLineSegment2D => 1,
                LineArcCircularArc2D arc => int.Max(4, (int)double.Ceiling(double.Abs(arc.SweepAngleRadians) * 180 / double.Pi)),
                LineArcFullEllipse2D => 360,
                _ => 64,
            };
            for (var i = 0; i < n; i++) { var (x, y) = At(geometry, (double)i / n); points.Add([x, y]); }
        }
        return points.ToArray();
    }

    /// <summary>A full circle is the arc once round.</summary>
    private static LineArcProfileCurve2D Normalize(LineArcProfileCurve2D curve) =>
        curve is LineArcFullCircle2D c ? new LineArcCircularArc2D(c.Center, c.Radius, 0, 2 * double.Pi) : curve;

    private static (double X, double Y) At(LineArcProfileCurve2D curve, double t) => curve switch
    {
        LineArcFullCircle2D c => At(Normalize(c), t),
        LineArcFullEllipse2D e => (e.Center.X + e.MajorRadius * double.Cos(2 * double.Pi * t) * double.Cos(e.RotationRadians) - e.MinorRadius * double.Sin(2 * double.Pi * t) * double.Sin(e.RotationRadians),
            e.Center.Y + e.MajorRadius * double.Cos(2 * double.Pi * t) * double.Sin(e.RotationRadians) + e.MinorRadius * double.Sin(2 * double.Pi * t) * double.Cos(e.RotationRadians)),
        LineArcLineSegment2D l => (l.Start.X + (l.End.X - l.Start.X) * t, l.Start.Y + (l.End.Y - l.Start.Y) * t),
        LineArcCircularArc2D a => (a.Center.X + a.Radius * double.Cos(a.StartAngleRadians + a.SweepAngleRadians * t), a.Center.Y + a.Radius * double.Sin(a.StartAngleRadians + a.SweepAngleRadians * t)),
        LineArcCubicBezier2D c => Bezier(c, t),
        _ => throw new NotSupportedException(),
    };

    private static (double X, double Y) Bezier(LineArcCubicBezier2D c, double t)
    {
        var u = 1 - t;
        double B(double p0, double p1, double p2, double p3) => u * u * u * p0 + 3 * u * u * t * p1 + 3 * u * t * t * p2 + t * t * t * p3;
        return (B(c.Start.X, c.Control1.X, c.Control2.X, c.End.X), B(c.Start.Y, c.Control1.Y, c.Control2.Y, c.End.Y));
    }

    /// <summary>Distance from a point to the footprint's boundary: exact on lines, arcs and circles; ellipses and Béziers sampled finely.</summary>
    private static double Distance(IReadOnlyList<ResolvedProfileLoop2D> loops, double x, double y)
    {
        var best = double.PositiveInfinity;
        foreach (var segment in loops.SelectMany(l => l.Segments))
        {
            switch (Normalize(segment.Geometry))
            {
                case LineArcLineSegment2D l:
                {
                    var (dx, dy) = (l.End.X - l.Start.X, l.End.Y - l.Start.Y);
                    var t = double.Clamp(((x - l.Start.X) * dx + (y - l.Start.Y) * dy) / (dx * dx + dy * dy), 0, 1);
                    best = double.Min(best, double.Hypot(l.Start.X + t * dx - x, l.Start.Y + t * dy - y));
                    break;
                }
                case LineArcCircularArc2D a:
                {
                    var delta = double.Atan2(y - a.Center.Y, x - a.Center.X) - a.StartAngleRadians;
                    var sweep = a.SweepAngleRadians;
                    if (sweep >= 0) { while (delta < 0) delta += 2 * double.Pi; while (delta >= 2 * double.Pi) delta -= 2 * double.Pi; }
                    else { while (delta > 0) delta -= 2 * double.Pi; while (delta <= -2 * double.Pi) delta += 2 * double.Pi; }
                    if (delta / sweep <= 1) best = double.Min(best, double.Abs(double.Hypot(x - a.Center.X, y - a.Center.Y) - a.Radius));
                    else foreach (var t in new[] { 0d, 1d }) { var p = At(a, t); best = double.Min(best, double.Hypot(p.X - x, p.Y - y)); }
                    break;
                }
                case var curve:
                    for (var i = 0; i <= 1024; i++) { var p = At(curve, i / 1024d); best = double.Min(best, double.Hypot(p.X - x, p.Y - y)); }
                    break;
            }
        }
        return best;
    }

    private static bool Inside(IReadOnlyList<FirmamentInteriorLoop> loops, double x, double y)
    {
        // Even-odd over all loops: a point in a core hole is outside.
        var inside = false;
        foreach (var loop in loops)
        {
            var p = loop.Points;
            for (int i = 0, j = p.Length - 1; i < p.Length; j = i++)
                if ((p[i][1] > y) != (p[j][1] > y) && x < (p[j][0] - p[i][0]) * (y - p[i][1]) / (p[j][1] - p[i][1]) + p[i][0]) inside = !inside;
        }
        return inside;
    }

    /// <summary>The radius of the largest circle inside the footprint: a coarse grid, then a pattern search from the
    /// best points down to 1e-13 mm, which finds the ridge of a strip or a ring exactly.</summary>
    private static double InscribedRadius(IReadOnlyList<ResolvedProfileLoop2D> loops, IReadOnlyList<FirmamentInteriorLoop> polylines)
    {
        var all = polylines.SelectMany(l => l.Points).ToArray();
        double x0 = all.Min(p => p[0]), x1 = all.Max(p => p[0]), y0 = all.Min(p => p[1]), y1 = all.Max(p => p[1]);
        // A dozen cells across the narrow side, at most 4096 in all: the search below refines the best of them.
        var step = double.Max(double.Min(x1 - x0, y1 - y0) / 12, double.Sqrt((x1 - x0) * (y1 - y0) / 4096));
        double Value(double x, double y) => Inside(polylines, x, y) ? Distance(loops, x, y) : 0;
        var candidates = new List<(double X, double Y, double R)>();
        for (var x = x0 + step / 2; x < x1; x += step)
            for (var y = y0 + step / 2; y < y1; y += step)
                if (Value(x, y) is > 0 and var r) candidates.Add((x, y, r));
        var best = 0d;
        foreach (var (sx, sy, sr) in candidates.OrderByDescending(c => c.R).Take(8))
        {
            var (x, y, r, h) = (sx, sy, sr, step);
            while (h > 1e-13)
            {
                var moved = false;
                foreach (var (dx, dy) in new[] { (h, 0d), (-h, 0d), (0d, h), (0d, -h) })
                    if (Value(x + dx, y + dy) is var v && v > r) { (x, y, r) = (x + dx, y + dy, v); moved = true; break; }
                if (!moved) h /= 2;
            }
            best = double.Max(best, r);
        }
        return best;
    }
}

/// <summary>A loop of an interior feature's footprint, in its Compose's frame.</summary>
public sealed record FirmamentInteriorLoop(bool IsOuter, double[][] Points);

/// <summary>
/// A rib or standoff in a hollow body. <see cref="Root"/> and <see cref="Tip"/> are levels along the Compose's axis
/// (<see cref="AxisZ"/>): the closed end it grows from, and its free end. Its section is <see cref="RootThickness"/>
/// at the root, the diameter of the largest circle inside its footprint, and narrows to <see cref="TipThickness"/> at
/// its draft.
/// </summary>
public sealed record FirmamentInteriorFeatureReport(string Name, string Kind, string Host, string Profile, double Root, double Tip,
    double Height, double DraftDegrees, double RootThickness, double TipThickness,
    double[] Origin, double[] AxisX, double[] AxisY, double[] AxisZ, IReadOnlyList<FirmamentInteriorLoop> Footprint);
