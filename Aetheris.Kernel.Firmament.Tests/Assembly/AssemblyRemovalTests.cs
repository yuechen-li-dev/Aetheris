using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class AssemblyRemovalTests
{
    private const string Pair = """
        Units: mm
        Template<R: Length> Struct Pin {
            Circle2 Rim { center: [0mm,0mm]; radius: R }
            Profile Cap { Loop Outer { Rim |> TraceLoop } }
            Extrude Body { profile: Cap; from: 0mm; to: 5mm }
        }
        Assembly Mount {
            <Assembly Mount>
                <Part A = Pin<R:8mm>></Part>
                <Part B = Pin<R:8mm>> Placement ImportedOccurrence = [1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,5,1]; </Part>
            </Assembly>
            Anchor: Mount.A;
        }

        """;

    [Theory]
    [InlineData("Assert ", "-Z", false, "Blocked")]
    [InlineData("", "-Z", true, "Blocked")]
    [InlineData("Assert ", "+Z", true, "Complete")]
    public void AssertionControlsAdmissionAndAlwaysNamesTheBlocker(string modifier, string axis, bool succeeds, string status)
    {
        var result = new AssemblyM1Pipeline().Compile(Pair + modifier +
            "AssemblyPlan Service { base: A; Remove First { part: B; direction: " + axis + " } }");
        Assert.Equal(succeeds, result.IsSuccess);
        Assert.Equal(status, result.Ir?.RemovalPlan?.Status);
        if (status == "Blocked")
        {
            var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "assembly-plan-blocked");
            Assert.Contains("Mount.A blocks", diagnostic.Message);
            Assert.NotNull(diagnostic.SourceSpan);
            Assert.Empty(result.Ir!.RemovalPlan!.Steps);
        }
        if (succeeds)
            Assert.Equal(status, AssemblyDisplayMeshExporter.Export(result).RemovalPlan?.Status);
    }

    [Theory]
    [InlineData("base: C")]
    [InlineData("base: A; Remove Bad { part: A; direction: +X }")]
    [InlineData("base: A; Remove Bad { part: B; direction: X }")]
    [InlineData("base: A; Remove Bad { part: B; direction: +Y; extra: true }")]
    public void MalformedRequestsCannotPassByFallingBackToAutomatic(string fields)
    {
        var result = new AssemblyM1Pipeline().Compile(Pair + "Assert AssemblyPlan Service { " + fields + " }");
        Assert.False(result.IsSuccess);
    }

    private static AssemblyDisplayMeshDefinition Box(double thickness = 1) => new("box", "box",
        [0,0,0, 1,0,0, 1,1,0, 0,1,0, 0,0,thickness, 1,0,thickness, 1,1,thickness, 0,1,thickness], [],
        [0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7]);

    private static AssemblyDisplayMeshOccurrence At(string name, double x, double y, double z, string definition = "box")
        => new(name, name, null, definition, [1,0,0,0, 0,1,0,0, 0,0,1,0, x,y,z,1]);

    private static AssemblyDisplayMeshDocument Scene(params AssemblyDisplayMeshOccurrence[] occurrences)
        => new("aetheris/assembly-display-mesh/1", "test", "mm", [Box(), Box(0.001) with { Id = "foil" }], occurrences);

    [Fact]
    public void ThinMidStrokeObstructionBlocksButSlidingFaceContactIsAllowed()
    {
        var check = new AssemblyPlanRequest("lift", "fixed", true, [new("panel", "+Z")]);
        var scene = Scene(At("panel",0,0,0), At("fixed",0.99,0,12.345,"foil"));
        var blocked = AssemblyRemoval.Plan(scene, check);
        Assert.Equal("Blocked", blocked.Status);
        Assert.Contains(new AssemblyBlock("panel","+Z","fixed"), blocked.Blocks);
        Assert.Equal("Complete", AssemblyRemoval.Plan(
            Scene(At("panel",0,0,0), At("fixed",1,0,12.345,"foil")), check).Status);
    }

    [Fact]
    public void SixStopsTrapTheInnerPartUntilAStopIsMoved()
    {
        var scene = Scene(At("core",0,0,0), At("base",0,0,-2), At("lid",0,0,2),
            At("left",-2,0,0), At("right",2,0,0), At("front",0,2,0), At("back",0,-2,0));
        var plan = new AssemblyPlanRequest("service", "base", true, [new("core", "+Z")]);
        var blocked = AssemblyRemoval.Plan(scene, plan);
        Assert.Equal(6, blocked.Blocks.Count);
        Assert.Empty(blocked.Steps);
        var result = AssemblyRemoval.Plan(scene, plan with { Prefix = [new("lid","+Z"),new("core","+Z")] });
        Assert.Equal("Complete", result.Status);
        Assert.Equal(6, result.Steps.Count);
        Assert.True(result.Steps[0].OffsetMm[2]+2 > result.Steps[1].OffsetMm[2]+1);
        Assert.Equal("Complete", AssemblyRemoval.PrepareViewer(scene).RemovalPlan?.Status);
        Assert.Equal("Unresolved", AssemblyRemoval.Plan(scene with { Definitions = [Box() with { Indices = Box().Indices[3..] }] }).Status);
    }
}
