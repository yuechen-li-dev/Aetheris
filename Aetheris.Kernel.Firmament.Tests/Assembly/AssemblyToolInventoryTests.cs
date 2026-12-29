using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class AssemblyToolInventoryTests
{
    private static readonly string Source = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/AssemblyInterfaces/tool-inventory.firmament"));
    private static readonly string OnePose = Source.Replace("[-45deg, 45deg]", "[-45deg]");
    private static string Flexible(string source) => source.Replace("order: Fixed","order: Flexible");
    private static AssemblyRemovalResult Review(string source)
    {
        var result = new AssemblyM1Pipeline().Compile(source);
        Assert.True(result.IsSuccess, string.Join("\n",result.Diagnostics));
        return result.Ir!.RemovalPlan!;
    }

    [Fact]
    public void RejectsWrongSeatAndMidStrokeCollisionBeforeRankingAllowedPoses()
    {
        var plan = Review(Flexible(Source));
        Assert.Equal("Complete",plan.Status);
        Assert.Null(plan.OrderChanges);
        Assert.Equal("Joint.Screw",plan.Steps[0].Path);
        var check = Assert.Single(plan.ToolChecks!);
        Assert.Equal(45,check.Witness!.Dimensions.Start);
        Assert.Equal(5.192388,check.RadialGapMm!.Value,5);
        var decision = check.Decision!;
        Assert.Equal("Bench",decision.Inventory);
        Assert.Equal(2,decision.SelectedIndex);
        Assert.Equal("Unresolved",decision.Alternatives[0].Status);
        Assert.Equal("Swing",decision.Alternatives[1].Phase);
        Assert.Equal("Joint.Guard",decision.Alternatives[1].Obstacle);
        Assert.Equal("Ring13",decision.Alternatives[2].Name);
    }

    [Fact]
    public void ChoosesSlimSocketOnlyWherePreferredOneCannotClear()
    {
        var sockets = Flexible(Source).Replace("Tool Small12", """
            Tool Regular { kind: Socket; acrossFlats: 13mm; outerDiameter: 19mm }
            Tool Slim { kind: Socket; acrossFlats: 13mm; outerDiameter: 16.5mm }
            Tool Small12
            """);
        Assert.Equal(0,Assert.Single(Review(sockets).ToolChecks!).Decision!.SelectedIndex);
        var plan = Review(sockets.Replace("17,0,40,1","11,0,40,1"));
        Assert.Null(plan.OrderChanges);
        var check = Assert.Single(plan.ToolChecks!);
        Assert.Equal(1,check.Decision!.SelectedIndex);
        Assert.Equal(-0.5,check.Decision.Alternatives[0].RadialGapMm!.Value,6);
        Assert.Equal(0.75,check.RadialGapMm!.Value,6);
        Assert.Equal(16.5,check.Witness!.Dimensions.OuterDiameter);
    }

    [Fact]
    public void OnlyOptInCanRepairOrderAndPlaybackMatchesTheRecheckedState()
    {
        var blocked = Review(OnePose.Replace("order: Fixed",""));
        Assert.Equal("Blocked",blocked.Status);
        Assert.Empty(blocked.Steps);
        Assert.Null(Assert.Single(blocked.ToolChecks!).Decision!.SelectedIndex);
        var strict = OnePose.Replace("AssemblyPlan Service","Assert AssemblyPlan Service");
        var invalid = new AssemblyM1Pipeline().Compile(strict);
        Assert.False(invalid.IsSuccess);
        Assert.Contains(invalid.Diagnostics,d => d.Code == "assembly-tool-blocked" && d.Message.Contains("Flexible"));

        var plan = Review(Flexible(strict));
        Assert.Equal("Complete",plan.Status);
        var change = Assert.Single(plan.OrderChanges!);
        Assert.Equal("Joint.Guard",change.MovedFirst);
        Assert.Equal("Joint.Screw",change.Deferred);
        Assert.Equal("Swing",change.PreviousCheck!.Phase);
        Assert.Equal("Blocked",change.PreviousCheck.Status);
        Assert.Equal(change.MovedFirst,plan.Steps[0].Path);
        Assert.Equal(change.Deferred,plan.Steps[1].Path);
        var check = Assert.Single(plan.ToolChecks!);
        Assert.Equal("Clear",check.Status);
        Assert.Equal(-45,check.Witness!.Dimensions.Start);
        Assert.Equal(plan.Steps[0].Id,Assert.Single(check.Witness.RemovedIds));
        Assert.Contains("Install Joint.Screw before Joint.Guard",check.Message);
    }

    [Fact]
    public void CannotReverseAPullOrMoveAnUnlistedGuardOrInventATool()
    {
        var stuck = Review(Flexible(OnePose).Replace("part: Guard; direction: +Z","part: Guard; direction: -Z"));
        Assert.Equal("Blocked",stuck.Status);
        Assert.Contains("Joint.Plate",stuck.Message);
        Assert.Empty(stuck.Steps);
        Assert.Equal("Blocked",Review(Flexible(OnePose).Replace("Remove Lift { part: Guard; direction: +Z }","")).Status);
        var wrong = Review(Flexible(Source.Replace("acrossFlats: 13mm","acrossFlats: 12mm")));
        Assert.Equal("Unresolved",wrong.Status);
        Assert.Empty(wrong.Steps);
        Assert.Null(wrong.OrderChanges);
    }

    [Theory]
    [InlineData("inventory: Bench","inventory: Missing")]
    [InlineData("inventory: Bench","inventory: Bench; tool: Socket")]
    [InlineData("order: Fixed","order: Free")]
    [InlineData("Tool Small12","Tool Ring13")]
    [InlineData("[-45deg, 45deg]","[]")]
    [InlineData("[-45deg, 45deg]","[-45deg, 315deg]")]
    [InlineData("[-45deg, 45deg]","[-45mm]")]
    [InlineData("swing: 90deg","")]
    [InlineData("outerDiameter: 16mm","outerDiameter: 12mm")]
    public void InvalidInventoryIsNeverSilentlyIgnored(string before, string after)
        => Assert.False(new AssemblyM1Pipeline().Compile(Source.Replace(before,after)).IsSuccess);
}
