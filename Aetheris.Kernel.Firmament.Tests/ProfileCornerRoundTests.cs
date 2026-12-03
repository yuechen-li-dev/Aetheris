using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>`|> Round(r)` geometry: the arc is tangent to both trimmed neighbours and joins them continuously.</summary>
[Trait("Suite", "EdgeFinish")]
public sealed class ProfileCornerRoundTests
{
    public static TheoryData<string, LineArcProfileCurve2D, LineArcProfileCurve2D, double> Corners() => new()
    {
        // Convex and concave line corners, at right and oblique angles.
        { "line-line convex", new LineArcLineSegment2D((-20, 0), (0, 0)), new LineArcLineSegment2D((0, 0), (0, 20)), 3 },
        { "line-line concave", new LineArcLineSegment2D((-20, 0), (0, 0)), new LineArcLineSegment2D((0, 0), (0, -20)), 3 },
        { "line-line oblique", new LineArcLineSegment2D((-20, 0), (0, 0)), new LineArcLineSegment2D((0, 0), (10, 15)), 2 },
        // A line into a clockwise arc whose start tangent turns left of the line.
        { "line-arc", new LineArcLineSegment2D((-20, 0), (0, 0)), new LineArcCircularArc2D((10, 0), 10, Math.PI, -Math.PI / 2), 2 },
        // A counter-clockwise arc into a line leaving it at a corner.
        { "arc-line", new LineArcCircularArc2D((0, 10), 10, -Math.PI / 2, Math.PI / 4), new LineArcLineSegment2D((10 * Math.Sin(Math.PI / 4), 10 - 10 * Math.Cos(Math.PI / 4)), (20, 20)), 1 },
        // Two arcs meeting at a corner.
        { "arc-arc", new LineArcCircularArc2D((0, 10), 10, -Math.PI / 2, Math.PI / 3), new LineArcCircularArc2D((10 * Math.Sin(Math.PI / 3) + 8, 10 - 10 * Math.Cos(Math.PI / 3)), 8, Math.PI, -Math.PI / 3), 1 },
    };

    [Theory]
    [MemberData(nameof(Corners))]
    public void RoundIsTangentAndContinuous(string name, LineArcProfileCurve2D previous, LineArcProfileCurve2D next, double radius)
    {
        var result = ProfileCornerRound.TryRound(previous, next, radius, out var failure);
        Assert.True(result is not null, $"{name}: {failure}");
        Assert.Equal(radius, result.Arc.Radius, 12);
        AssertJoin(Assert.IsAssignableFrom<LineArcProfileCurve2D>(result.Previous), result.Arc, name + " entry");
        AssertJoin(result.Arc, Assert.IsAssignableFrom<LineArcProfileCurve2D>(result.Next), name + " exit");
        // The centre is exactly one radius from both neighbours' carriers.
        Assert.Equal(radius, CarrierDistance(previous, result.Arc.Center), 9);
        Assert.Equal(radius, CarrierDistance(next, result.Arc.Center), 9);
        // A round replaces a corner, so it turns by less than a half circle.
        Assert.InRange(Math.Abs(result.Arc.SweepAngleRadians), 1e-6, Math.PI);
    }

    [Fact]
    public void TangentJunctionsAndOversizedRadiiAreRefused()
    {
        var line = new LineArcLineSegment2D((-20, 0), (0, 0));
        Assert.Null(ProfileCornerRound.TryRound(line, new LineArcLineSegment2D((0, 0), (20, 0)), 2, out var straight));
        Assert.Contains("tangentially", straight);
        Assert.Null(ProfileCornerRound.TryRound(line, new LineArcLineSegment2D((0, 0), (0, 5)), 8, out var large));
        Assert.Contains("too large", large);
        Assert.Null(ProfileCornerRound.TryRound(line, new LineArcLineSegment2D((1, 0), (1, 5)), 1, out var apart));
        Assert.Contains("do not meet", apart);
    }

    [Fact]
    public void TracedPolygonCanInsetAndRoundItsEntireLoop()
    {
        const string source = """
            Model RoundedInset {
                units: mm
                Polygon2 Stock { points: [[0mm, 0mm], [40mm, 0mm], [40mm, 15mm], [30mm, 25mm], [0mm, 25mm]] }
                Profile Section { Loop Outer { Stock |> TraceLoop |> Inset(4mm) |> Round(2mm) } }
                Extrude Body { profile: Section; from: 0mm; to: 3mm }
            }
            """;
        var profile = ProfileAuthoringParser.ResolveNamedProfile(source, "Section", out var diagnostics);
        Assert.True(profile is not null, string.Join("\n", diagnostics));
        var loop = Assert.Single(profile.Loops);
        var arcs = loop.Segments.Select(s => s.Geometry).OfType<LineArcCircularArc2D>().ToArray();
        Assert.Equal(5, arcs.Length);
        Assert.All(arcs, arc => Assert.Equal(2, arc.Radius, 10));
        var lines = loop.Segments.Select(s => s.Geometry).OfType<LineArcLineSegment2D>().ToArray();
        Assert.Contains(lines, line => line.Start.Y == 4 && line.End.Y == 4);
        for (var i = 0; i < loop.Segments.Count; i++)
            AssertJoin(loop.Segments[i].Geometry, loop.Segments[(i + 1) % loop.Segments.Count].Geometry, $"corner {i}");

        var collapsed = FirmamentBuildAndExport.CompileSource(source.Replace("Inset(4mm)", "Inset(30mm)", StringComparison.Ordinal));
        Assert.False(collapsed.IsSuccess);
        Assert.Contains(collapsed.Diagnostics, diagnostic => diagnostic.Message.Contains("firmament-pipeline-inset-invalid", StringComparison.Ordinal));
    }

