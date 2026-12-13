using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Holes")]
public sealed class BoxHoleRouteTests
{
    // Geometry alone cannot tell us whether a legacy fallback saved the build.
    internal static FirmamentStepExportResult RequireCompose(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var result = built.Value;
        Assert.Contains(FirmamentBuildAndExport.BoxAsComposeProvenance, result.RuntimeCorrespondence!.ProvenanceChain);
        return result;
    }

    [Theory]
    [InlineData("Shaft", "", "ThroughAll")]
    [InlineData("Counterbore", "counterboreDiameter: 10mm; counterboreDepth: 3mm;", "ThroughAll")]
    [InlineData("Countersink", "countersinkDiameter: 10mm; countersinkAngle: 90deg;", "ThroughAll")]
    [InlineData("Shaft", "", "Blind(3mm)")]
    public void BottomEntryKeepsTheAuthoredXYAndDrillsUp(string variant, string recess, string end)
    {
        var built = RequireCompose($$"""
            Model Plate { units: mm
              Box Stock { size: [50mm, 40mm, 12mm] }
              Modify Stock { Hole<{{variant}}> Bore {
                on: -Z; center: Point2(2mm, 5mm); diameter: 4mm; {{recess}} end: {{end}}
              } }
            }
            """);
        Assert.True(Step242Importer.ImportBody(built.StepText).IsSuccess);
        Assert.Contains(built.MaterializedFeatures!, h => h.Name == "Bore" && h.Kind == "Hole");
        var topology = built.RuntimeCorrespondence!.Descendants;
        if (end == "ThroughAll")
        {
            var hole = Assert.Single(FirmamentHoleMeasurement.MeasureAll(built));
            Assert.Equal([2d, 5d, 0d], hole.EntryMm);
            Assert.Equal([2d, 5d, 12d], hole.ExitMm);
            Assert.Equal(4d, hole.DiameterMm, 8);
            if (variant == "Counterbore") Assert.Equal(3d, hole.CounterboreDepthMm);
            if (variant == "Countersink") Assert.Equal(3d, hole.CountersinkDepthMm!.Value, 8);
        }
        else
        {
            var tip = Assert.Single(topology, d => d.Role == SemanticTopologyRole.HoleTipVertex);
            Assert.True(built.RuntimeBody!.TryGetVertexPoint(tip.Vertex!.Value, out var point));
            Assert.Equal(2d, point.X, 8);
            Assert.Equal(5d, point.Y, 8);
            Assert.Equal(3 + 2 / Math.Tan(59 * Math.PI / 180), point.Z, 8);
            Assert.DoesNotContain(topology, d => d.Role == SemanticTopologyRole.HoleExitLoop);
        }
    }

    [Fact]
    public void BottomFlatBlindStopsAtTheFloorWithoutAnExitOrTip()
    {
        var built = RequireCompose("""
            Model Plate { units: mm
              Box Stock { size: [50mm, 40mm, 12mm] }
              Modify Stock { Hole<Shaft> Seat {
                on: -Z; center: Point2(2mm, 5mm); diameter: 4mm; end: Blind(3mm); termination: Flat
              } }
            }
            """);
        var roles = built.RuntimeCorrespondence!.Descendants;
        Assert.Single(roles, d => d.Role == SemanticTopologyRole.HoleEntryLoop);
        Assert.DoesNotContain(roles, d => d.Role is SemanticTopologyRole.HoleExitLoop or SemanticTopologyRole.HoleTipVertex);
        var body = Step242Importer.ImportBody(built.StepText).Value;
        var levels = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var point) ? point.Z : double.NaN);
        Assert.Equal([0d, 3d, 12d], levels.Distinct().Order().ToArray());
    }

    [Theory]
    [InlineData(3, 3, "clearance")]
    [InlineData(15, 11, "BlindHoleBreakthrough")]
    [InlineData(15, 3, null)]
    public void BottomDrillChecksTheTipAndTheExistingTopHole(int x, int depth, string? refusal)
    {
        var source = $$"""
            Model Plate { units: mm
              Box Stock { size: [50mm, 40mm, 12mm] }
              Modify Stock {
                Hole<Shaft> Mount { on: +Z; center: Point2(0mm, 3mm); diameter: 4mm; end: ThroughAll }
                Hole<Shaft> Bore { on: -Z; center: Point2({{x}}mm, 3mm); diameter: 4mm; end: Blind({{depth}}mm) }
              }
            }
            """;
        if (refusal is null)
        {
            var built = RequireCompose(source);
            Assert.Equal(2, built.MaterializedFeatures!.Count(h => h.Kind == "Hole"));
            Assert.True(Step242Importer.ImportBody(built.StepText).IsSuccess);
            return;
        }
        var failed = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(failed.IsSuccess);
        Assert.Contains(failed.Diagnostics, d => d.Message.Contains(refusal, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("cross-drilled-cube")]
    [InlineData("plate-cross-drilled-through-its-holes")]
    public void CrossDrillingUsesBoundaryComposeDirectly(string fixture)
    {
        var source = FirmamentCorpusHarness.ReadFixtureText($"fixtures/Regression/Boolean/BrepBench/{fixture}.firmament");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        Assert.Equal("boundary-compose-cross-drill", built.Value.ExportedBodyCategory);
        Assert.Contains("CrossDrilledBox", built.Value.RuntimeCorrespondence!.ProvenanceChain);
        Assert.NotEmpty(built.Value.Features!);
        Assert.All(built.Value.Features!, h => Assert.Equal("BoundaryCompose", h.MaterializationRoute));
    }
}
