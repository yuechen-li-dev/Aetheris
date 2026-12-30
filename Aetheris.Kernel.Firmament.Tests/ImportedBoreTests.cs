using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Import")]
public sealed class ImportedBoreTests
{
    private static string Pin(string step) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(step.Replace("\r\n", "\n"))));

    [Theory]
    [InlineData("Counterbore", "counterboreDiameter: 10mm counterboreDepth: 3mm", "ThroughAll", 20)]
    [InlineData("Countersink", "countersinkDiameter: 12mm countersinkAngle: 82deg", "Blind(11mm) termination: Flat", 11)]
    [InlineData("Shaft", "", "Blind(6mm) termination: Flat", 6)]
    public void OpenDrillReimportAndFill(string family, string fields, string end, int depth)
    {
        var box = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(20, 20, 20).Value).Value;
        var stock = Step242Importer.ImportBody(box).Value;
        var cap = stock.Topology.Faces.Single(f => stock.GetFaceSurface(f.Id).Plane is { } p &&
            System.Math.Abs(p.Normal.ToVector().X) > .99 && p.Origin.X < 0);
        var entity = stock.Bindings.GetFaceBinding(cap.Id).SourceStepEntityId;
        var drill = FirmamentBuildAndExport.CompileSource($$"""
            Model Test {
              units: mm
              InlineStep part { path: "stock.step" textSha256: "{{Pin(box)}}" }
              Modify part {
                Hole<{{family}}> Bore {
                  on: part.Face("#{{entity}}")
                  center: Point3(-10mm,0mm,0mm)
                  diameter: 6mm
                  {{fields}}
                  end: {{end}}
                }
              }
            }
            """, "", new Dictionary<string, string> { ["stock.step"] = box });
        Assert.True(drill.IsSuccess, string.Join(" | ", drill.Diagnostics.Select(d => d.Message)));
        Assert.Equal(Aetheris.Kernel.Core.Import.ImportQualificationStatus.Qualified, drill.Value.RevisedStepQualification?.GeometryStatus);
        var step = drill.Value.StepText;
        var annotations = Visualization.PmiDisplayProjection.FromStep(step);
        Assert.Equal(family == "Shaft" ? 1 : 3, annotations.Count);
        if (family != "Shaft") Assert.Contains(annotations, item => item.Text.Contains('↧'));
        var reopened = Step242Importer.ImportBody(step).Value;
        var found = Assert.Single(BrepThroughHoleRevision.DiscoverBores(reopened, .001));
        Assert.Equal(family, found.Profile.Family);
        Assert.Equal(0, found.Axis);
        Assert.Equal(-1, found.Sign);
        Assert.Equal(depth, found.Depth, 8);
        var entities = found.Faces.Select(id => "\"#" + reopened.Bindings.GetFaceBinding(id).SourceStepEntityId + "\"");
        var fill = FirmamentBuildAndExport.CompileSource($$"""
            Model Filled {
              units: mm
              InlineStep part { path: "revised.step" textSha256: "{{Pin(step)}}" geometryOnly: true }
              Recognize part { Region Cavity { kind: Bore stepFaceEntities: [{{string.Join(", ", entities)}}] } }
              Remove part.Cavity { within: { min: Point3(-10mm,-7mm,-7mm) max: Point3({{depth-10}}mm,7mm,7mm) } }
            }
            """, "", new Dictionary<string, string> { ["revised.step"] = step });
        Assert.True(fill.IsSuccess, string.Join(" | ", fill.Diagnostics.Select(d => d.Message)));
        Assert.Equal(6, Step242Importer.ImportBody(fill.Value.StepText).Value.Topology.Faces.Count());
    }
}
