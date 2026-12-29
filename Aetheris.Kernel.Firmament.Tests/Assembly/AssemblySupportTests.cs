using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class AssemblySupportTests
{
    private static readonly string Source = Read("supported-bridge");
    private static readonly string Fixed = Source.Replace("order: Flexible","order: Fixed");

    private static string Read(string name) => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        $"fixtures/Canonical/AssemblyInterfaces/{name}.firmament"));

    private static AssemblyRemovalResult Review(string source)
    {
        var result = new AssemblyM1Pipeline().Compile(source);
        Assert.True(result.IsSuccess,string.Join("\n",result.Diagnostics));
        return result.Ir!.RemovalPlan!;
    }

    [Fact]
    public void SidePullIsGeometricallyClearButLeavesLoadOutsideRemainingFootprint()
    {
        Assert.Equal("Stand.Left",Review(Fixed.Replace("gravity: -Z","")).Steps[0].Path);
        var plan = Review(Fixed);
        Assert.Equal("Blocked",plan.Status);
        Assert.Empty(plan.Steps);
        var lost = plan.Support!.Failure!;
        Assert.Equal("Stand.Left",lost.Removed);
        Assert.Equal("Stand.Bridge",lost.Part);
        Assert.Equal("Stand.Right",Assert.Single(lost.Supports));
        Assert.Equal(-16,lost.MarginMm!.Value,6);
        var strict = new AssemblyM1Pipeline().Compile(Fixed.Replace("AssemblyPlan Service","Assert AssemblyPlan Service"));
        Assert.False(strict.IsSuccess);
        Assert.Contains(strict.Diagnostics,d => d.Code == "assembly-support-blocked" &&
            d.Message.Contains("Tipping") && d.SourceSpan != null);
    }

    [Fact]
    public void RankedRepairChecksEveryRestingStateAndTheAutomaticTail()
    {
        var plan = Review(Source);
        Assert.Equal("Complete",plan.Status);
        Assert.Equal(["Stand.Bridge","Stand.Left","Stand.Right"],plan.Steps.Select(s => s.Path).ToArray());
        Assert.Contains("Tipping",Assert.Single(plan.OrderChanges!).Reason);
        Assert.Equal(new string?[] { null,"Stand.Bridge","Stand.Left" },plan.Support!.States.Select(s => s.Removed));
        Assert.All(plan.Support.States, c => Assert.Equal(6,c.MarginMm!.Value,6));
        var automatic = Review(Source[..Source.IndexOf("Remove SlideLeft",StringComparison.Ordinal)] + "}");
        Assert.Equal("Stand.Bridge",automatic.Steps[0].Path);
        Assert.Equal(3,automatic.Support!.States.Count);
    }

    [Fact]
    public void GravityFollowsTheSignedWorldDirection()
    {
        var result = new AssemblyM1Pipeline().Compile(Source);
        var mesh = AssemblyDisplayMeshExporter.Export(result);
        var rotated = mesh.Occurrences.Select(o =>
        {
            var m = (double[])o.Transform.Clone();
            for (int i = 0; i < 16; i += 4) (m[i+1],m[i+2]) = (-m[i+2],m[i+1]);
            return o with { Transform = m };
        }).ToArray();
        var request = new AssemblyPlanRequest("Side","Stand.Base",true,[new("Stand.Left","-X")]) { Gravity = "+Y" };
        var scene = mesh with { Occurrences = rotated, RemovalPlan = null };
        var loss = AssemblyRemoval.Plan(scene,request).Support!.Failure!;
        Assert.Equal("Stand.Bridge",loss.Part);
        Assert.Equal(-16,loss.MarginMm!.Value,6);
        var upsideDown = AssemblyRemoval.Plan(scene,request with { Gravity = "-Y" });
        Assert.Equal("Blocked",upsideDown.Status);
        Assert.Null(upsideDown.Support!.Failure!.Removed);
    }

    [Fact]
    public void PostOverAnOpenBoreHasNoSeatEvenWithOverlappingBoundingBoxes()
    {
        var source = Read("tool-inventory");
        var start = source.IndexOf("<Part Screw",StringComparison.Ordinal);
        var end = source.IndexOf("<Part Guard",StringComparison.Ordinal);
        var model = source[..start] + """
            <Part Post = Stop<H: 12mm>> Placement ImportedOccurrence = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,40,1]; </Part>
            """ + "\n" + source[end..source.IndexOf("ToolInventory Bench",StringComparison.Ordinal)] +
            "AssemblyPlan Check { base: Plate; gravity: -Z }";
        var plan = Review(model);
        Assert.Equal("Blocked",plan.Status);
        Assert.Equal("Joint.Post",plan.Support!.Failure!.Part);
        Assert.Empty(plan.Support.Failure.Supports);
    }

    [Fact]
    public void SingleSeatAndInitialGapCannotBeIgnored()
    {
        var gap = Review(Source.Replace("0,0,24,1","0,0,24.1,1"));
        Assert.Equal("Blocked",gap.Status);
        Assert.Null(gap.Support!.Failure!.Removed);
        Assert.Empty(gap.Support.Failure.Supports);
        var single = Fixed.Replace("-22,0,6,1","0,0,6,1").Replace("part: Left; direction: -X","part: Left; direction: -Y")
            .Replace("22,0,6,1","36,0,6,1").Replace("W: 68mm","W: 40mm");
        var plan = Review(single);
        Assert.Equal("Stand.Bridge",plan.Support!.Failure!.Part);
        Assert.Empty(plan.Support.Failure.Supports);
        Assert.Equal("Stand.Left",plan.Support.Failure.Removed);
    }

    [Fact]
    public void PlannerBacktracksWhenAnInitiallyStableMoveStrandsALaterOperation()
    {
        var model = Source.Replace("    </Assembly>", """
                <Part Center = Block<W: 12mm, D: 36mm, H: 18mm>> Placement ImportedOccurrence = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,6,1]; </Part>
            </Assembly>
            """).Replace("Remove SlideLeft","Remove PullCenter { part: Center; direction: -Y }\n    Remove SlideLeft")
            .Replace("part: Left; direction: -X","part: Left; direction: -X; requires: [Bridge]");
        var plan = Review(model);
        Assert.Equal("Complete",plan.Status);
        // Pulling the center first leaves a stable pair but neither end can
        // then slide out. The bridge must remain until Left is out.
        Assert.Equal(["Stand.Left","Stand.Bridge","Stand.Center","Stand.Right"],plan.Steps.Select(s => s.Path).ToArray());
        Assert.DoesNotContain(plan.Support!.States,c => c.Status != "Clear");
        Assert.Equal(4,plan.Support.States.Count);
        Assert.Equal("Stand.Left",plan.Support.States[1].Removed);
        Assert.Contains("dead end",plan.OrderChanges![0].Reason);
    }

    [Fact]
    public void LoadFromAnUpperPartCanOverturnAnOtherwiseCenteredShelf()
    {
        var shelf = """
            Units: mm
            Template<W: Length, H: Length> Struct Block { Box Stock { size: [W,20mm,H] } }
            Assembly Rack {
                <Assembly Rack>
                    <Part Foot = Block<W: 6mm, H: 6mm>></Part>
                    <Part Shelf = Block<W: 48mm, H: 2mm>> Placement ImportedOccurrence = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,6,1]; </Part>
                    <Part Weight = Block<W: 12mm, H: 20mm>> Placement ImportedOccurrence = [1,0,0,0, 0,1,0,0, 0,0,1,0, 14,0,8,1]; </Part>
                </Assembly>
                Anchor: Rack.Foot;
            }
            AssemblyPlan Service { base: Foot; gravity: -Z }
            """;
        var lost = Review(shelf).Support!.Failure!;
        Assert.Equal("Rack.Shelf",lost.Part);
        Assert.Null(lost.Removed);
        // Combined center is 14 * 240 / (240 + 96) = 10 mm from the axis.
        Assert.Equal(-7,lost.MarginMm!.Value,6);
        Assert.Equal("Complete",Review(shelf.Replace("14,0,8,1","0,0,8,1")).Status);
    }

    [Fact]
    public void RetainerCanVetoOtherwiseValidToolAccessRepair()
    {
        var bolt = Read("tool-inventory").Replace("order: Fixed","order: Flexible; gravity: -Z")
            .Replace("[-45deg, 45deg]","[-45deg]");
        var clear = Review(bolt);
        Assert.Equal("Joint.Guard",clear.Steps[0].Path);
        Assert.Equal("Joint.Screw",clear.Support!.States[1].Part);
        Assert.Equal("Joint.Plate",Assert.Single(clear.Support.States[1].Supports));
        var blocked = Review(bolt.Replace("part: Screw","part: Screw; requires: [Guard]"));
        Assert.Empty(blocked.Steps);
        Assert.Equal("Blocked",blocked.Status);
        Assert.Contains("requires Joint.Guard",blocked.Message);
        Assert.Equal("Swing",Assert.Single(blocked.ToolChecks!).Phase);
        Assert.Equal("Joint.Screw",blocked.Support!.Failure!.Part);
    }

    [Fact]
    public void CyclicRequirementsDoNotInventAnOrder()
    {
        var cyclic = Source.Replace("gravity: -Z","").Replace("part: Bridge","part: Bridge; requires: [Left]")
            .Replace("part: Left","part: Left; requires: [Bridge]");
        var plan = Review(cyclic);
        Assert.Empty(plan.Steps);
        Assert.Equal("Blocked",plan.Status);
        Assert.Contains("requires",plan.Support!.Failure!.Message);
    }

    [Theory]
    [InlineData("gravity: Down")]
    [InlineData("gravity: -Z; gravity: +X")]
    [InlineData("Remove R { part: Left; direction: -X; requires: [Left] }")]
    [InlineData("Remove R { part: Left; direction: -X; requires: [Other] }")]
    [InlineData("Remove R { part: Left; direction: -X; requires: [Right, Stand.Right] }")]
    [InlineData("Remove R { part: Left; direction: -X; requires: [] }")]
    public void MalformedSupportDoesNotFallBackToMotionOnly(string fields)
    {
        var model = Source[..Source.IndexOf("gravity: -Z",StringComparison.Ordinal)] + fields + " }";
        Assert.False(new AssemblyM1Pipeline().Compile(model).IsSuccess);
    }
}
