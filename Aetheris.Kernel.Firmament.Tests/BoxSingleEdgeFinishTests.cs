using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Kernel.Firmament.Analysis;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "EdgeFinish")]
public sealed class BoxSingleEdgeFinishTests
{
    private const string Holes = """
        Hole<Shaft> CenterMount { on: +Z; center: [0mm, 0mm]; diameter: 8mm; end: ThroughAll }
        Hole<Countersink> Flush { on: +Z; center: [-10mm, -14mm]; diameter: 6mm; end: ThroughAll; countersinkDiameter: 8mm; countersinkAngle: 90deg }
        """;

    private static string Model(string features, string pmi = "") => $$"""
        Model Plate {
          Units: mm
          Box stock { size: [50mm, 40mm, 8mm] }
          {{(features.Length == 0 ? "" : "Modify stock {\n" + features + "\n}")}}
          {{pmi}}
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AllTwelveIntactEdgesAreSelectable(bool holes)
    {
        var built = Build(Model(holes ? Holes : ""));
        var selections = SingleEdgeFinishSelection.Index(built.RuntimeCorrespondence!);
        Assert.Equal(12, selections.Count);
        Assert.Equal(12, selections.Values.Select(edge => (edge.Face, edge.Target)).Distinct().Count());
        Assert.All(selections, selection =>
        {
            Assert.True(selection.Value.FilletSupported);
            Assert.True(built.RuntimeBody!.TryGetEdgeCurveGeometry(selection.Key, out var curve));
            Assert.Equal(CurveGeometryKind.Line3, curve!.Kind);
        });
    }

    public static IEnumerable<object[]> StockEdgeFinishes() =>
        from axes in new[] { "XY", "XZ", "YZ" }
        from first in new[] { "+", "-" }
        from second in new[] { "Plus", "Minus" }
        from kind in new[] { "Fillet", "Chamfer" }
        select new object[] { first + axes[0], "SharedEdge" + second + axes[1], kind };

    [Theory]
    [MemberData(nameof(StockEdgeFinishes))]
    public void SingleFinishRetainsThroughHolesInAllDirections(string face, string target, string kind)
    {
        var result = Build(Model(Holes + "\n" + Finish(face, target, kind, "1")));
        Assert.Equal("box-edges-through-holes", result.ExportedBodyCategory);
        Assert.Equal(["BoxEdgeFinish", "PlanarFaceThroughHole"], result.Combined!.OrderedStages);
        Assert.All(result.Features!, h => Assert.Equal("PlanarFaceThroughHole", h.MaterializationRoute));
        var measured = FirmamentHoleMeasurement.MeasureAll(result);
        Assert.Equal(2, measured.Count);
        var flush = Assert.Single(measured, h => h.Name == "Flush");
        Assert.Equal([-10d, -14d, 8d], flush.EntryMm);
        Assert.Equal([-10d, -14d, 0d], flush.ExitMm);
        Assert.Equal(1, flush.CountersinkDepthMm!.Value, 8);
        Assert.Equal(3, result.MaterializedFeatures!.Count);
        Assert.Contains(result.MaterializedFeatures, f => f.Kind == "EdgeFinish" && f.Name == "Edge");
        var imported = Step242Importer.ImportBody(result.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        Assert.True(BrepExportPreflight.Validate(imported.Value).IsValid);
        Assert.True(BrepMassProperties.Evaluate(imported.Value).IsEnclosed);
        Assert.Equal(10, imported.Value.Topology.Faces.Count());
        Assert.Single(imported.Value.Geometry.Surfaces, s => s.Value.Kind == SurfaceGeometryKind.Cone);
        Assert.Equal(kind == "Fillet" ? 3 : 2, imported.Value.Geometry.Surfaces.Count(s => s.Value.Kind == SurfaceGeometryKind.Cylinder));
        var replacement = Assert.Single(result.RuntimeCorrespondence!.Descendants, d => d.Role == SemanticTopologyRole.EdgeFinishReplacementFace);
        var surface = result.RuntimeBody!.GetFaceSurface(replacement.Face!.Value);
        var a = Normal(face[1], face[0] == '+' ? 1 : -1);
        var b = Normal(target[^1], target.Contains("Plus", StringComparison.Ordinal) ? 1 : -1);
        if (kind == "Fillet")
        {
            var cylinder = surface.Cylinder!.Value;
            Assert.Equal(1, cylinder.Radius, 9);
            Assert.Equal(0, cylinder.Axis.ToVector().Dot(a), 9);
            Assert.Equal(0, cylinder.Axis.ToVector().Dot(b), 9);
        }
        else
        {
            var normal = surface.Plane!.Value.Normal.ToVector();
            Assert.Equal(Math.Sqrt(.5), normal.Dot(a), 9);
            Assert.Equal(Math.Sqrt(.5), normal.Dot(b), 9);
        }
        Assert.Equal(7, SingleEdgeFinishSelection.Index(result.RuntimeCorrespondence).Count);
    }

    [Theory]
    [InlineData("Fillet", "3")]
    [InlineData("Fillet", "6")]
    [InlineData("Chamfer", "3")]
    public void FinishThatReachesRecessIsRefused(string kind, string size)
    {
        var product = FirmamentBuildAndExport.CompileSource(Model(Holes + "\n" + Finish("-Y", "SharedEdgePlusZ", kind, size)));
        Assert.False(product.IsSuccess);
        Assert.Contains(product.Diagnostics, d => d.Message.Contains("compose-face-hole:Flush:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("+X", 25, -4, 4, -25, -4, 4)]
    [InlineData("-X", -25, -4, 4, 25, -4, 4)]
    [InlineData("+Y", -4, 20, 4, -4, -20, 4)]
    [InlineData("-Y", -4, -20, 4, -4, 20, 4)]
    [InlineData("+Z", -4, 4, 8, -4, 4, 0)]
    [InlineData("-Z", -4, 4, 0, -4, 4, 8)]
    public void RecessOpensOnTheAuthoredFaceAndRetainsInspection(string face, double x, double y, double z,
        double endX, double endY, double endZ)
    {
        var source = Model($$"""
            Hole<Counterbore> Pilot {
                on: {{face}}; center: Point2(-4mm, 4mm); diameter: 3mm; end: ThroughAll
                counterboreDiameter: 5mm; counterboreDepth: 2mm
            }
            EdgeFinish<Fillet> Round { face: +X; target: SharedEdgePlusZ; radius: 1mm }
            """, "Pmi { HoleDiameter Size { target: Pilot value: 3mm } }");
        var built = Build(source);
        var hole = Assert.Single(FirmamentHoleMeasurement.MeasureAll(built));
        Assert.Equal([x, y, z], hole.EntryMm);
        Assert.Equal([endX, endY, endZ], hole.ExitMm);
        Assert.Equal(2, hole.CounterboreDepthMm!.Value, 8);
        Assert.Equal(5, hole.CounterboreDiameterMm!.Value, 8);
        var size = Assert.Single(Step242SemanticPmiInspector.Inspect(built.StepText).Items, i => i.Kind == "Diameter");
        Assert.Equal(3, size.Value);
        var shaft = Assert.Single(built.RuntimeCorrespondence!.Descendants, d => d.Role == SemanticTopologyRole.HoleWallFace);
        Assert.Equal(built.RuntimeStepFaceEntities![shaft.Face!.Value], Assert.Single(size.GeometricFaceEntityIds));
        var removed = Math.PI * (1.5 * 1.5 * hole.DepthMm + (2.5 * 2.5 - 1.5 * 1.5) * 2);
        Assert.Equal(removed, built.Combined!.HoleRemovedVolume, 8);
        Assert.Equal(50 * 40 * 8 - 40 * (1 - Math.PI / 4) - removed, built.Combined.FinalAnalyticVolume, 8);
    }

    [Fact]
    public void ABlindHoleCannotSilentlyBecomeThrough()
    {
        var source = Model("Hole<Shaft> Pilot { on: -Z; center: [0mm, 0mm]; diameter: 3mm; end: Blind(2mm) }\n"
            + Finish("+X", "SharedEdgePlusZ", "Chamfer", "1"));
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Pilot") && d.Message.Contains("ThroughAll") && d.SourceSpan is not null);
    }

    [Theory]
    [InlineData("X", "Y", 8)]
    [InlineData("X", "Z", 40)]
    [InlineData("Y", "Z", 50)]
    public void ParallelCornersRetainIndependentRadiiAndSelections(string a, string b, double length)
    {
        var source = "";
        int i = 0;
        double removed = 0;
        foreach (var sign in new[] { "+", "-" })
        foreach (var side in new[] { "Plus", "Minus" })
        {
            i++;
            source += "\n" + Finish(sign + a, "SharedEdge" + side + b, "Fillet", i.ToString()).Replace("Edge {", $"E{i} {{");
            removed += i * i * (1 - Math.PI / 4) * length;
            var result = Build(Model(source));
            Assert.Equal(new[] { 7, 4, 1, 0 }[i - 1], SingleEdgeFinishSelection.Index(result.RuntimeCorrespondence!).Count);
            if (i == 1) continue;
            Assert.Equal(16000 - removed, result.Combined!.FinalAnalyticVolume, 7);
            var faces = result.RuntimeCorrespondence!.Descendants.Where(d => d.Role == SemanticTopologyRole.EdgeFinishReplacementFace);
            Assert.Equal(i, faces.Count());
            foreach (var face in faces)
                Assert.Equal(double.Parse(face.SourceStableId[^1..]), result.RuntimeBody!.GetFaceSurface(face.Face!.Value).Cylinder!.Value.Radius, 8);
        }
    }

    [Fact]
    public void KeyTagKeepsHoleAndRefusesClippingOrOverlappingCorners()
    {
        var source = Model("""
            Hole<Shaft> Ring { On: face(+Z) Center: Point2(23mm, 0mm) Diameter: 5mm End: ThroughAll }
            EdgeFinish Right { Face: +X Target: SharedEdgePlusY Kind: Fillet Radius: 5mm }
            EdgeFinish Left { Face: -Y Target: SharedEdgePlusX Kind: Fillet Radius: 5mm }
            """).Replace("50mm, 40mm, 8mm", "60mm, 25mm, 4mm");
        var result = Build(source);
        Assert.Equal(4, SingleEdgeFinishSelection.Index(result.RuntimeCorrespondence!).Count);
        Assert.Single(FirmamentHoleMeasurement.MeasureAll(result));
        Assert.False(FirmamentBuildAndExport.CompileSource(source.Replace("5mm }", "14mm }")).IsSuccess);
        Assert.False(FirmamentBuildAndExport.CompileSource(source.Replace("-Y", "+Y")).IsSuccess);
        Assert.False(FirmamentBuildAndExport.CompileSource(source.Replace("23mm, 0mm", "27.4mm, 9.9mm")).IsSuccess);
    }

    // A 10 x 8 x 6 Box: edges that meet at a corner, a face's rim, and both together, each against its exact volume.
    [Theory]
    [InlineData("+X/PlusZ/Chamfer/1", 476d, 7)]
    [InlineData("+X/PlusZ/Chamfer/1 +Y/PlusZ/Chamfer/1", 471.33333333333333d, 8)]
    [InlineData("+X/PlusZ/Fillet/1 +Y/PlusZ/Fillet/1", 476.23303661835738d, 8)]
    [InlineData("+X/PlusZ/Fillet/1 +Y/PlusZ/Fillet/1 +X/PlusY/Fillet/1", 475.01696020694766d, 10)]
    [InlineData("+X/PlusZ/Fillet/1 -X/PlusZ/Chamfer/2", 462.28318530717945d, 8)]
    [InlineData("+X/Boundary/Chamfer/1", 467.33333333333333d, 10)]
    [InlineData("-X/Boundary/Chamfer/1", 467.33333333333333d, 10)]
    [InlineData("+Y/Boundary/Chamfer/1", 465.33333333333333d, 10)]
    [InlineData("-Y/Boundary/Chamfer/1", 465.33333333333333d, 10)]
    [InlineData("+Z/Boundary/Chamfer/1", 463.33333333333333d, 10)]
    [InlineData("-Z/Boundary/Chamfer/1", 463.33333333333333d, 10)]
    public void EdgesOfABoxFinishTogetherAndStandOnZeroZ(string finishes, double volume, int faces)
    {
        var source = string.Join("\n", finishes.Split(' ').Select((f, i) =>
        {
            var p = f.Split('/');
            return p[1] == "Boundary" ? Finish(p[0], "Boundary", p[2], p[3]).Replace("Edge {", $"E{i} {{")
                : Finish(p[0], "SharedEdge" + p[1], p[2], p[3]).Replace("Edge {", $"E{i} {{");
        }));
        var result = Build(Model(source).Replace("50mm, 40mm, 8mm", "10mm, 8mm, 6mm"));
        var body = Step242Importer.ImportBody(result.StepText).Value;
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var measured));
        Assert.Equal(volume, measured.AbsoluteVolume, 1e-6);
        Assert.Equal(faces, body.Topology.Faces.Count());
        var z = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var point) ? point.Z : double.NaN).ToArray();
        Assert.Equal(0, z.Min(), 9);
        Assert.Equal(6, z.Max(), 9);
    }

    [Theory]
    [InlineData("Fillet", "0", "at least 0.01 mm")]
    [InlineData("Fillet", "9", "uniform-rounding-radius-too-large")]
    [InlineData("Chamfer", "9", "uniform-rounding-radius-too-large")]
    public void AnImpossibleEdgeSizeIsRefused(string kind, string size, string expected)
    {
        var result = FirmamentBuildAndExport.CompileSource(Model(Finish("+X", "SharedEdgePlusZ", kind, size)));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void SpacerHasBoreAndRejectsBreakout()
    {
        var source = """
            Model Spacer {
              Units: mm
              Cylinder Body { Radius: 10mm Height: 20mm }
              Modify Body { Hole<Shaft> Pilot { On: +Z Center: Point2(0mm, 0mm) Diameter: 6mm End: ThroughAll } }
            }
            """;
        var result = Build(source);
        var imported = Step242Importer.ImportBody(result.StepText);
        Assert.True(imported.IsSuccess);
        Assert.Equal([3d, 10d], imported.Value.Geometry.Surfaces.Where(s => s.Value.Kind == SurfaceGeometryKind.Cylinder)
            .Select(s => s.Value.Cylinder!.Value.Radius).Distinct().Order().ToArray());
        Assert.True(BrepMassProperties.Evaluate(imported.Value).IsEnclosed);
        Assert.False(FirmamentBuildAndExport.CompileSource(source.Replace("6mm", "21mm")).IsSuccess);
        foreach (var offset in new[] { "7mm, 0mm", "5mm, 5mm", "8mm, 0mm" })
        {
            var refused = FirmamentBuildAndExport.CompileSource(source.Replace("0mm, 0mm", offset));
            Assert.False(refused.IsSuccess);
            Assert.Contains(refused.Diagnostics, d => d.Message.Contains("firmament-cylinder-hole-clearance"));
        }
        Build(source.Replace("0mm, 0mm", "6mm, 0mm"));
    }

    private static string Finish(string face, string target, string kind, string size) =>
        $"EdgeFinish Edge {{ Face: {face}; Target: {target}; Kind: {kind}; {(kind == "Fillet" ? "Radius" : "Distance")}: {size}mm }}";

    private static FirmamentStepExportResult Build(string source)
    {
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        return result.Value;
    }

    private static Vector3D Normal(char axis, int sign) => axis switch
    {
        'X' => new(sign, 0, 0),
        'Y' => new(0, sign, 0),
        _ => new(0, 0, sign)
    };
}
