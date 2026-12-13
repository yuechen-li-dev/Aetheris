using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>
/// A 50 x 30 x 12 plate with a 12 mm through hole slid toward the +X edge. The sweep walks through every state a boolean
/// kernel finds hard - a thin wall, a 0.1 mm sliver, exact tangency, a hairline breakout and a clean notch - using the
/// most ordinary edit in mechanical design. Both authoring routes must agree, and must agree with the analytic volume.
/// </summary>
[Trait("Suite", "Holes")]
public sealed class EdgeHoleBreakoutTests
{
    private const double HoleRadius = 6d;
    private const double HalfLength = 25d;

    public static TheoryData<double> NonDegenerateOffsets => new() { 0d, 12d, 18d, 18.9d, 19.1d, 22d };

    [Theory]
    [MemberData(nameof(NonDegenerateOffsets))]
    public void SemanticHole_BuildsAtEveryNonDegenerateOffset_AndMatchesTheAnalyticVolume(double x)
        => AssertBuildsWithAnalyticVolume(SemanticHoleSource(x), x, relativeTolerance: 2e-3);

    [Theory]
    [MemberData(nameof(NonDegenerateOffsets))]
    public void ComposeRemove_BuildsAtEveryNonDegenerateOffset_AndMatchesTheAnalyticVolume(double x)
        => AssertBuildsWithAnalyticVolume(ComposeSource(x), x, relativeTolerance: 1e-4);

