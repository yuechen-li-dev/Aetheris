using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite","Profile")]
public sealed class ProjectedTrimTests
{
    private static string Arch => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/EquationSurfaces/wheel-arch.firmament"));

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void WheelCutTracksTheCurveAndProducesSixPairedEdges(int gap)
    {
        var text=Arch.Replace("orientation: Back",$"trimOffset: {gap}mm; orientation: Back");
        var parsed=FirmamentPanelCompiler.Compile(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var panel=Assert.Single(parsed.Panels);
        Assert.True(PanelConcept.Validate(panel).Satisfies);
        Assert.Equal(6,panel.BoundaryEdges.Count);
        Assert.False(panel.Orientation.SameSense);
        var trim=panel.Trim!;
        Assert.Equal("South",trim.Evidence.SplitSide);
        Assert.Equal("concept-curve:Body.Opening",panel["Trim"].SourceCurveStableId);
        Assert.Equal("panel:Fender:edge:trim",panel["Trim"].StableId);
        Assert.InRange(trim.Evidence.MaximumLiftErrorMm,0,2e-7);
        Assert.InRange(trim.Evidence.Spans,1,220);
        Assert.False(trim.Contains(.5,.5));
        Assert.True(trim.Contains(.5,.99));
        Assert.Equal(gap==0,trim.Contains(.5,(701-165)/565d));
        var spline=panel.SurfaceConstruction.Support.BSplineSurfaceWithKnots!;
        for (int i=0;i<=1013;i++)
        {
            var t=i/1013d;
            var uv=trim.At(t);
            var point=panel["Trim"].Evaluate(1-t);
            Assert.InRange((spline.Evaluate(uv.U,uv.V)-point).Length,0,2e-7);
            Assert.InRange(double.Abs(double.Hypot(point.X-985,point.Z-333)-(366+gap)),0,2e-7);
        }
        var body=SurfacePatchBrepMaterializer.MaterializeSheet(panel);
        var check=BrepPcurveValidator.Validate(body,2e-7,requireEveryCoedge:true);
        Assert.True(check.IsValid,string.Join("; ",check.Diagnostics));
        Assert.Equal(6,check.PcurveCount);
        var built=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(built.IsSuccess,string.Join("; ",built.Diagnostics));
        var step=built.Value.StepText;
        Assert.Equal(6,step.Split("=PCURVE(").Length-1);
        Assert.Equal(6,step.Split("=EDGE_CURVE(").Length-1);
        Assert.Contains("OPEN_SHELL",step);
    }

    private static string Sheet(double x,double y) => FormattableString.Invariant($$"""
        Model CurvedPanel {
            units: mm
            Concept Struct Layout {
                Curve2 Cut {
                    on: XY
                    parameter: t
                    domain: [0,1]
                    from: Point2({{x}}mm + 12mm * Cos(t * 360deg), {{y}}mm + 8mm * Sin(t * 360deg))
                    representation: Exact
                    periodic: true
                }
                Surface Roof {
                    parameters: [u,v]
                    domainU: [0,1]
                    domainV: [0,1]
                    from: Point3(100mm*u, 60mm*v, 20mm*u*v)
                }
            }
            Panel Cover { surface: Layout.Roof; projectTrim: Layout.Cut }
        }
        """);

    [Theory]
    [InlineData(50,4,"South")]
    [InlineData(95,30,"East")]
    [InlineData(50,55,"North")]
    [InlineData(5,30,"West")]
    [InlineData(50,64,"North")]
    public void EllipseCanBreakThroughAnyOneSide(int x,int y,string side)
    {
        var text=Sheet(x,y);
        var parsed=FirmamentPanelCompiler.Compile(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var panel=Assert.Single(parsed.Panels);
        Assert.Equal(side,panel.Trim!.Evidence.SplitSide);
        for (int i=0;i<=79;i++)
        {
            var p=panel["Trim"].Evaluate(i/79d);
            Assert.InRange(double.Abs(double.Hypot((p.X-x)/12,(p.Y-y)/8)-1),0,3e-8);
            Assert.InRange(double.Abs(p.X*p.Y/300-p.Z),0,2e-7);
        }
        var result=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
    }

    [Theory]
    [InlineData(50,8)]
    [InlineData(5,5)]
    [InlineData(50,85)]
    public void TangentCornerAndMissAreRefused(int x,int y)
    {
        var result=FirmamentPanelCompiler.Compile(Sheet(x,y));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d=>d.Contains("cross one panel side twice"));
    }

    [Theory]
    [InlineData("100mm*u","90mm*u+10mm*u*u","affine")]
    [InlineData("Layout.Cut","Layout.Other","circle or ellipse")]
    [InlineData("projectTrim:", "trimOffset: 1mm; projectTrim:", "circular")]
    public void InvalidCutsNeverExportAnUntrimmedRectangle(string from,string to,string message)
    {
        var text=Sheet(50,4).Replace(from,to);
        var result=FirmamentPanelCompiler.Compile(text);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d=>d.Contains(message));
        Assert.False(FirmamentBuildAndExport.CompileSource(text).IsSuccess);
    }

    [Fact]
    public void InteriorEllipseCarriesOppositeInnerWire()
    {
        var text=Sheet(50,30);
        var panel=Assert.Single(FirmamentPanelCompiler.Compile(text).Panels);
        Assert.Equal(2,panel.Trim!.LoopCount);
        Assert.False(panel.Trim.Contains(.5,.5));
        Assert.True(panel.Trim.Contains(.1,.1));
        var result=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        Assert.Contains("=FACE_BOUND(",result.Value.StepText);
        Assert.Equal(8,result.Value.StepText.Split("=PCURVE(").Length-1);
    }