    [Fact]
    public void BoundedLineCircleDistinguishesTangentFromNearbySecant()
    {
        var line = new LineArcLineSegment2D((250, 400), (175, 530));
        var length = double.Hypot(75, 130);
        var tangentPoint = (X: 205d, Y: 478d);
        const double radius = 25;
        var normal = (X: 130 / length, Y: 75 / length);
        LineArcCircularArc2D ArcAt(double distance) => new(
            (tangentPoint.X + distance * normal.X, tangentPoint.Y + distance * normal.Y),
            radius, 0, 2 * Math.PI);
        Assert.True(Assert.Single(ProfileArrangementBuilder.IntersectBounded(line, ArcAt(radius)).Intersections).IsTangent);
        var secant = ProfileArrangementBuilder.IntersectBounded(line, ArcAt(radius - 1e-9)).Intersections;
        Assert.Equal(2, secant.Count);
        Assert.All(secant, hit => Assert.False(hit.IsTangent));
    }

    [Theory]
    [InlineData("Blank.Bottom |> Blank.Right as Short |> Round(5mm) as Corner |> Blank.Top |> Blank.Left")]
    [InlineData("Blank.Right as Short |> Blank.Top |> Blank.Left |> Blank.Bottom |> Round(5mm) as Corner")]
    public void TraceOmitsExactlyConsumedStraightSpan(string chain)
    {
        var source = $$"""
            Model ConsumedSpan {
                units: mm
                Concept Struct Layout on XY {
                    Rect2 Blank { center: [5mm, 2.5mm]; size: [10mm, 5mm] }
                }
                Profile Outline using Layout {
                    Loop Outer { {{chain}} |> Close }
                }
                Extrude Body { profile: Outline; from: 0mm; to: 1mm }
            }
            """;
        var profile = ProfileAuthoringParser.ResolveNamedProfile(source, "Outline", out var diagnostics);
        Assert.True(profile is not null, string.Join("\n", diagnostics));
        var loop = Assert.Single(profile.Loops);
        Assert.Equal(4, loop.Segments.Count);
        Assert.DoesNotContain(loop.Segments, segment => segment.Name == "Short");
        Assert.IsType<LineArcCircularArc2D>(Assert.Single(loop.Segments, segment => segment.Name == "Corner").Geometry);

        var oversized = source.Replace("Round(5mm)", "Round(5.001mm)", StringComparison.Ordinal);
        var refused = FirmamentBuildAndExport.CompileSource(oversized);
        Assert.False(refused.IsSuccess);
        Assert.Contains(refused.Diagnostics, diagnostic => diagnostic.Message.Contains("tangent point falls outside", StringComparison.Ordinal));
    }

    private static void AssertJoin(LineArcProfileCurve2D a, LineArcProfileCurve2D b, string where)
    {
        var (end, tangentA) = EndOf(a); var (start, tangentB) = StartOf(b);
        Assert.True(Math.Abs(end.X - start.X) < 1e-9 && Math.Abs(end.Y - start.Y) < 1e-9, $"{where}: gap {end} -> {start}");
        Assert.True(Math.Abs(tangentA.X * tangentB.Y - tangentA.Y * tangentB.X) < 1e-9 && tangentA.X * tangentB.X + tangentA.Y * tangentB.Y > 0, $"{where}: not tangent");
    }

    private static ((double X, double Y) Point, (double X, double Y) Tangent) StartOf(LineArcProfileCurve2D c) => c switch
    {
        LineArcLineSegment2D l => (l.Start, Unit(l.End.X - l.Start.X, l.End.Y - l.Start.Y)),
        LineArcCircularArc2D a => (Point(a, a.StartAngleRadians), Tangent(a, a.StartAngleRadians)),
        _ => throw new InvalidOperationException()
    };

    private static ((double X, double Y) Point, (double X, double Y) Tangent) EndOf(LineArcProfileCurve2D c) => c switch
    {
        LineArcLineSegment2D l => (l.End, Unit(l.End.X - l.Start.X, l.End.Y - l.Start.Y)),
        LineArcCircularArc2D a => (Point(a, a.StartAngleRadians + a.SweepAngleRadians), Tangent(a, a.StartAngleRadians + a.SweepAngleRadians)),
        _ => throw new InvalidOperationException()
    };

    private static double CarrierDistance(LineArcProfileCurve2D c, (double X, double Y) p) => c switch
    {
        LineArcLineSegment2D l => Math.Abs((l.End.X - l.Start.X) * (p.Y - l.Start.Y) - (l.End.Y - l.Start.Y) * (p.X - l.Start.X)) / Math.Sqrt(Math.Pow(l.End.X - l.Start.X, 2) + Math.Pow(l.End.Y - l.Start.Y, 2)),
        LineArcCircularArc2D a => Math.Abs(Math.Sqrt(Math.Pow(p.X - a.Center.X, 2) + Math.Pow(p.Y - a.Center.Y, 2)) - a.Radius),
        _ => throw new InvalidOperationException()
    };

    private static (double X, double Y) Point(LineArcCircularArc2D a, double t) => (a.Center.X + a.Radius * Math.Cos(t), a.Center.Y + a.Radius * Math.Sin(t));
    private static (double X, double Y) Tangent(LineArcCircularArc2D a, double t) => Unit(-Math.Sin(t) * Math.Sign(a.SweepAngleRadians), Math.Cos(t) * Math.Sign(a.SweepAngleRadians));
    private static (double X, double Y) Unit(double x, double y) { var l = Math.Sqrt(x * x + y * y); return (x / l, y / l); }
}
