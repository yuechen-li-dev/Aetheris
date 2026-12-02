namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// Two section loops with fixed X stations. Straight walls have parallel section rails and arcs stay on their
/// original cylinder. Both loops bound a single Y interval at each X, so linear motion preserves their order.
/// </summary>
internal sealed class PrismaticProfileTransition
{
    private const double Tolerance = 1e-7;
    private readonly IReadOnlyList<ResolvedProfileSegment2D> upper;

    private PrismaticProfileTransition(IReadOnlyList<ResolvedProfileSegment2D> upper) => this.upper = upper;

    internal static PrismaticProfileTransition? Create(ResolvedProfile2D bottom, ResolvedProfile2D top)
    {
        if (bottom.Loops is not [{ IsOuter: true, Segments: var lower }]
            || top.Loops is not [{ IsOuter: true, Segments: var upper }]
            || lower.Count != upper.Count || lower.Count < 3) return null;
        if (lower.Zip(upper).Any(pair => !Corresponds(pair.First.Geometry, pair.Second.Geometry))) return null;
        var a = lower.Select(segment => segment.Geometry).ToArray();
        var b = upper.Select(segment => segment.Geometry).ToArray();
        if (!BoundsOneInterval(a) || !BoundsOneInterval(b)
            || Math.Sign(ResolvedProfile2DValidator.LoopArea(a).Area) != Math.Sign(ResolvedProfile2DValidator.LoopArea(b).Area)) return null;
        return new(upper);
    }

    internal ResolvedProfile2D At(ResolvedProfile2D lower, double fraction)
    {
        if (fraction == 0d) return lower;
        var loop = lower.Loops[0];
        return lower with
        {
            Loops = [loop with { Segments = loop.Segments.Zip(upper, (source, target) =>
                source with { Geometry = Interpolate(source.Geometry, target.Geometry, fraction) }).ToArray() }],
        };
    }

    private static LineArcProfileCurve2D Interpolate(LineArcProfileCurve2D source, LineArcProfileCurve2D target, double fraction)
    {
        if (source is not LineArcLineSegment2D a || target is not LineArcLineSegment2D b) return source;
        return new LineArcLineSegment2D((a.Start.X, Lerp(a.Start.Y, b.Start.Y)), (a.End.X, Lerp(a.End.Y, b.End.Y)));

        double Lerp(double x, double y) => fraction == 1d ? y : x + fraction * (y - x);
    }

    private static bool Corresponds(LineArcProfileCurve2D source, LineArcProfileCurve2D target)
    {
        if (source is LineArcCircularArc2D a && target is LineArcCircularArc2D b)
            return a == b;
        if (source is not LineArcLineSegment2D low || target is not LineArcLineSegment2D high
            || Math.Abs(low.Start.X - high.Start.X) > Tolerance || Math.Abs(low.End.X - high.End.X) > Tolerance) return false;
        var dx = low.End.X - low.Start.X;
        var dy = low.End.Y - low.Start.Y;
        var upperDy = high.End.Y - high.Start.Y;
        // When a rail spans X, equal rise keeps the whole generator strip planar. Two Y rails may vary in length.
        return Math.Abs(dx) <= Tolerance ? dy * upperDy > 0d : Math.Abs(dy - upperDy) <= Tolerance;
    }

    private static bool BoundsOneInterval(IReadOnlyList<LineArcProfileCurve2D> curves)
    {
        var xTravel = 0d;
        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        for (var i = 0; i < curves.Count; i++)
        {
            var curve = curves[i];
            var (from, to) = curve switch
            {
                LineArcLineSegment2D line => (line.Start.X, line.End.X),
                LineArcCircularArc2D arc => ArcRange(arc),
                _ => (double.NaN, double.NaN),
            };
            if (!double.IsFinite(from) || !double.IsFinite(to)) return false;
            xTravel += Math.Abs(to - from);
            min = Math.Min(min, Math.Min(from, to));
            max = Math.Max(max, Math.Max(from, to));
            for (var j = i + 1; j < curves.Count; j++)
            {
                var hit = ProfileArrangementBuilder.IntersectBounded(curve, curves[j]);
                if (hit.HasBoundedOverlap || hit.Intersections.Any(point =>
                    !(j == i + 1 && point.FirstParameter >= 1d - Tolerance && point.SecondParameter <= Tolerance
                    || i == 0 && j == curves.Count - 1 && point.FirstParameter <= Tolerance && point.SecondParameter >= 1d - Tolerance))) return false;
            }
        }
        return Math.Abs(xTravel - 2d * (max - min)) <= Tolerance;
    }

    private static (double From, double To) ArcRange(LineArcCircularArc2D arc)
    {
        var to = arc.StartAngleRadians + arc.SweepAngleRadians;
        var lower = Math.Min(arc.StartAngleRadians, to);
        var upper = Math.Max(arc.StartAngleRadians, to);
        if (Math.Ceiling((lower + Tolerance) / Math.PI) * Math.PI < upper - Tolerance)
            return (double.NaN, double.NaN);
        return (arc.Center.X + arc.Radius * Math.Cos(arc.StartAngleRadians), arc.Center.X + arc.Radius * Math.Cos(to));
    }
}
