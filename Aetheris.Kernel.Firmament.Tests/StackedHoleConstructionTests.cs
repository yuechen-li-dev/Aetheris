using Aetheris.Kernel.Core.Air;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Holes")]
public sealed class StackedHoleConstructionTests
{
    [Theory]
    [InlineData("Counterbore", false)]
    [InlineData("Counterbore", true)]
    [InlineData("Countersink", false)]
    [InlineData("Countersink", true)]
    public void EntryAndShaftHaveDistinctOwnersAndExactDepths(string kind, bool blind)
    {
        // The interior Compose counterbore admits ThroughAll. A blind counterbore that
        // opens through the side is made from two clipped Remove discs.
        var bore = kind == "Counterbore";
        var x = bore && blind ? 9 : 0;
        var end = blind ? (bore ? "Blind(4mm)" : "Blind(4mm); termination: Flat") : "ThroughAll";
        var recess = bore ? "counterboreDiameter: 8mm; counterboreDepth: 1.5mm" : "countersinkDiameter: 8mm; countersinkAngle: 90deg";
        var source = $$"""
            Model Stack {
              units: mm
              Box Stock { size: [20mm, 20mm, 10mm] }
              Modify Stock {
                Hole<{{kind}}> Mount { on: +Z; center: Point2({{x}}mm, 0mm); diameter: 4mm; end: {{end}}; {{recess}} }
              }
            }
            """;
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        var roles = result.Value.RuntimeCorrespondence!.Descendants.Where(d => d.SourceStableId == "hole:Stock.Mount");
        Assert.Contains(roles, d => d.Role is SemanticTopologyRole.HoleWallFace or SemanticTopologyRole.HoleCounterboreShaftWallFace);
        Assert.Contains(roles, d => d.Role == (bore ? SemanticTopologyRole.HoleCounterboreWallFace : SemanticTopologyRole.HoleCountersinkWallFace));
        var body = Step242Importer.ImportBody(result.Value.StepText).Value;
        var levels = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var p) ? p.Z : double.NaN)
            .Select(z => Math.Round(z, 8)).Distinct().Order().ToArray();
        var shoulder = bore ? 8.5 : 8;
        Assert.Equal(blind ? new[] { 0d, 6, shoulder, 10 } : new[] { 0d, shoulder, 10 }, levels);
        Assert.Contains(body.Geometry.Surfaces, s => s.Value.Cylinder?.Radius == 2);
        if (bore) Assert.Contains(body.Geometry.Surfaces, s => s.Value.Cylinder?.Radius == 4);
        else Assert.Contains(body.Geometry.Surfaces, s => s.Value.Cone is not null);
    }

    [Fact]
    public void CounterboreValidation_RejectsInvalidStackDeterministically()
    {
        Assert.Contains(Counterbore(new AirHoleEndCondition.Depth(4), 1, diameter: 4).Diagnostics, d => d.Code == "hole-x3-counterbore-diameter-invalid");
        Assert.Contains(Counterbore(new AirHoleEndCondition.Depth(4), 0).Diagnostics, d => d.Code == "hole-x3-counterbore-depth-invalid");
        Assert.Contains(Counterbore(new AirHoleEndCondition.Depth(1), 2).Diagnostics, d => d.Code == "hole-x3-counterbore-depth-exceeds-shaft-span");
    }

    [Fact]
    public void CountersinkValidation_RejectsInvalidStackDeterministically()
    {
        Assert.Contains(Countersink(new AirHoleEndCondition.Depth(4), 90, entryDiameter: 4).Diagnostics, d => d.Code == "hole-x3-countersink-diameter-invalid");
        Assert.Contains(Countersink(new AirHoleEndCondition.Depth(4), 0).Diagnostics, d => d.Code == "hole-x3-countersink-angle-invalid");
        Assert.Contains(Countersink(new AirHoleEndCondition.Depth(1), 90).Diagnostics, d => d.Code == "hole-x3-countersink-depth-exceeds-shaft-span");
    }

    private static AirHoleFeature Counterbore(AirHoleEndCondition endCondition, double counterboreDepth, double diameter = 8) => AirHoleFeature.CreateCounterbore(
        "cb", "hole-cb", "body-main", new AirFaceLocalHolePlacement("top", 0, 0, "face(top):u=+X,v=+Y"),
        new AirHoleAxis(Direction3D.Create(new Vector3D(0, 0, 1)), true), new AirHoleShaft(4), endCondition, new AirHoleCounterboreComponent(diameter, counterboreDepth));

    private static AirHoleFeature Countersink(AirHoleEndCondition endCondition, double angle, double entryDiameter = 8) => AirHoleFeature.CreateCountersink(
        "cs", "hole-cs", "body-main", new AirFaceLocalHolePlacement("top", 0, 0, "face(top):u=+X,v=+Y"),
        new AirHoleAxis(Direction3D.Create(new Vector3D(0, 0, 1)), true), new AirHoleShaft(4), endCondition, new AirHoleCountersinkComponent(entryDiameter, angle));
}