    [Theory]
    [InlineData("door",54,2)]
    [InlineData("glazing",56,2)]
    [InlineData("frame",55,1)]
    public void CoupePanelsExportClosedWiresInOneShell(string name,int edges,int faces)
    {
        var source=File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
            $"fixtures/Canonical/EquationSurfaces/coupe-{name}.firmament"));
        var result=FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        var step=result.Value.StepText;
        Assert.Equal(1,step.Split("=OPEN_SHELL(").Length-1);
        Assert.Equal(2,step.Split("=EDGE_LOOP(").Length-1);
        Assert.Equal(faces,step.Split("=ADVANCED_FACE(").Length-1);
        Assert.Equal(edges,step.Split("=EDGE_CURVE(").Length-1);
        Assert.Equal(edges+faces-1,step.Split("=PCURVE(").Length-1);
        Assert.Equal(faces==1,step.Contains("=FACE_BOUND("));
    }

    [Fact]
    public void BoundedClosedEquationDrivesBothSupports()
    {
        var curve="""
            Curve2 Perimeter {
                on: XY
                parameter: t
                domain: [0,1]
                from: Point2(49mm+25mm*Cos(t*360deg),30mm+15mm*Sin(t*360deg)+3mm*Sin(t*720deg))
                representation: Approximate
                maxDeviation: 0.15mm
                closed: true
            }
            """;
        var text=Pair[..Pair.IndexOf("Outline2",StringComparison.Ordinal)]+curve+"\n"+Pair[Pair.IndexOf("Surface Left",StringComparison.Ordinal)..];
        Assert.True(FirmamentBuildAndExport.CompileSource(text).IsSuccess);
        Assert.False(FirmamentBuildAndExport.CompileSource(text.Replace("closed: true","closed: false")).IsSuccess);
    }

    private const string Pair="""
        Model Sample {
            units: mm
            Concept Struct Body {
                Outline2 Perimeter { on: XY; vertices: [[10mm,10mm],[90mm,20mm],[85mm,55mm],[15mm,50mm]] }
                Surface Left { parameters: [u,v]; domainU:[0,1]; domainV:[0,1]; from: Point3(50mm*u,60mm*v,10mm*u*v) }
                Surface Right { parameters: [u,v]; domainU:[0,1]; domainV:[0,1]; from: Point3(50mm+50mm*u,60mm*v,10mm*v+10mm*u*v) }
            }
            Panel A { surface: Body.Left; projectTrim: Body.Perimeter; retain: Inside; stitch: Pair }
            Panel B { surface: Body.Right; projectTrim: Body.Perimeter; retain: Inside; stitch: Pair }
        }
        """;

    [Theory]
    [InlineData("Inside",1,7)]
    [InlineData("Outside",2,14)]
    public void CutSpansAStitchedPair(string side,int seams,int edgeCount)
    {
        var text=Pair.Replace("Inside",side);
        var parsed=FirmamentPanelCompiler.Compile(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        Assert.All(parsed.Panels,p=>Assert.Equal(side=="Inside",p.Trim!.Contains(.5,.5)));
        var body=SurfacePatchBrepMaterializer.Stitch(parsed.Panels);
        Assert.True(BrepPcurveValidator.Validate(body,1e-6,requireEveryCoedge:true).IsValid);
        var result=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        var step=result.Value.StepText;
        Assert.Equal(1,step.Split("=OPEN_SHELL(").Length-1);
        Assert.Equal(2,step.Split("=ADVANCED_FACE(").Length-1);
        Assert.Equal(edgeCount,step.Split("=EDGE_CURVE(").Length-1);
        Assert.Equal(edgeCount+seams,step.Split("=PCURVE(").Length-1);
    }

    [Theory]
    [InlineData("10mm*v+10mm*u*v","10mm*v+10mm*u*v+1mm*(v-0.25)*(v-0.875)","heights disagree")]
    [InlineData("10mm*v+10mm*u*v","11mm*v+10mm*u*v","disconnected")]
    [InlineData("[90mm,20mm],[85mm,55mm]","[85mm,55mm],[90mm,20mm]","intersect")]
    [InlineData("[90mm,20mm]","[50mm,20mm]","tangencies")]
    [InlineData("[90mm,20mm]","[10mm,10mm]","duplicate")]
    [InlineData("retain: Inside","retain: Both","Inside or Outside")]
    public void RefuseInvalidClosedSketchOrSeam(string from,string to,string reason)
    {
        var result=FirmamentPanelCompiler.Compile(Pair.Replace(from,to));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics,d=>d.Contains(reason));
    }

    [Fact]
    public void ConcaveCutCanBeReversedWithoutInvertingTheSheet()
    {
        var text=Sheet(50,30);
        var start=text.IndexOf("Curve2 Cut",StringComparison.Ordinal);
        var end=text.IndexOf("Surface Roof",StringComparison.Ordinal);
        foreach(var reverse in new[]{false,true})
        {
            string[] points=["[10mm,10mm]","[80mm,10mm]","[80mm,50mm]","[50mm,20mm]","[10mm,50mm]"];
            if (reverse) Array.Reverse(points);
            var source=text[..start]+"Outline2 Cut { on: XY; vertices: ["+string.Join(",",points)+"] }\n"+text[end..];
            var parsed=FirmamentPanelCompiler.Compile(source);
            Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
            var panel=Assert.Single(parsed.Panels);
            Assert.Equal(2,panel.Trim!.LoopCount);
            Assert.True(panel.Trim.Contains(.5,.6));
            Assert.False(panel.Trim.Contains(.5,.25));
            var result=FirmamentBuildAndExport.CompileSource(source);
            Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
            Assert.Contains("=FACE_BOUND(",result.Value.StepText);
        }
    }
}
