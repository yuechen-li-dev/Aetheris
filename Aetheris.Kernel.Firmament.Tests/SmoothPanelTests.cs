using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite","Profile")]
public sealed class SmoothPanelTests
{
    private const string Square="""
        Model Test {
            units: mm
            Concept Struct Body {
                Outline2 Rim {
                    on: XY
                    interpolation: PeriodicCubic
                    gap: 4mm
                    vertices: [[75mm,50mm],[50mm,75mm],[25mm,50mm],[50mm,25mm]]
                }
                Surface Master {
                    parameters: [u,v]
                    domainU: [0,1]
                    domainV: [0,1]
                    from: Point3(100mm*u,100mm*v,50mm*u)
                }
            }
            Panel Frame { surface: Body.Master; projectTrim: Body.Rim }
            Panel Insert { surface: Body.Master; projectTrim: Body.Rim; retain: Inside; recess: 3mm }
        }
        """;

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,true)]
    public void GapBisectsTheSketchAndRecessFollowsTheOrientedNormal(bool reverse,bool back)
    {
        var text=reverse ? Square.Replace("50mm,75mm","50mm,Tmm").Replace("50mm,25mm","50mm,75mm").Replace("Tmm","25mm") : Square;
        if (back) text=text.Replace("recess:","orientation: Back; recess:");
        var result=FirmamentPanelCompiler.Compile(text);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        var frame=result.Panels[0];
        var insert=result.Panels[1];
        Assert.Equal(4,insert.Trim!.Evidence.GapMm);
        Assert.Equal(2,frame.Trim!.LoopCount);
        Assert.True(frame.Trim.Contains(.771,.5));
        Assert.False(frame.Trim.Contains(.769,.5));
        Assert.True(insert.Trim.Contains(.729,.5));
        Assert.False(insert.Trim.Contains(.731,.5));
        var outside=frame.Trim.Traces(160).SelectMany(points=>points).MaxBy(point=>point.U);
        var inside=insert.Trim.Traces(160).SelectMany(points=>points).MaxBy(point=>point.U);
        Assert.Equal(.77,outside.U,9);
        Assert.Equal(.73,inside.U,9);
        var p=insert.RealizedSpline!.Evaluate(.5,.5);
        var z=(back ? 3d : -3d)/Math.Sqrt(1.25);
        Assert.Equal(50-.5*z,p.X,9);
        Assert.Equal(25+z,p.Z,9);
        Assert.Equal(25,frame.RealizedSpline!.Evaluate(.5,.5).Z,9);
        Assert.InRange(insert.Trim.Evidence.MaximumRecessResidualMm,0,1e-8);
        var built=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(built.IsSuccess,string.Join("; ",built.Diagnostics));
        Assert.Contains("=FACE_BOUND(",built.Value.StepText);
    }

    [Theory]
    [InlineData("gap: 4mm","gap: 75mm")]
    [InlineData("gap: 4mm","gap: -1mm")]
    [InlineData("PeriodicCubic","Linear")]
    [InlineData("recess: 3mm","recess: -2mm")]
    [InlineData("retain: Inside","retain: Outside")]
    [InlineData("25mm,50mm","50mm,25mm")]
    [InlineData("50mm,75mm],[25mm,50mm","25mm,50mm],[50mm,75mm")]
    public void InvalidRecipesDoNotExport(string original,string edit) =>
        Assert.False(FirmamentBuildAndExport.CompileSource(Square.Replace(original,edit)).IsSuccess);

    [Theory]
    [InlineData("shutline",3,15,4.2,0)]
    [InlineData("pane",2,7,0,3.5)]
    public void SmoothCoupeCutsRemainStitched(string name,int faces,int edges,double gap,double depth)
    {
        var text=File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            $"fixtures/Canonical/EquationSurfaces/coupe-{name}.firmament"));
        var parsed=FirmamentPanelCompiler.Compile(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        foreach(var p in parsed.Panels)
        {
            var ev=p.Trim!.Evidence;
            Assert.Equal("PeriodicCubic",ev.OutlineKind);
            Assert.Equal(gap,ev.GapMm);
            Assert.Equal(depth,ev.RecessMm);
            Assert.InRange(ev.MaximumRecessResidualMm,0,.01);
            Assert.InRange(ev.MaximumLiftErrorMm,0,2e-7);
        }
        var built=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(built.IsSuccess,string.Join("; ",built.Diagnostics));
        var step=built.Value.StepText;
        Assert.Equal(faces,step.Split("=ADVANCED_FACE(").Length-1);
        Assert.Equal(edges,step.Split("=EDGE_CURVE(").Length-1);
        Assert.Equal(edges+1,step.Split("=PCURVE(").Length-1);
    }

    [Theory]
    [InlineData("PhysicalClearance")]
    [InlineData("SurfaceDistance")]
    public void MetricDoorUsesOneSkinAcrossBothStitchedSupports(string mode)
    {
        var text=File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            "fixtures/Canonical/EquationSurfaces/coupe-shutline.firmament"))
            .Replace("gap: 4.2mm",$"gap: 4.2mm; gapMode: {mode}; gapOn: Body.Skin");
        var parsed=FirmamentPanelCompiler.Compile(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        Assert.Equal(3,parsed.Panels.Count);
        Assert.All(parsed.Panels,p=>
        {
            var ev=p.Trim!.Evidence;
            Assert.Equal(mode,ev.GapMode);
            Assert.Equal("Body.Skin",ev.GapOn);
            Assert.Equal(4.2,ev.GapMm);
            Assert.InRange(ev.MaximumGapFitErrorMm,0,.00002);
        });
        var built=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(built.IsSuccess,string.Join("; ",built.Diagnostics));
        Assert.Equal(16,built.Value.StepText.Split("=PCURVE(").Length-1);
    }

    private static string Measured(string mode) => Square.Replace("; recess: 3mm","")
        .Replace("gap: 4mm",$"gap: 4mm; gapMode: {mode}; gapOn: Body.Master");

    [Theory]
    [InlineData("PhysicalClearance")]
    [InlineData("SurfaceDistance")]
    public void TiltedPlaneUsesWorldMillimetres(string mode)
    {
        var result=FirmamentPanelCompiler.Compile(Measured(mode));
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        double Maximum(int i) => result.Panels[i].Trim!.Traces(128).SelectMany(e=>e).Max(p=>p.U)*100;
        Assert.Equal(4,(Maximum(0)-Maximum(1))*Math.Sqrt(1.25),7);
        Assert.All(result.Panels,p=>Assert.Equal(mode,p.Trim!.Evidence.GapMode));
    }

    [Theory]
    [InlineData("PhysicalClearance")]
    [InlineData("SurfaceDistance")]
    public void ChordAndDevelopedLengthDifferOnParabolicCylinder(string mode)
    {
        // z = (x-75)^2 / 20. The rightmost station and its two rims
        // lie on y=50 by symmetry. Integrate the parabola independently.
        var text=Measured(mode).Replace("50mm*u","500mm*(u-0.75)*(u-0.75)");
        var result=FirmamentPanelCompiler.Compile(text);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        double X(int i) => result.Panels[i].Trim!.Traces(128).SelectMany(e=>e).Max(p=>p.U)*100-75;
        static double Arc(double x)=>.5*x*Math.Sqrt(1+x*x/100)+5*Math.Asinh(x/10);
        double a=X(1),b=X(0);
        var chord=double.Hypot(b-a,(b*b-a*a)/20);
        var arc=Arc(b)-Arc(a);
        Assert.Equal(-2,Arc(a),6);
        Assert.Equal(4,mode=="SurfaceDistance" ? arc : chord,6);
        Assert.True(arc-chord>.02);
    }

    [Theory]
    [InlineData("gapOn: Body.Master","gapOn: Body.Missing")]
    [InlineData("PhysicalClearance","Physical")]
    [InlineData("gap: 4mm","gap: 0mm")]
    [InlineData("gap: 4mm","gap: 60mm")]
    [InlineData("; gapOn: Body.Master","")]
    [InlineData("retain: Inside","retain: Inside; recess: 1mm")]
    public void RefuseUnmeasurableGaps(string token,string replacement)
    {
        Assert.False(FirmamentBuildAndExport.CompileSource(
            Measured("PhysicalClearance").Replace(token,replacement)).IsSuccess);
    }
}
