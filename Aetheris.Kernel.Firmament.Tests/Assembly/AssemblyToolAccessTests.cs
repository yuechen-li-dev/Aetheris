using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class AssemblyToolAccessTests
{
    private static readonly string Source = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/AssemblyInterfaces/fastener-access.firmament"));
    private static readonly Lazy<AssemblyDisplayMeshDocument> Fixture = new(() =>
    {
        var result = new AssemblyM1Pipeline().Compile(Source);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        return AssemblyDisplayMeshExporter.Export(result);
    });
    private static readonly AssemblyDriveTool Socket = new("Socket",13,19,4,0.5);
    private static readonly AssemblyDriveTool Wrench = new("BoxWrench",13,19,4,0.5,75,8,6,-45,90);

    private static AssemblyRemovalResult Review(AssemblyDriveTool? tool, double x = 17, double y = 0, double z = 40,
        bool guardFirst = false, bool rotate = false)
    {
        var mesh = Fixture.Value;
        var items = mesh.Occurrences.Select(o =>
        {
            var m = (double[])o.Transform.Clone();
            if (o.Path == "Joint.Guard") (m[12],m[13],m[14]) = (x,y,z);
            if (rotate) for (int i = 0; i < 16; i += 4) (m[i],m[i+2]) = (-m[i+2],m[i]);
            return o with { Transform = m };
        }).ToArray();
        var steps = new List<AssemblyPull>();
        if (guardFirst) steps.Add(new("Joint.Guard","+Z"));
        steps.Add(new("Joint.Screw",rotate ? "-X" : "+Z") { Tool = tool });
        return AssemblyRemoval.Plan(mesh with { Occurrences = items, RemovalPlan = null },
            new("Service","Joint.Plate",true,steps));
    }

    [Fact]
    public void StandardBoltFitsButSocketWallAndSpecifiedMarginMatter()
    {
        Assert.Equal("Complete",Review(null,11).Status);
        var blocked = Review(Socket,11);
        Assert.Equal("Blocked",blocked.Status);
        var check = Assert.Single(blocked.ToolChecks!);
        Assert.Equal("Approach",check.Phase);
        Assert.Equal("Joint.Guard",check.Obstacle);
        Assert.Equal(-0.5,check.RadialGapMm!.Value,6);
        Assert.Equal("Blocked",Review(Socket,12).Status);
        Assert.Equal("Complete",Review(Socket,12.1).Status);
        Assert.Equal("Complete",Review(Socket with { OuterDiameter = 16.5 },11).Status);
        Assert.Equal("Unresolved",Review(Socket with { AcrossFlats = 12 }).Status);
        Assert.Equal("Unresolved",Review(Socket with { Engagement = 6 }).Status);
    }

    [Fact]
    public void ContinuousArcHitsGuardEvenThoughBothEndsAndAxialEntryFit()
    {
        var clear = Assert.Single(Fixture.Value.RemovalPlan!.ToolChecks!);
        Assert.Equal("Clear",clear.Status);
        Assert.Equal(5.192388,clear.RadialGapMm!.Value,5);
        foreach (var tool in new[] { Wrench, Wrench with { Start = 45, Swing = -90 } })
        {
            var check = Assert.Single(Review(tool).ToolChecks!);
            Assert.Equal("Blocked",check.Status);
            Assert.Equal("Swing",check.Phase);
            Assert.Equal("Joint.Guard",check.Obstacle);
        }
        Assert.Equal("Complete",Review(Wrench,z:52).Status);
        Assert.Equal("Complete",Review(Socket).Status);
        var ordered = Review(Wrench,guardFirst:true);
        Assert.Equal("Complete",ordered.Status);
        Assert.Contains(ordered.Steps[0].Id,Assert.Single(ordered.ToolChecks!).Witness!.RemovedIds);
    }

    [Fact]
    public void RaisedGuardCanBlockHandleEntryOrWithdrawalAndOffAxisGeometryUsesTheLocalFrame()
    {
        Assert.Equal("Handle entry", Assert.Single(Review(Wrench,y:-17,z:52).ToolChecks!).Phase);
        Assert.Equal("Handle withdrawal", Assert.Single(Review(Wrench,y:17,z:52).ToolChecks!).Phase);
        Assert.Equal("Blocked", Review(Socket,11,rotate:true).Status);
        var clear = Assert.Single(Review(Socket,rotate:true).ToolChecks!);
        Assert.Equal("Clear",clear.Status);
        Assert.Equal("-X",clear.Witness!.Direction);
        Assert.Equal(-45.3,clear.Witness.CenterMm[0],6);
    }

    [Fact]
    public void AdvisoryKeepsGeometryAndAssertFailsWithActionableDiagnostic()
    {
        var bad = Source.Replace("start: 45deg","start: -45deg");
        var advisory = new AssemblyM1Pipeline().Compile(bad);
        Assert.True(advisory.IsSuccess);
        Assert.Equal("Blocked",advisory.Ir!.RemovalPlan!.Status);
        Assert.Empty(advisory.Ir.RemovalPlan.Steps);
        var strict = new AssemblyM1Pipeline().Compile(bad.Replace("\nAssemblyPlan Service", "\nAssert AssemblyPlan Service"));
        Assert.False(strict.IsSuccess);
        var d = Assert.Single(strict.Diagnostics, d => d.Code == "assembly-tool-blocked");
        Assert.Contains("Joint.Guard",d.Message);
        Assert.Contains("socket",d.Message);
        Assert.NotNull(d.SourceSpan);
    }

    [Theory]
    [InlineData("tool: BoxWrench","tool: Unknown")]
    [InlineData("swing: 90deg","swing: 90mm")]
    [InlineData("swing: 90deg","swing: 0deg")]
    [InlineData("engagement: 4mm","")]
    [InlineData("clearance: 0.5mm","clearance: -0.1mm")]
    [InlineData("tool: BoxWrench","")]
    public void InvalidToolMustNeverSilentlyBecomeAPullOnly(string from, string to)
        => Assert.False(new AssemblyM1Pipeline().Compile(Source.Replace(from,to)).IsSuccess);
}
