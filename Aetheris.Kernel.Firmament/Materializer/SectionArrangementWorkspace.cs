namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// Conditions nominal rectilinear and circular sections before arrangement.
/// A power-of-two change of units preserves their analytic supports and
/// coordinates. Section heights stay in model units throughout.
/// </summary>
internal static class SectionArrangementWorkspace
{
    internal static double ChooseScale(IEnumerable<ResolvedProfile2D> profiles)
    {
        var curves = profiles.SelectMany(profile => profile.Loops)
            .SelectMany(loop => loop.Segments).Select(segment => segment.Geometry).ToArray();
        if (curves.Length == 0) return 1d;
        var resolution = double.PositiveInfinity;
        double extent;
        if (curves.All(curve => curve is LineArcLineSegment2D line
            && (line.Start.X == line.End.X || line.Start.Y == line.End.Y)))
        {
            var points = curves.Cast<LineArcLineSegment2D>().SelectMany(line => new[] { line.Start, line.End }).ToArray();
            extent = points.Max(point => Math.Max(Math.Abs(point.X), Math.Abs(point.Y)));
            var floor = CoordinateRoundoff(extent);
            resolution = Math.Min(Spacing(points.Select(point => point.X), floor), Spacing(points.Select(point => point.Y), floor));
        }
        else if (curves.All(curve => curve is LineArcFullCircle2D))
        {
            var circles = curves.Cast<LineArcFullCircle2D>().Distinct().ToArray();
            extent = circles.Max(circle => Math.Max(Math.Abs(circle.Center.X), Math.Abs(circle.Center.Y)) + circle.Radius);
            var floor = CoordinateRoundoff(extent);
            resolution = circles.Min(circle => circle.Radius);
            foreach (var circle in circles)
            foreach (var other in circles.Where(other => other != circle))
            {
                // Circle boundaries are split at their cardinal points by
                // the arrangement. Retain the clearance of those points
                // from the other support, including near a split intersection.
                (double X, double Y)[] cardinals =
                [
                    (circle.Center.X + circle.Radius, circle.Center.Y), (circle.Center.X - circle.Radius, circle.Center.Y),
                    (circle.Center.X, circle.Center.Y + circle.Radius), (circle.Center.X, circle.Center.Y - circle.Radius)
                ];
                foreach (var point in cardinals)
                {
                    var clearance = Math.Abs(double.Hypot(point.X - other.Center.X, point.Y - other.Center.Y) - other.Radius);
                    if (clearance > floor) resolution = Math.Min(resolution, clearance);
                }
            }
        }
        else return 1d;

        // Leave a margin around the arrangement's side probes and topology
        // buckets. Bound the workspace so its integer coordinate keys fit.
        var desired = Math.Min(64d * ProfileArrangementBuilder.SideSample / resolution, 1e11 / extent);
        return desired > 1d && double.IsFinite(desired) ? Math.ScaleB(1d, Math.ILogB(desired)) : 1d;
    }

    private static double CoordinateRoundoff(double extent) => 16d * 2.220446049250313e-16 * extent;

    private static double Spacing(IEnumerable<double> values, double floor)
    {
        var ordered = values.Distinct().Order().ToArray();
        return ordered.Zip(ordered.Skip(1), (a, b) => b - a)
            .Where(gap => gap > floor).DefaultIfEmpty(double.PositiveInfinity).Min();
    }

    internal static ResolvedProfile2D Scale(ResolvedProfile2D profile, double factor) => profile with
    {
        Loops = profile.Loops.Select(loop => loop with
        {
            Segments = loop.Segments.Select(segment => segment with { Geometry = Scale(segment.Geometry, factor) }).ToArray()
        }).ToArray()
    };

    internal static PrismaticSectionRegion Scale(PrismaticSectionRegion region, double factor) => region with
    {
        Outer = Scale(region.Outer, factor),
        Holes = region.Holes.Select(hole => Scale(hole, factor)).ToArray()
    };

    internal static ProfileArrangement2D Scale(ProfileArrangement2D arrangement, double factor)
    {
        ArrangementSourceCurve2D Source(ArrangementSourceCurve2D curve) => curve with { Geometry = Scale(curve.Geometry, factor) };
        ArrangementFragment2D Fragment(ArrangementFragment2D fragment) => fragment with
        {
            Source = Source(fragment.Source),
            Geometry = Scale(fragment.Geometry, factor)
        };
        return arrangement with
        {
            SourceCurves = arrangement.SourceCurves.Select(Source).ToArray(),
            IntersectionVertices = arrangement.IntersectionVertices.Select(vertex =>
                vertex with { Position = (vertex.Position.X * factor, vertex.Position.Y * factor) }).ToArray(),
            AtomicFragments = arrangement.AtomicFragments.Select(Fragment).ToArray(),
            ResultLoops = arrangement.ResultLoops.Select(loop => loop with
            {
                Fragments = loop.Fragments.Select(Fragment).ToArray(),
                SignedArea = loop.SignedArea * factor * factor,
                Perimeter = loop.Perimeter * factor
            }).ToArray()
        };
    }

    private static LineArcProfileCurve2D Scale(LineArcProfileCurve2D curve, double factor)
    {
        (double X, double Y) Point((double X, double Y) point) => (point.X * factor, point.Y * factor);
        return curve switch
        {
            LineArcLineSegment2D line => new LineArcLineSegment2D(Point(line.Start), Point(line.End)),
            LineArcCircularArc2D arc => arc with { Center = Point(arc.Center), Radius = arc.Radius * factor },
            LineArcFullCircle2D circle => circle with { Center = Point(circle.Center), Radius = circle.Radius * factor },
            _ => throw new NotSupportedException("Section workspace accepts rectilinear and circular supports.")
        };
    }
}