    /// <summary>
    /// Tangency is rejected on purpose: the wall there has zero thickness along a line, which is neither machinable nor a
    /// manifold solid. What is tested is that the rejection says so in the author's terms and gives the threshold.
    /// </summary>
    [Fact]
    public void SemanticHole_ExactTangency_IsRejectedWithTheThresholdInTheAuthorsTerms()
    {
        var build = FirmamentBuildAndExport.CompileSource(SemanticHoleSource(19d));

        Assert.False(build.IsSuccess);
        var error = Assert.Single(build.Diagnostics, d => d.Severity == KernelDiagnosticSeverity.Error);
        Assert.Contains("exactly tangent to the +X face", error.Message, StringComparison.Ordinal);
        Assert.Contains("Put Center X below 19mm to keep a wall on that side, or above it to cut through the +X face.", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ComposeRemove_ExactTangency_NamesTheZeroWidthPointInsteadOfAnEmptyStack()
    {
        var build = FirmamentBuildAndExport.CompileSource(ComposeSource(19d));

        Assert.False(build.IsSuccess);
        Assert.Contains(build.Diagnostics, d => d.Message.Contains("two boundaries touch only at the point (25, 0)", StringComparison.Ordinal));
        Assert.DoesNotContain(build.Diagnostics, d => d.Message.Contains("compose-no-material-slabs", StringComparison.Ordinal));
    }

    /// <summary>
    /// The planners narrate their route before stating why they stopped. Only the cause is an error; the narration used
    /// to be reported as errors too, which put "planner started" above the reason. A countersunk hole breaking out is a
    /// deterministic narrate-then-fail case: the breakout route announces itself, then rejects the conical entry.
    /// </summary>
    [Fact]
    public void SemanticHoleFailure_ReportsOnlyTheCauseAsAnError()
    {
        var source = SemanticHoleSource(22d)
            .Replace("Hole<Shaft>", "Hole<Countersink>", StringComparison.Ordinal)
            .Replace("Diameter: 12mm", "Diameter: 12mm\n                    CountersinkDiameter: 16mm\n                    CountersinkAngle: 90deg", StringComparison.Ordinal);

        var build = FirmamentBuildAndExport.CompileSource(source);

        Assert.False(build.IsSuccess);
        var error = Assert.Single(build.Diagnostics, d => d.Severity == KernelDiagnosticSeverity.Error);
        Assert.Contains("countersink is conical", error.Message, StringComparison.Ordinal);
        Assert.Contains(build.Diagnostics, d => d.Severity == KernelDiagnosticSeverity.Info && d.Message.StartsWith("hole-breakout:", StringComparison.Ordinal));
    }

    /// <summary>
    /// The arrangement bug behind the breakout failure: a clockwise arc starting at or beyond pi reported points on its
    /// own lower half as off the arc, because the angle was wrapped in only one direction.
    /// </summary>
    [Fact]
    public void ClockwiseArcStartingPastPi_StillReportsItsOwnPoints()
    {
        // Lower-left quarter of a unit circle, traversed clockwise from 3pi/2 to pi.
        var arc = new LineArcCircularArc2D((0d, 0d), 1d, 3d * Math.PI / 2d, -Math.PI / 2d);
        var chord = new LineArcLineSegment2D((-2d, -Math.Sqrt(0.5d)), (0d, -Math.Sqrt(0.5d)));

        var hit = Assert.Single(ProfileArrangementBuilder.IntersectBounded(chord, arc).Intersections);

        Assert.Equal(-Math.Sqrt(0.5d), hit.Point.X, 12);
        Assert.Equal(0.5d, hit.SecondParameter, 12);
    }

    [Theory]
    [InlineData("+Z", 18, 9)]
    [InlineData("-Z", 18, 3)]
    [InlineData("+Z", 22, 9)]
    [InlineData("-Z", -22, 3)]
    public void CounterboreBreakoutChecksBothDiscsAndKeepsTheShoulderOnTheEntrySide(string entry, int x, int shoulder)
    {
        var source = CounterboreSource(x).Replace("On: +Z", $"On: {entry}");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics));
        Assert.Equal("PrismaticSectionStack/Remove", Assert.Single(built.Value.Features!).MaterializationRoute);
        var body = Step242Importer.ImportBody(built.Value.StepText).Value;
        var mass = BrepMassProperties.Evaluate(body);
        Assert.True(mass.IsEnclosed);
        Assert.True(mass.IsOrientationConsistent);
        var wall = HalfLength - Math.Abs(x);
        double ClippedArea(double r) => Math.PI * r * r - (wall >= r ? 0 :
            r * r * Math.Acos(wall / r) - wall * Math.Sqrt(r * r - wall * wall));
        var expected = 50 * 30 * 12 - 9 * ClippedArea(6) - 3 * ClippedArea(8);
        Assert.InRange(Math.Abs(mass.AbsoluteVolume - expected) / expected, 0, 1e-4);
        Assert.Contains(body.Topology.Vertices, v => body.TryGetVertexPoint(v.Id, out var p) && Math.Abs(p.Z - shoulder) < 1e-8);
    }

