using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite","Profile")]
public sealed class SurfaceOpeningTests
{
    private static string Source => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/EquationSurfaces/coupe-opening.firmament"));

    private const string Notch="""
        Model Trial {
            units: mm
            Concept Struct Body {
                Surface Skin {
                    parameters: [u,v]
                    domainU: [0,1]
                    domainV: [0,1]
                    from: Point3(100mm*u,100mm*v,10mm*u*v)
                }
                Outline2 Rim {
                    on: XY
                    vertices: [[8mm,10mm],[92mm,10mm],[94mm,95mm],[55mm,55mm],[9mm,95mm]]
                }
                Surface Repair {
                    fillG2: Body.Skin
                    opening: Body.Rim
                }
            }
            Panel Cap { surface: Body.Repair }
        }
        """;

    private static PanelConstruction Repair(string text)
    {
        var parsed=FirmamentV2Parser.Parse(text);
        Assert.True(parsed.IsSuccess,string.Join("; ",parsed.Diagnostics));
        return parsed.Document!.StaticAuthoring!.EquationSurfaces!.Single(l=>l.Name=="Body.Repair").Construction;
    }

    [Fact]
    public void InteriorPlaceholdersCannotAffectTheCoupe()
    {
        var a=Repair(Source);
        var poisoned=Source.Replace("800.00000000000mm","950mm");
        Assert.NotEqual(Source,poisoned);
        var b=Repair(poisoned);
        Assert.Equal(a.Support.BSplineSurfaceWithKnots!.ControlPoints.SelectMany(row=>row),
            b.Support.BSplineSurfaceWithKnots!.ControlPoints.SelectMany(row=>row));
        var opening=a.Opening!;
        Assert.True(opening.FreeHeights>=63);
        Assert.Equal(81,opening.StationCount);
        Assert.Contains(opening.InteriorVertices,node=>node.Valence!=4);
        Assert.All(opening.Joins,j=>Assert.Equal("G2WithinSampledTolerance",j.Status));
        Assert.InRange(opening.Candidates.Single(c=>c.Name==opening.Fairing).GuidePeakMm,0,.04);
        var result=FirmamentBuildAndExport.CompileSource(Source);
        Assert.True(result.IsSuccess,string.Join("; ",result.Diagnostics));
        var step=result.Value.StepText;
        Assert.Equal(1,step.Split("=OPEN_SHELL(").Length-1);
        Assert.Equal(1+opening.Quads.Length,step.Split("=ADVANCED_FACE(").Length-1);
        Assert.Equal(4+opening.Joins.Length,step.Split("=EDGE_CURVE(").Length-1);
        Assert.Equal(4+2*opening.Joins.Length,step.Split("=PCURVE(").Length-1);
    }

    [Fact]
    public void ReentrantShoulderUsesThreeDirectQuadsAndNoInteriorHub()
    {
        var src=Source.Replace("[420.00000000000mm,707.00000000000mm]",
            "[476mm,698mm],[448mm,712mm],[420mm,707mm]");
        var plan=Repair(src).Opening!;
        Assert.Equal(3,plan.Quads.Length);
        Assert.Empty(plan.InteriorVertices);
        Assert.Equal(10,plan.Joins.Length);
        var chosen=plan.Layouts.Single(l=>l.Name==plan.Layout);
        Assert.True(chosen.MinimumQuality>.5);
        Assert.Contains(plan.Layouts,p=>p.Patches>chosen.Patches && p.MinimumQuality<chosen.MinimumQuality);
    }

    [Fact]
    public void ConcaveRepairRefinesTheGridAndReproducesABilinearSkin()
    {
        var patch=Repair(Notch);
        Assert.True(patch.Opening!.Refinements>0);
        Assert.True(patch.Opening.Quads.Length>=2);
        var spline=patch.Support.BSplineSurfaceWithKnots!;
        for(int i=0;i<=10;i++)
        for(int j=0;j<=10;j++)
            Assert.Equal(i*j/10d,spline.Evaluate(i/10d,j/10d).Z,8);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(11)]
    [InlineData(16)]
    public void RegularRingsHavePositiveQuadsWithTheSameAreaAndStableWinding(int n)
    {
        var skin=HeightSurface.Create("Skin","XY",0,100,0,100,
            Enumerable.Range(0,4).Select(_=>new double[4]).ToArray());
        var polygon=Enumerable.Range(0,n).Select(i=>new OutlineVertex(
            50+43*Math.Cos(Math.Tau*i/n),50+43*Math.Sin(Math.Tau*i/n))).ToArray();
        OpeningEvidence Fill(OutlineVertex[] ring)=>
            SurfaceOpening.Fill("Fill",skin,"Rim","XY",ring,[],null).Opening!;
        var forward=Fill(polygon);
        var backward=Fill(polygon.Reverse().ToArray());
        Assert.Equal(forward.Quads.SelectMany(q=>q),backward.Quads.SelectMany(q=>q));
        static double Area(OutlineVertex[] loop)=>loop.Select((p,i)=>{
            var next=loop[(i+1)%loop.Length];
            return (p.X*next.Y-p.Y*next.X)/2;
        }).Sum();
        Assert.All(forward.Quads,q=>Assert.True(Area(q)>0));
        Assert.Equal(Area(polygon),forward.Quads.Sum(Area),8);
    }

    [Theory]
    [InlineData("[8mm,10mm]","[0mm,10mm]","strictly inside")]
    [InlineData("[8mm,10mm]","[92mm,10mm]","duplicate")]
    [InlineData("opening: Body.Rim","opening: Body.Rim; guideStations: [[5mm,5mm,1mm]]; maxGuideError: 1mm","interior guideStations")]
    [InlineData("0.04mm","0.00000001mm","Check guide heights")]
    public void RejectsUnusableRepairs(string from,string to,string reason)
    {
        var parsed=FirmamentV2Parser.Parse((from=="0.04mm" ? Source : Notch).Replace(from,to));
        Assert.False(parsed.IsSuccess);
        Assert.Contains(parsed.SyntaxDiagnostics,d=>d.Message.Contains(reason,StringComparison.Ordinal));
    }
}
