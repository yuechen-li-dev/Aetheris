using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Visualization;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Distances from hole to hole and from an inner face, and the radii of a Profile's own corners.</summary>
[Trait("Suite", "Pmi")]
public sealed class PlacementPmiTests
{
    // Holes at (10, 10) and (50, 40): 40 across, 30 up, 50 straight. The step's wall is at x = 60.
    private static string Part(string pmi) => $$"""
        Template<gap: Length = 40mm tol 0.1mm, r: Length = 5mm tol 0.2mm>
        Model LocF {
            units: mm
            Concept Struct V on XY { Polygon2 E { points: [[0mm, 0mm], [80mm, 0mm], [80mm, 30mm], [60mm, 30mm], [60mm, 50mm], [0mm, 50mm]] } }
            Profile Outline using V {
                Loop Outer { E.Vertex0_Vertex1 as Bottom |> E.Vertex1_Vertex2 as Right |> Round(r) as RC |> E.Vertex2_Vertex3 as Shelf |> E.Vertex3_Vertex4 as Step |> E.Vertex4_Vertex5 as Top |> Round(r) as TC |> E.Vertex5_Vertex0 as Left |> Round(2mm) as LC |> Close }
            }
            Compose Body {
                Base Plate { profile: Outline; from: 0mm; to: 10mm; role: Stock }
                Hole<Shaft> A { on: +Z; center: [10mm, 10mm]; diameter: 6mm; end: ThroughAll }
                Hole<Shaft> B { on: +Z; center: [10mm + gap, 40mm]; diameter: 6mm; end: ThroughAll }
            }
            Pmi { {{pmi}} }
        }
        Model Loc = LocF<>
        """;
    private const string General = "GeneralTolerance { policy: Standard.Tolerances.ISO2768m } ";
    private const string Step = "face(Body.Side(\"profile:Outline.Outer.Step\"))";
    private static FirmamentStepExportResult Build(string pmi)
    {
        var built = FirmamentBuildAndExport.CompileSource(Part(pmi)); Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message))); return built.Value;
    }

    [Theory]
    [InlineData("Location L { origin: A to: B along: X dimension: gap }", 40, 0.1)]
    [InlineData("Location L { origin: B to: A along: Y }", 30, 0.2)]
    [InlineData("Location L { origin: A to: B }", 50, 0.3)]
    [InlineData("Location L { origin: " + Step + " to: B }", 10, 0.2)]
    [InlineData("Location L { origin: B to: " + Step + " }", 10, 0.2)]
    [InlineData("Dimension L { target: [Outline.RC.Radius, Outline.TC.Radius] dimension: r }", 5, 0.2)]
    [InlineData("Dimension L { target: Outline.LC.Radius }", 2, 0.2)]
    public void TheCompilerMeasuresTheFinishedPart(string record, double value, double tolerance)
    {
        var item = Assert.Single(Step242SemanticPmiInspector.Inspect(Build(General + record).StepText).Items, i => (i.AuthoredName ?? i.Name) == "L");
        Assert.Equal((value, tolerance), (item.Value!.Value, item.TolerancePlus!.Value));
        Assert.True(item.GeometricFaceEntityIds.Count >= (record.StartsWith("Location") ? 2 : 1));
    }

    [Fact]
    public void AnotherProgramCanTellWhichWayADistanceRuns()
    {
        var step = Build(General + "Location Across { origin: A to: B along: X } Location Exact { origin: A to: B along: Y basic: true } Location Straight { origin: A to: B }").StepText;
        // CAx-IF: the x axis of an 'orientation' placement beside the value. The straight distance needs none.
        var ways = step.Split('\n').Where(l => l.Contains("AXIS2_PLACEMENT_3D('orientation'")).Select(l => l[(l.LastIndexOf('#') + 1)..l.LastIndexOf(')')]).ToArray();
        Assert.Equal(["(1,0,0)", "(0,1,0)"], ways.Select(id => step.Split('\n').Single(l => l.StartsWith($"#{id}=")).Split("$,")[1].Split(");")[0]));
        Assert.Single(step.Split('\n'), l => l.Contains("DESCRIPTIVE_REPRESENTATION_ITEM('dimensional note','theoretical')"));
    }

    [Fact]
    public void EachEndAndEachCornerIsAPlaceToInspectAndACalloutToRead()
    {
        var part = Build(General + $"Location Across {{ origin: A to: B along: X }} Location Inner {{ origin: {Step} to: B }} Location Edge {{ origin: face(-X) to: A }} Dimension Corners {{ target: [Outline.RC.Radius, Outline.TC.Radius] }}");
        var plan = CharacteristicPlan.From(part)!;
        Assert.All(plan.Items, i => Assert.Null(i.Review));
        Assert.Equal(["Outline.RC", "Outline.TC"], plan.Items.Single(i => i.Item.Name == "Corners").Sites.Select(s => s.Target));
        var shown = PmiDisplayProjection.FromStep(part.StepText);
        foreach (var (name, text) in new[] { ("Across", "40 ±0.3"), ("Inner", "10 ±0.2"), ("Edge", "10 ±0.2"), ("Corners", "R5 ±0.5") })
            Assert.Contains(text, Assert.Single(shown, a => a.Name.Contains(name)).Text);
    }

    /// <summary>ISO 2768-1 gives external radii its table for broken edges. The corners of an opening are sizes.</summary>
    [Fact]
    public void ACornerOfThePartAndACornerOfAPocketHaveDifferentGeneralTolerances()
    {
        var source = Part(General + "Dimension Corner { target: Outline.LC.Radius } Dimension Mouth { target: well.Radius } Dimension Post { target: post.Radius }")
            .Replace("Hole<Shaft> A {", "Pocket well { on: +Z; profile: Well; depth: 3mm } Boss post { on: +Z; profile: Post; height: 4mm } Hole<Shaft> A {")
            .Replace("Compose Body {", "Profile Well = RoundedRect2 { center: [30mm, 15mm]; size: [16mm, 10mm]; radius: 2mm }\n Profile Post = RoundedRect2 { center: [18mm, 38mm]; size: [16mm, 10mm]; radius: 2mm }\n Compose Body {");
        var built = FirmamentBuildAndExport.CompileSource(source); Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var rows = built.Value.DimensionalRequirements!.ToDictionary(r => r.Name);
        Assert.Equal((0.2, 0.1, 0.2), (rows["Corner"].Plus, rows["Mouth"].Plus, rows["Post"].Plus));
        Assert.Equal("externalRadius", rows["Corner"].Rule);
    }

    [Theory]
    [InlineData("Location L { origin: A to: Missing }", "'Missing' is not a hole")]
    [InlineData("Location L { origin: face(-X) to: face(+X) }", "Between two faces, use Distance")]
    [InlineData("Location L { origin: A to: A }", "are the same")]
    [InlineData("Location L { origin: A to: B along: W }", "along is X, Y or Z")]
    [InlineData("Location L { origin: " + Step + " to: B along: X }", "Remove along")]
    [InlineData("Location L { origin: A to: B along: Z }", "do not both run square to Z")]
    [InlineData("Dimension L { target: Outline.Step.Radius }", "is not a round segment")]
    [InlineData("Dimension L { target: Outline.Nowhere.Radius }", "names no segment")]
    [InlineData("Dimension L { target: [Outline.RC.Radius, Outline.LC.Radius] }", "the segments differ")]
    public void WhatCannotBeMeasuredIsRefusedWithAReason(string record, string reason)
    {
        var built = FirmamentBuildAndExport.CompileSource(Part(General + record));
        Assert.False(built.IsSuccess); Assert.Contains(built.Diagnostics, d => d.Message.Contains(reason));
    }
}
