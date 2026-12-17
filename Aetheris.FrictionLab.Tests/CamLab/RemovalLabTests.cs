using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Firmament.FrictionLab.CamLab;

namespace Aetheris.FrictionLab.Tests.CamLab;

public sealed class RemovalLabTests
{
    private const string Mount = "Canonical/PMI/showcase-bearing-mount.firmament";

    private static RemovalReport Run(string fixture, Blank blank)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Aetheris.slnx"))) dir = dir.Parent;
        return RemovalLab.Inspect(Path.Combine(dir!.FullName, "fixtures", fixture), blank);
    }

    [Fact]
    public void MountBalancesWithCounterboreShouldersAndSeparatePerimeterBreak()
    {
        var report = Run(Mount, new(140, 100, 0, 32));
        Assert.Equal(new[] { 32d, 28, 14, 8, 7.5 }, report.Bands.Select(b => b.To));
        Assert.Equal(new[] { 1, 2, 8, 6, 6 }, report.Bands.Select(b => b.Regions.Length));
        Assert.Equal(0, report.ShadowVolume, 7);
        Assert.Equal(9, report.Features.Length);
        Assert.Equal(4, report.Features.Count(f => f.Kind == "Counterbore"));
        var seat = report.Features.Single(f => f.Name == "mountA");
        Assert.Equal((-53d, -33d, 6.6, 11d, 6.5), (seat.X!.Value, seat.Y!.Value, seat.Diameter!.Value,
            seat.SeatDiameter!.Value, seat.SeatDepth!.Value));
        var areas = report.Bands.SelectMany(b => b.Regions)
            .Where(r => r.Boundaries.Any(o => o.FeatureId == "hole:body.mountA")).Select(r => r.Area).ToArray();
        Assert.Equal(3, areas.Length);
        Assert.Equal(Math.PI * 5.5 * 5.5, areas[0], 7);
        Assert.Equal(areas[0], areas[1], 7);
        Assert.Equal(Math.PI * 3.3 * 3.3, areas[2], 7);
        var aroundHub = report.Bands[1].Regions.Single(r => r.Kind == "Exterior");
        Assert.Single(aroundHub.Region.Holes);
        Assert.Equal(14000 - Math.PI * 22 * 22, aroundHub.Area, 7);

        double recess = 16 * 40 - (4 - Math.PI) * 4 * 4;
        double mount = Math.PI * (3.3 * 3.3 * 7.5 + 5.5 * 5.5 * 6.5);
        double retained = 130 * 90 * 14 + Math.PI * 22 * 22 * 14 - Math.PI * 11 * 11 * 28 - 2 * recess * 6 - 4 * mount;
        Assert.Equal(448000 - retained, report.RemovalVolume, 6);
        // At height t above the chamfer root, lost area is 2t*(width+depth) - 4t².
        double chamfer = 130 + 90 - 4d / 3;
        Assert.Equal(new Deferred("perimeterBreak", "Chamfer", "stockOutline.Outer", 1, "Top"), Assert.Single(report.OutsideStack));
        Assert.Equal(chamfer, report.ResidualVolume, 6);
        Assert.Equal(retained - chamfer, report.StepVolume, 6);
    }

    [Fact]
    public void UndersidePocketIsFullyShadowedEvenWhenBlankMatchesFootprint()
    {
        var report = Run("Regression/Compose/Stock/UndersidePocket.firmament", new(6, 2, 0, 2));
        Assert.Equal(0.5, report.RemovalVolume, 7);
        Assert.Equal(0.5, report.ShadowVolume, 7);
        Assert.NotEmpty(report.Bands.Last().ShadowPath);
        Assert.Equal(0, report.ResidualVolume, 7);
    }

    [Fact]
    public void OverhangCanMaskOnlyPartOfALowerBand()
    {
        var report = Run("Regression/Compose/Stock/OverhangingTab.firmament", new(8, 4, -1, 2));
        Assert.Equal(6.5, report.ShadowVolume, 7);
        Assert.Equal(30.5, report.StepVolume, 7);
        Assert.Equal(65.5, report.RemovalVolume, 7);
    }

    [Fact]
    public void IsolatedCountersinkAccountsForTheConeSeparatelyFromTheCylindricalCore()
    {
        var report = Run("Regression/ComposeHoleFamilies/l-bracket-countersink.firmament",new(140,100,0,32));
        var sink = Assert.Single(report.Features,f => f.Kind == "Countersink");
        Assert.Equal(90d,sink.SinkAngle);
        Assert.Equal(36*Math.PI,report.Bands.SelectMany(b => b.Regions).Sum(r => r.ConicalVolume),7);
        Assert.Equal(report.Blank.Volume-report.StepVolume,report.RemovalVolume,5);
    }

    [Theory]
    [InlineData(Mount, 120, 32, "enclose the section")]
    [InlineData(Mount, 140, 14, "enclose the Compose stack in Z")]
    public void RefusesUnrepresentableCuts(string fixture, double width, double top, string reason)
    {
        var error = Assert.Throws<InvalidDataException>(() => Run(fixture, new(width, 100, 0, top)));
        Assert.Contains(reason, error.Message);
    }
}