    [Fact]
    public void OpenShaftDiameterNamesEveryClippedPatchAndNoOtherWall()
    {
        var source = CounterboreSource(22).Replace("Point2(22mm, 0mm)", "Point2(22mm, 12mm)")
            .Replace("Hole<Counterbore>", """
                Hole<Shaft> Pilot { on: +Z; center: Point2(-10mm, 0mm); diameter: 4mm; end: ThroughAll }
                Hole<Counterbore>
                """);
        source = source.Insert(source.LastIndexOf('}'), " Pmi { HoleDiameter Size { target: Bolt value: 12mm } }\n");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics));
        var body = Step242Importer.ImportBody(built.Value.StepText).Value;
        var size = Assert.Single(Step242SemanticPmiInspector.Inspect(built.Value.StepText).Items, p => p.Kind == "Diameter");
        Assert.Equal(12, size.Value);
        var shaft = body.Bindings.FaceBindings.Where(binding => body.GetFaceSurface(binding.FaceId).Cylinder?.Radius == 6)
            .Select(binding => binding.SourceStepEntityId!.Value).Order().ToArray();
        Assert.True(shaft.Length > 1);
        Assert.Equal(shaft, size.GeometricFaceEntityIds.Order().ToArray());
        Assert.Contains(body.Geometry.Surfaces, s => s.Value.Cylinder?.Radius == 2);
        Assert.Contains(body.Geometry.Surfaces, s => s.Value.Cylinder?.Radius == 8);
    }

    [Theory]
    [InlineData(17, "Put Center X below 17mm")]
    [InlineData(-17, "Put Center X above -17mm")]
    [InlineData(19, "Put Center X below 19mm")]
    [InlineData(32, "does not overlap")]
    public void BothShaftAndRecessMustAvoidZeroThickness(int x, string action)
    {
        var result = FirmamentBuildAndExport.CompileSource(CounterboreSource(x));
        Assert.False(result.IsSuccess);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == KernelDiagnosticSeverity.Error);
        Assert.Contains(action, error.Message);
        Assert.NotNull(error.SourceSpan);
    }

    [Fact]
    public void BlindBreakoutCannotBeClampedIntoAThroughCut()
    {
        var source = SemanticHoleSource(22).Replace("ThroughAll", "Blind(12mm); Termination: Flat");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("below 12 mm or choose ThroughAll") && d.SourceSpan is not null);
    }

    private static string CounterboreSource(double x) => SemanticHoleSource(x)
        .Replace("Hole<Shaft>", "Hole<Counterbore>")
        .Replace("Diameter: 12mm", "Diameter: 12mm; CounterboreDiameter: 16mm; CounterboreDepth: 3mm");

    private static void AssertBuildsWithAnalyticVolume(string source, double x, double relativeTolerance)
    {
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join(" | ", build.Diagnostics.Select(d => d.Message)));

        // Measure the exported STEP, not the in-process body: the claim is about what leaves the kernel.
        var reimport = Step242Importer.ImportBody(build.Value.StepText);
        Assert.True(reimport.IsSuccess, string.Join(" | ", reimport.Diagnostics.Select(d => d.Message)));
        var mass = BrepMassProperties.Evaluate(reimport.Value);
        Assert.True(mass.IsEnclosed, string.Join("; ", mass.Diagnostics));
        Assert.True(mass.IsOrientationConsistent, string.Join("; ", mass.Diagnostics));

        var expected = AnalyticVolume(x);
        Assert.InRange(Math.Abs(mass.AbsoluteVolume - expected) / expected, 0d, relativeTolerance);
    }

    private static double AnalyticVolume(double x)
    {
        var wall = HalfLength - x;
        var area = Math.PI * HoleRadius * HoleRadius;
        if (wall < HoleRadius)
            area -= HoleRadius * HoleRadius * Math.Acos(wall / HoleRadius) - wall * Math.Sqrt(HoleRadius * HoleRadius - wall * wall);
        return 50d * 30d * 12d - area * 12d;
    }

    private static string Mm(double value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + "mm";

    private static string SemanticHoleSource(double x) => $$"""
        Model EdgeClearancePlate {
            Units: mm

            Box Plate { Size: [50mm, 30mm, 12mm] }
            Modify Plate {
                Hole<Shaft> Bolt {
                    On: +Z
                    Center: Point2({{Mm(x)}}, 0mm)
                    Diameter: 12mm
                    End: ThroughAll
                }
            }
        }
        """;

    private static string ComposeSource(double x) => $$"""
        Model EdgeClearancePlate {
            Units: mm
            Concept Struct Layout On XY {
                Rect2 Stock { Center: [0mm, 0mm]; Size: [50mm, 30mm] }
                Point2 C { Position: [{{Mm(x)}}, 0mm] }
                Circle2 Bore { Center: C; Radius: 6mm }
            }
            Profile PlateProfile Using Layout { Loop Outer {
                Stock.Bottom
                |> Stock.Right
                |> Stock.Top
                |> Stock.Left
                |> Close
            } }
            Profile BoltProfile Using Layout { Loop Outer {
                Bore |> TraceLoop
            } }
            Struct Plate { Compose Body {
                Base Stock { Profile: PlateProfile; From: 0mm; To: 12mm; Role: Stock }
                Remove Bolt { Profile: BoltProfile; From: 0mm; To: 12mm; Role: Relief }
            } }
        }
        """;
}
