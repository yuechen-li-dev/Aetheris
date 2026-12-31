using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class SurfaceJunctionTests
{
    private static string Source => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/EquationSurfaces/coupe-junction.firmament"));

    private static JunctionEvidence Evidence(string text)
    {
        var parsed=FirmamentV2Parser.Parse(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        var surface=parsed.Document!.StaticAuthoring!.EquationSurfaces!.Single(l=>l.Name=="Body.Corner");
        return SurfaceReview.Measure(surface.Construction).Junction!;
    }

    [Fact]
    public void CoupeUsesGuidesAndKeepsOneSheetWithTwelveSharedSeams()
    {
        var text=Source;
        var j=Evidence(text);
        Assert.Equal(49,j.GuideCount);
        Assert.Equal("Tight",j.Selected);
        Assert.NotNull(j.Candidates.Single(c=>c.Name=="Bending").Refusal);
        Assert.InRange(j.Candidates.Single(c=>c.Name==j.Selected).GuidePeakMm,0.0004,0.0005);
        Assert.Equal(4,j.Rails.Count);
        Assert.All(j.Rails,seam=>{
            Assert.Equal("G2WithinSampledTolerance",seam.Status);
            Assert.InRange(seam.ReflectionDegrees!.Value,0,1e-7);
        });
        var build=FirmamentBuildAndExport.CompileSource(text);
        Assert.True(build.IsSuccess,string.Join("; ",build.Diagnostics));
        var step=build.Value.StepText;
        Assert.Equal(1,step.Split("=OPEN_SHELL(").Length-1);
        Assert.Equal(9,step.Split("=ADVANCED_FACE(").Length-1);
        Assert.Equal(24,step.Split("=EDGE_CURVE(").Length-1);
        Assert.Equal(36,step.Split("=PCURVE(").Length-1);
    }

    [Fact]
    public void WithoutGuidesJudgmentRanksTheFairnessOfTheTwoFreeFills()
    {
        var src=Source;
        int start=src.IndexOf("maxGuideError:",StringComparison.Ordinal);
        var j=Evidence(src.Remove(start,src.IndexOf('}',start)-start));
        Assert.Equal(0,j.GuideCount);
        Assert.Equal(2,j.Candidates.Count);
        Assert.Equal("Variation",j.Selected);
        Assert.True(j.Candidates[1].ReflectionVariation<j.Candidates[0].ReflectionVariation);
    }

    [Fact]
    public void IsolatedGuideErrorDoesNotAutomaticallyChooseTheClosestFit()
    {
        // Displace the middle height by 30 microns, still inside the guide budget.
        var source=Source.Replace("811.73535678924mm","811.76535678924mm");
        var j=Evidence(source);
        var chosen=j.Candidates.Single(c=>c.Name==j.Selected);
        var tight=j.Candidates.Single(c=>c.Name=="Tight");
        Assert.Null(tight.Refusal);
        Assert.True(chosen.GuidePeakMm>tight.GuidePeakMm);
        Assert.True(chosen.ReflectionVariation<tight.ReflectionVariation);
        Assert.True(chosen.Utility>tight.Utility);
        Assert.Equal("Tight",Evidence(source.Replace("0.04mm","0.005mm")).Selected);
    }

    [Fact]
    public void ObliqueCutRetainsSharedTracesAroundAFourWayVertex()
    {
        var source=Source;
        source=source[..source.IndexOf("    Panel ChinSkin",StringComparison.Ordinal)];
        source=source.Replace("Concept Struct Body {","""
            Concept Struct Body {
                Outline2 Reveal {
                    on: XZ
                    vertices: [[405mm,612mm],[472mm,621mm],[453mm,669mm],[403mm,650mm]]
                }
            """);
        foreach(var name in new[]{"Chin","Nose","Flank","Corner"})
            source+=$"    Panel {name}Skin {{ surface: Body.{name}; orientation: Back; projectTrim: Body.Reveal; retain: Inside; stitch: Cut }}\n";
        var result=FirmamentBuildAndExport.CompileSource(source+"}");
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        var step=result.Value.StepText;
        Assert.Equal(1,step.Split("=OPEN_SHELL(").Length-1);
        Assert.Equal(4,step.Split("=ADVANCED_FACE(").Length-1);
        Assert.Equal(12,step.Split("=EDGE_CURVE(").Length-1);
        Assert.Equal(16,step.Split("=PCURVE(").Length-1);
    }

    [Theory]
    [InlineData("0.04mm","0.000001mm","No fair junction")]
    [InlineData("Body.Nose.U1","Body.Nose.U0","junction rail 1")]
    [InlineData("surface: Body.Nose;","surface: Body.Chin;","four untrimmed supports")]
    public void InvalidNetworksFailWithActionableEvidence(string from,string to,string reason)
    {
        var result=FirmamentBuildAndExport.CompileSource(Source.Replace(from,to));
        Assert.False(result.IsSuccess);
        Assert.Contains(reason,string.Join("; ",result.Diagnostics));
    }

    [Theory]
    [InlineData("XY")]
    [InlineData("YZ")]
    public void ConstantSurfaceSurvivesUnequalSpansButIncompatibleCornersDoNot(string plane)
    {
        PanelConstruction Flat(string id,double x,double y,double w,double h,int u,int v,double z=5) =>
            HeightSurface.Create(id,plane,x,x+w,y,y+h,Enumerable.Range(0,u).Select(_=>Enumerable.Repeat(z,v).ToArray()).ToArray());
        PanelConstruction[] ring=[Flat("L",-2,0,2,1,4,7),Flat("R",1,0,1,1,5,7),
            Flat("B",0,-1,1,1,8,4),Flat("T",0,1,1,3,8,5)];
        var patch=SurfaceJunction.Build("Center",plane,ring,[],null);
        var point=patch.Support.BSplineSurfaceWithKnots!.Evaluate(.42,.52);
        Assert.Equal(5,plane=="XY" ? point.Z : point.X,9);
        ring[3]=Flat("T",0,1,1,3,8,5,5.001);
        Assert.Contains("Incompatible corner",Assert.Throws<ArgumentException>(()=>
            SurfaceJunction.Build("Center",plane,ring,[],null)).Message);
    }
}
