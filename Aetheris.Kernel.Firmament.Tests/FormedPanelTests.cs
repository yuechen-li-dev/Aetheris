using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite","Profile")]
public sealed class FormedPanelTests
{
    private const string Blank="""
        Model Cover {
            units: mm
            Concept Struct Layout {
                Outline2 Edge {
                    on: XY
                    interpolation: PeriodicCubic
                    vertices: [[75mm,50mm],[50mm,75mm],[25mm,50mm],[50mm,25mm]]
                }
                Surface Skin {
                    parameters: [u,v]
                    domainU: [0,1]
                    domainV: [0,1]
                    from: Point3(100mm*u,100mm*v,0mm)
                }
            }
            Panel Cap {
                surface: Layout.Skin
                projectTrim: Layout.Edge
                retain: Inside
                thickness: 1mm
                orientation: Front
                form: Solid
            }
        }
        """;

    [Theory]
    [InlineData(false,0,6)]
    [InlineData(true,0,6)]
    [InlineData(false,5,14)]
    [InlineData(true,5,14)]
    public void ClosedSkinAndReturnRespectTheMaterialSide(bool back,int depth,int faces)
    {
        var text=back ? Blank.Replace("Front","Back") : Blank;
        if (depth>0) text=text.Replace("form: Solid",$"form: Solid; returnDepth: {depth}mm");
        var built=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(built.IsSuccess,string.Join("; ",built.Diagnostics));
        var body=built.Value.RuntimeBody!;
        Assert.Equal(faces,body.Topology.Faces.Count());
        Assert.Equal(2*body.Topology.Edges.Count(),body.Bindings.PcurveBindings.Count());
        Assert.True(BrepPcurveValidator.Validate(body,requireEveryCoedge:true).IsValid);
        var xyz=body.Topology.Vertices.Select(v=>{
            Assert.True(body.TryGetVertexPoint(v.Id,out var p));
            return p;
        }).ToArray();
        var z=xyz.Select(p=>p.Z*(back ? 1 : -1)).ToArray();
        Assert.Equal(0,z.Min(),7);
        Assert.Equal(Math.Max(1,depth),z.Max(),7);
        Assert.Equal(depth==0 ? 75 : 74,xyz.Where((p,i)=>Math.Abs(z[i]-1)<1e-7).Max(p=>p.X),6);
        Assert.Contains("MANIFOLD_SOLID_BREP",built.Value.StepText);
        Assert.DoesNotContain("OPEN_SHELL",built.Value.StepText);
        var imported=Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess,string.Join("; ",imported.Diagnostics.Take(3)));
        Assert.Equal(faces,imported.Value.Topology.Faces.Count());
    }

    [Fact]
    [Trait("Category","Slow")]
    public void OffsetGlassSharesItsBackSeamAfterNormalDisplacement()
    {
        var text=File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            "fixtures/Canonical/EquationSurfaces/coupe-pane.firmament"))
            .Replace("stitch: Glazing","stitch: Glazing; form: Solid; thickness: 3mm");
        var built=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(built.IsSuccess,string.Join("; ",built.Diagnostics.Take(3)));
        var proof=BrepPcurveValidator.Validate(built.Value.RuntimeBody!,1e-7,requireEveryCoedge:true);
        Assert.True(proof.IsValid,string.Join("; ",proof.Diagnostics.Take(3)));
        Assert.Equal(20,proof.EdgeCount);
    }

    [Fact]
    public void MetadataAloneKeepsSheetExport()
    {
        var result=FirmamentBuildAndExport.CompileSource(Blank.Replace("form: Solid",""));
        Assert.True(result.IsSuccess);
        Assert.Contains("OPEN_SHELL",result.Value.StepText);
    }

    [Theory]
    [InlineData("thickness: 1mm","")]
    [InlineData("form: Solid","returnDepth: 5mm")]
    [InlineData("form: Solid","form: Solid; returnDepth: 1mm")]
    [InlineData("form: Solid","form: Solid; returnDepth: 5mm; recess: 3mm")]
    [InlineData("retain: Inside","retain: Outside")]
    [InlineData("form: Solid","form: Solid; returnDepth: 5deg")]
    [InlineData("form: Solid","form: Solid; returnDepth: 6mm; returnDepth: 3mm")]
    public void RefuseBadRequestsInsteadOfFallingBackToSheets(string from,string to) =>
        Assert.False(FirmamentBuildAndExport.CompileSource(Blank.Replace(from,to)).IsSuccess);

    [Fact]
    [Trait("Category","Slow")]
    public void StitchedDoorKeepsTheSeamOutOfTheReturn()
    {
        var source=File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            "fixtures/Canonical/EquationSurfaces/coupe-shutline.firmament"));
        var door=source.Remove(source.IndexOf("    Panel Surround",StringComparison.Ordinal),
            source.IndexOf("    Panel ForwardDoor",StringComparison.Ordinal)-source.IndexOf("    Panel Surround",StringComparison.Ordinal))
            .Replace("gap: 4.2mm","gap: 4.2mm; gapMode: PhysicalClearance; gapOn: Body.Skin")
            .Replace("stitch: Door","stitch: Door; form: Solid; thickness: 0.8mm; returnDepth: 6mm");
        var built=FirmamentBuildAndExport.CompileSource(door);
        Assert.True(built.IsSuccess,string.Join("; ",built.Diagnostics.Take(3)));
        Assert.Equal(22,built.Value.RuntimeBody!.Topology.Faces.Count());
        Assert.Equal(44,built.Value.RuntimeBody.Topology.Edges.Count());
        Assert.Equal(88,built.Value.StepText.Split("=PCURVE(").Length-1);
        var imported=Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess,string.Join("; ",imported.Diagnostics.Take(3)));
        Assert.Equal(22,imported.Value.Topology.Faces.Count());
    }
}
