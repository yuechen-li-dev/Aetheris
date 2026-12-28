using System.Text.Json;
using Aetheris.Kernel.Firmament;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI.Tests;

[Trait("Suite","Cnc")]
public sealed class CncFixtureTests : CncControllerFixture
{
    private static readonly string Part = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        "../../../../fixtures/Canonical/PMI/showcase-bearing-mount.firmament"));
    private static readonly Lazy<FirmamentStepExportResult> Bearing = new(()=>Compile(File.ReadAllText(Part)));
    private static FirmamentStepExportResult Compile(string text)
    {
        var result = FirmamentBuildAndExport.CompileSource(text);
        Assert.True(result.IsSuccess,string.Join(" ",result.Diagnostics.Select(d=>d.Message)));
        return result.Value;
    }

    [Fact]
    public void BearingScopeCoversEverySiteAndUsesRealDatumOrderAndDepthReferences()
    {
        var planner = new InspectionFixture(Bearing.Value);
        var report = planner.Review(Compile(planner.Generate()),new());
        Assert.False(report.NeedsReview);
        Assert.Equal([3,5,6],report.RankByDatum);
        Assert.Equal(["A","A","A","B","B","C"],report.Locators.Select(l=>l.Datum));
        Assert.Equal(28,report.Checks.Length);
        Assert.Equal(9,report.Notes.Length);
        Assert.All(report.Checks,c=>Assert.NotEmpty(c.Touches));
        var seats = report.Checks.Single(c=>c.Item.Kind=="counterbore depth").Touches.GroupBy(t=>t.Site).ToArray();
        Assert.Equal(4,seats.Length);
        Assert.All(seats,g=>Assert.Equal([7.5,14.0],g.Select(t=>t.Contact.Z)));
        Assert.Equal(4,report.Checks.Single(c=>c.Item.Kind=="chamfer").Touches.Length);
        var underside = report.Checks.Single(c=>c.Item.Kind=="Flatness");
        Assert.All(underside.Touches,t=>{ Assert.Equal(0,t.Contact.Z); Assert.True(t.Entry.Z<0 && t.Entry.Z>report.Plate.Top); });
    }

    [Fact]
    public void ChangingDatumOrderReorientsStopsAndMixedFramesRefuse()
    {
        var text = File.ReadAllText(Part);
        var model = Compile(text.Replace("[A, B, C]","[A, C, B]"));
        var planner = new InspectionFixture(model,["MountLocation"]);
        var report = planner.Review(Compile(planner.Generate()),new());
        Assert.False(report.NeedsReview);
        Assert.Equal(["A","C","B"],report.Locators.Select(l=>l.Datum).Distinct());
        Assert.Equal(-45,report.Locators[3].Contact.Y);
        var mixed = Compile(text.Replace("[A, B, C] modifiers","[A, C, B] modifiers"));
        Assert.Throws<InvalidDataException>(()=>new InspectionFixture(mixed));
        Assert.Throws<InvalidDataException>(()=>new InspectionFixture(model,["Typo"]));
    }

    [Fact]
    public void LimitedProbeAndMissingDatumAccessCannotPassByCountingOnlyHits()
    {
        var planner = new InspectionFixture(Bearing.Value);
        var fixture = Compile(planner.Generate());
        var top = planner.Review(fixture,new(TopOnly:true));
        Assert.Equal(["A","BlockThickness","MountingFace"],top.Checks.Where(c=>!c.Reachable).Select(c=>c.Item.Name));
        Assert.Contains("datum A",top.Checks.Single(c=>c.Item.Name=="MountLocation").Review);
        var subset = new InspectionFixture(Bearing.Value,["MountSize"]);
        var large = subset.Review(fixture,new(BallDiameter:7));
        Assert.True(large.Located && large.NeedsReview);
        Assert.Equal(4,large.Checks.Single(c=>!c.Reachable).Blockers.Length);
        Assert.Contains("MountLocation",large.Omitted);
        var shortProbe = subset.Review(fixture,new(Reach:8));
        Assert.Contains(shortProbe.Checks.SelectMany(c=>c.Blockers),b=>b.Contains("usable reach"));
        Assert.Throws<InvalidDataException>(()=>subset.Review(fixture,new(StemDiameter:2)));
    }

    [Fact]
    public void MissingLimitsAreIndependentOfGeometricAccess()
    {
        var text = File.ReadAllText(Part);
        var model = Compile(text[..text.IndexOf("Assert ToleranceStackup",StringComparison.Ordinal)] +
            text[text.IndexOf("Pmi {",StringComparison.Ordinal)..].Replace("GeneralTolerance { policy: Prototype }",""));
        var planner = new InspectionFixture(model,["BlockWidth"]);
        var report = planner.Review(Compile(planner.Generate()),new());
        Assert.True(report.AllReachable && report.Located && report.NeedsReview);
        Assert.Contains("tolerance",report.Checks.Single(c=>c.Item.Name=="BlockWidth").Review);
    }

    [Fact]
    public void PinnedStepWithOverlayPreservesTheSingleNamedAxisWithoutComposeHistory()
    {
        var dir = Path.GetDirectoryName(Job())!;
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"../../../../fixtures/Canonical/CNC/step-drill-plate.firmament"));
        var step = Compile(source[..source.IndexOf("Hole<Countersink>",StringComparison.Ordinal)]+"}\n}").StepText;
        var path = Path.Combine(dir,"drill.step");
        File.WriteAllText(path,step);
        var faces = step.Split('\n').Where(line=>line.Contains("=ADVANCED_FACE(")).Select(line=>line.Split('=')[0]).ToArray();
        var overlay = Path.Combine(dir,"overlay.firmament");
        File.WriteAllText(overlay,$$"""
            Model ImportedPlate {
                units: mm
                InlineStep part { path: "drill.step" sha256: "{{Hash(path)}}" geometryOnly: true }
                Recognize part {
                    Region Fixing { kind: HoleShaft stepFaceEntities: ["{{faces[7]}}"] }
                }
                Pmi {
                    Datum P { target: part.face("{{faces[0]}}") }
                    Datum Q { target: part.face("{{faces[6]}}") }
                    Datum R { target: part.face("{{faces[3]}}") }
                    HoleDiameter Size { target: part.region("Fixing") value: 6mm tolerance: PlusMinus(0.1mm, 0mm) }
                    Position Location { target: part.region("Fixing") tolerance: 0.2mm zone: Cylindrical datumRefs: [P, Q, R] }
                }
            }
            """);
        var report = Run(0,"inspection-fixture",overlay,"--output",Path.Combine(dir,"imported")).GetProperty("report");
        var checks = report.GetProperty("checks");
        Assert.Equal(5,checks.GetArrayLength());
        var axis = checks[4].GetProperty("item").GetProperty("basicAxes")[0];
        Assert.Contains("Fixing",axis.GetProperty("target").GetString());
        Assert.Equal(12,axis.GetProperty("x").GetDouble());
        Assert.Equal(23,axis.GetProperty("y").GetDouble());
    }

    [Fact]
    public void GeometryOnlyTrialIsExplicitAndIncludesBothRecesses()
    {
        var source = File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"../../../../fixtures/Canonical/CNC/step-drill-plate.firmament"));
        var step = Compile(source).StepText;
        CncSetupProposal.FromStep(step,out var part,true,true);
        var model = FirmamentBuildAndExport.CompileSource(part,".",new Dictionary<string,string>{{"supplier.step",step}}).Value;
        Assert.Throws<InvalidDataException>(()=>new InspectionFixture(model));
        var trial = new InspectionFixture(model,allowAccessTrial:true);
        var nest = Compile(trial.Generate());
        var report = trial.Review(nest,new());
        Assert.True(report.GeometryOnly && report.Located);
        Assert.True(report.AllReachable,string.Join(" | ",report.Checks.SelectMany(c=>c.Blockers)));
        var hits = report.Checks.SelectMany(c=>c.Touches).ToArray();
        Assert.Contains(hits,t=>t.Surface=="Seat");
        var cone = hits.Where(t=>t.Surface=="Conical seat").ToArray();
        Assert.True(cone.Length>=6);
        foreach (var touch in cone)
        {
            var p = touch.Contact;
            Assert.Equal(p.Z-1,double.Hypot(p.X-20,p.Y-5),6);
            Assert.True(touch.Center.Z>p.Z);
        }
        Assert.True(trial.Review(nest,new(TopOnly:true)).NeedsReview);
        Assert.False(new InspectionFixture(Bearing.Value,allowAccessTrial:true).Review(
            Compile(new InspectionFixture(Bearing.Value).Generate()),new()).GeometryOnly);
    }

    [Theory]
    [InlineData("[-39mm, -27mm]","[0mm, 0mm]","solid datum")]
    [InlineData("[0mm, 27mm]","[0mm, -27mm]","rank 5")]
    [InlineData("[-68mm, -24.3mm]","[-69mm, -24.3mm]","gap")]
    [InlineData("[-68mm, -24.3mm]","[-67mm, -24.3mm]","out of the part")]
    public void CompiledEditsDetermineActualContactAndRank(string before,string after,string diagnostic)
    {
        var planner = new InspectionFixture(Bearing.Value,["BoreSize"]);
        var report = planner.Review(Compile(planner.Generate().Replace(before,after)),new());
        Assert.False(report.Located);
        Assert.Contains(report.Problems,p=>p.Contains(diagnostic));
    }

    [Fact]
    public void CliProducesRecheckableSourceAndPreservesFailedClearanceEvidence()
    {
        var dir = Path.GetDirectoryName(Job())!;
        var dest = Path.Combine(dir,"generated");
        Run(0,"inspection-fixture",Part,"--output",dest);
        Assert.Contains("MANIFOLD_SOLID_BREP",File.ReadAllText(Path.Combine(dest,"fixture.step")));
        var path = Path.Combine(dest,"fixture.firmament");
        var edited = File.ReadAllText(path).Replace("lift: Length = 18mm","lift: Length = 1mm");
        File.WriteAllText(path,edited);
        Run(1,"inspection-fixture",Part,"--output",dest);
        Assert.Equal(edited,File.ReadAllText(path));
        var low = Path.Combine(dir,"low");
        var report = Run(1,"inspection-fixture",Part,"--output",low,"--fixture",path,"--select","MountingFace").GetProperty("report");
        Assert.True(report.GetProperty("located").GetBoolean());
        Assert.False(report.GetProperty("allReachable").GetBoolean());
        Assert.Contains("increase the lift",File.ReadAllText(Path.Combine(low,"inspection.json")));
        Assert.True(File.Exists(Path.Combine(low,"review.html")));
        File.WriteAllText(path,edited.Replace("[-39mm, -27mm]","[0mm, 0mm]"));
        var invalid = Path.Combine(dir,"invalid");
        Run(1,"inspection-fixture",Part,"--output",invalid,"--fixture",path);
        Assert.False(File.Exists(Path.Combine(invalid,"fixture.step")));
    }
}
