using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite","Profile")]
public sealed class StationSurfaceTests
{
    private const string Source="""
        Model Fairing {
            units: mm
            Concept Struct Body {
                Surface Skin {
                    eye: [10mm,0mm,-100mm]
                    rangeU: [-20mm,20mm]
                    rangeV: [0mm,20mm]
                    symmetry: MirrorV
                    depthRows: [[0mm,0mm,0mm],[10mm,6mm,2mm],[2mm,1mm,0mm]]
                }
                Outline2 Rim { on: XY; vertices: [[-18mm,-18mm],[18mm,-18mm],[18mm,18mm],[-18mm,18mm]] }
                Outline2 Glass { on: XY; vertices: [[-12mm,-8mm],[4mm,-8mm],[4mm,8mm],[-12mm,8mm]] }
                Outline2 Vent { on: XY; vertices: [[8mm,1mm],[12mm,1mm],[12mm,6mm]] }
            }
            Panel Shell { surface: Body.Skin; chartBoundary: Body.Rim; inlays: [Body.Glass,Body.Vent] }
        }
        """;

    [Fact]
    public void MirroredStationsAndInsertsShareAnEditableSupport()
    {
        var result=FirmamentV2Parser.Parse(Source);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        var panel=Assert.Single(result.Document!.Panels!);
        var surface=panel.SurfaceConstruction;
        Assert.Equal(3,surface.ChartRegions!.Count);
        Assert.Equal(10,surface.Evaluate(.5,.5).Z,8);
        Assert.Equal(-10.6,surface.Evaluate(.5,.25).Y,8);
        Assert.Equal(10.6,surface.Evaluate(.5,.75).Y,8);
        var build=FirmamentBuildAndExport.CompileSource(Source);
        Assert.True(build.IsSuccess,string.Join("; ",build.Diagnostics));
        var step=build.Value.StepText;
        Assert.Equal(1,step.Split("=B_SPLINE_SURFACE_WITH_KNOTS(").Length-1);
        Assert.Equal(3,step.Split("=ADVANCED_FACE(").Length-1);
        Assert.Equal(11,step.Split("=EDGE_CURVE(").Length-1);
        Assert.Equal(18,step.Split("=PCURVE(").Length-1);
        Assert.DoesNotContain("=SEAM_CURVE(",step);
    }

    [Theory]
    [InlineData("[8mm,1mm]","[3mm,1mm]")]
    [InlineData("[8mm,1mm]","[19mm,1mm]")]
    [InlineData("[8mm,1mm]","[4mm,1mm]")]
    [InlineData("Body.Glass,Body.Vent","Body.Glass,Body.Glass")]
    [InlineData("10mm,6mm","10mm")]
    [InlineData("10mm,6mm","10mm,-110mm")]
    [InlineData("10mm,6mm","10mm,6")]
    [InlineData("symmetry: MirrorV","symmetry: MirrorV; lift: 4")]
    [InlineData("symmetry: MirrorV","symmetry: MirrorV; scale: [1,0,1]")]
    public void RefuseOverlapsAndBadSurveys(string from,string to)
    {
        Assert.False(FirmamentBuildAndExport.CompileSource(Source.Replace(from,to)).IsSuccess);
    }

    [Fact]
    public void RaisedCladdingNamesTheCrossingRegion()
    {
        var invalid=Source.Replace("-18mm],[18mm,-18mm","-5mm],[18mm,-5mm");
        var parsed=FirmamentV2Parser.Parse(invalid);
        Assert.False(parsed.IsSuccess);
        Assert.Contains("Body.Glass",string.Join(" ",parsed.Diagnostics));
    }

    [Fact]
    public void WholeCoupeBuildsAndTracksItsAxlesAfterAWheelbaseEdit()
    {
        var source=File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            "fixtures/Canonical/EquationSurfaces/claude-mobile.firmament"));
        var edited=source.Replace("wheelbase: 2440mm","wheelbase: 2500mm").Replace("roofLift: 0mm","roofLift: 25mm");
        var result=FirmamentV2Parser.Parse(edited);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        var surfaces=result.Document!.StaticAuthoring!.EquationSurfaces!;
        double Hub(string axle)=>surfaces.Single(s=>s.Name=="Body."+axle+"LeftTyre0").Construction.Evaluate(.5,.5).X;
        Assert.Equal(2500,Hub("Rear")-Hub("Front"),6);
        var roof=surfaces.Single(s=>s.Name=="Body.Skin").Construction;
        Assert.InRange(roof.Evaluate(.5,.5).Z,1299.096,1299.097);
        var build=FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess,string.Join("; ",build.Diagnostics));
        Assert.Equal(surfaces.Count+16,build.Value.StepText.Split("=ADVANCED_FACE(").Length-1);
    }
}
