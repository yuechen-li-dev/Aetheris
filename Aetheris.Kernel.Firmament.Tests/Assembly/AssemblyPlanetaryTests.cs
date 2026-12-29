using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

[Trait("Suite", "Assembly")]
public sealed class AssemblyPlanetaryTests
{
    private static string Stage => File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath(
        "fixtures/Canonical/AssemblyInterfaces/planetary-drive.firmament"));

    [Fact]
    public void FollowsTheSunAcrossTurnsReverseAndRandomAccess()
    {
        var result = new AssemblyM1Pipeline().Compile(Stage);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics));
        var ir = result.Ir!;
        foreach (double input in new[] { 1440, -360, 0, 35, 720, 360, 2520 })
        {
            var pose = AssemblyKinematics.Evaluate(ir, new Dictionary<string,double> { ["Drive.Sun"] = input });
            Assert.True(pose.IsSuccess, string.Join("\n", pose.Diagnostics));
            Assert.Equal(input / 4, pose.State["Drive.Carrier"], 10);
            Assert.Equal(-3 * input / 4, pose.State["Drive.Planet1"], 10);
            double[] At(string path) => pose.Instances.Single(i => i.Path.ToString() == "Reduction." + path)
                .ResolvedTransform!.Matrix.ToArray();
            Assert.Equal(1, At("FixedRing")[0], 10);
            double orbit = input * Math.PI / 720;
            foreach (var (wheel, x) in new[] { ("Left.Wheel", -40), ("Right.Wheel", 40) })
            {
                var m = At(wheel);
                Assert.Equal(x * Math.Cos(orbit), m[12], 8);
                Assert.Equal(x * Math.Sin(orbit), m[13], 8);
                Assert.Equal(Math.Cos(-2 * orbit), m[0], 10);
                Assert.Equal(Math.Sin(-2 * orbit), m[1], 10);
            }
        }
        Assert.Equal(360, AssemblyMotion.Evaluate(ir, "Turn", 4, preserveEndpoint: true).State["Drive.Carrier"]);
        Assert.Equal(0, AssemblyMotion.Evaluate(ir, "Turn", 4).State["Drive.Carrier"]);
        Assert.Equal(90, AssemblyMotion.Evaluate(ir, "Turn", 5).State["Drive.Carrier"]);
        var conflict = AssemblyKinematics.Evaluate(ir, new Dictionary<string,double> { ["Drive.Carrier"] = 90 });
        Assert.Contains(conflict.Diagnostics, d => d.Code == "assembly-coupling-derived-write");

        // A controlled probe reports a hit at the quarter turn. Neither operand has
        // its own track, so ignoring the follower's travel would stop at the midpoint.
        var stage = ir.Planetary!;
        var sweep = AssemblyClearanceSweep.Check(ir, result.Geometry!,
            ir.Instances.Single(i => i.StableId == stage.Carrier), ir.Instances.Single(i => i.StableId == stage.Ring),
            "Turn", 0.1, 0, (time, _, _) => new(time == 1 ? 0 : 1, time == 1 ? 1 : 0,
                new(0,0,0), new(0,0,0), "test", "test", "arm", "ring"));
        Assert.Equal(1, sweep.Evidence.WitnessSeconds);
        Assert.Null(sweep.Evidence.ClearanceLowerBoundMm);
    }

    [Theory]
    [InlineData("target: Drive.Sun.angle", "target: Drive.Planet1.angle", "assembly-coupling-derived-write")]
    [InlineData("sun: Input", "sun: Left.Wheel", "assembly-coupling-invalid")]
    [InlineData("fixed: Ring", "fixed: Sun", "assembly-coupling-invalid")]
    [InlineData("1440deg", "360deg", "assembly-motion-loop-discontinuous")]
    public void RejectsInvalidRolesCompetingDriversAndIncompleteLoops(string before, string after, string code)
    {
        var result = new AssemblyM1Pipeline().Compile(Stage.Replace(before, after));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == code && d.SourceSpan != null);
    }
}
