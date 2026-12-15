using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Continuum.Cir;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class CncSweptStockTests
{
    private static SweptStock Stock() =>
        new(new SdfContinuumRegion(new("stock"), new SdfBoxNode(20,20,10)), 0.1);

    [Theory]
    [InlineData(-2, 4, 70, 50)]
    [InlineData(2, -4, 70, 50)]
    [InlineData(-4, -2, 50, 70)]
    [InlineData(4, 2, 50, 70)]
    public void TaperedLapsStartOutsideAndJoinTheExactHubRim(double x, double y, double halfX, double halfY)
    {
        var area = new MillArea(new([],true),new(x,y),halfX,halfY,22,new(0,0));
        var stock = new MillStock(area,-4,-18);
        var (moves,_) = IslandClearing.Generate(area,6,.2,3.6,new(stock.Initial(.2),6,-7),HubReserve.Tapered);
        var start = moves[0].Start;
        Assert.Equal(7,Math.Max(Math.Abs(start.X)-halfX,Math.Abs(start.Y)-halfY),7);
        Assert.Equal(28.2,moves[^1].End.Distance(area.Center),7);
        Assert.Contains(moves,m => m.Center == area.Center && m.Start.Distance(area.Center) > 28.21);
        for (int i = 0; i < moves.Length; i++)
        {
            var m = moves[i];
            if (i > 0) Assert.Equal(moves[i-1].End,m.Start);
            if (m.Center is { } center) Assert.Equal(m.Start.Distance(center),m.End.Distance(center),7);
            var gap = m.Center == null ? MillSweep.LineDistance(m,area.Center) : MillSweep.ArcDistance(m,area.Center);
            Assert.True(gap >= 28.2-1e-7);
        }
        var links = MillLinking.Build(area,5,-4,"Rough",[-7],[moves],6,.2,-17.9,.2);
        Assert.Equal(start,Assert.Single(links,l => l.Kind == "Outside").End);
        Assert.DoesNotContain(links,l => l.Kind == "SideFeed");
    }

    [Fact]
    public void LeadingContactDistinguishesSlotHalfImmersionAndOpenStock()
    {
        var stock = Stock();
        var probe = new ContactProbe(stock,2,3);
        MillMove Line(double y) => new(new(-12,y),new(12,y));
        Assert.Equal(180,probe.Peak([Line(0)],false));
        Assert.Equal(90,probe.Peak([Line(10)],false));
        Assert.Equal(0,probe.Peak([Line(13)],false));
        stock.Subtract(new(Line(0),3,3,2.5),new double[1]);
        Assert.Equal(0,probe.Peak([Line(0)],true));
        Assert.Equal(180,new ContactProbe(stock,2,2).Peak([Line(0)],false));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void RollingCornerClearanceUsesTheTrimmedArc(int side)
    {
        var turn = new MillMove(new(9,2),new(5,2+side*4),new(5,2),side*Math.PI/2);
        Assert.Equal(1,MillSweep.ArcDistance(turn,new(8,2+side*4)),9);
        Assert.Equal(4,MillSweep.ArcDistance(turn,new(5,2)),9);
        Assert.Equal(Math.Sqrt(32),MillSweep.ArcDistance(turn,new(1,2)),9);
    }

    [Fact]
    public void RecutIsAirAndDepthIncrementOnlyChargesFreshMaterial()
    {
        var stock = Stock();
        var untouched = stock.Fork();
        var line = new MillMove(new(-5,0), new(5,0));
        var bins = new double[10];
        stock.Subtract(new(line,3,3,1), bins);
        var volume = bins.Sum();
        Assert.InRange(volume, (20 + Math.PI)*2 - 0.1, (20 + Math.PI)*2 + 0.1);
        Assert.True(bins[0] > bins[1]);
        Assert.Equal(ContinuumPointClassification.Inside, untouched.Classify(new(0.021,0,4)));
        Assert.Equal(ContinuumPointClassification.Outside, stock.Classify(new(0.021,0,4)));
        Array.Clear(bins);
        stock.Subtract(new(line,3,3,1), bins);
        Assert.Equal(0, bins.Sum());
        stock.Subtract(new(line,2,2,1), bins);
        Assert.Equal(volume/2, bins.Sum(), 8);
        Assert.Equal(ContinuumPointClassification.Boundary, stock.Classify(new(0.021,0,2)));
    }

    [Fact]
    public void DescendingRampCutsToLastDiskContact()
    {
        var stock = Stock();
        stock.Subtract(new(new(new(-5,0),new(5,0)),5,0,1), new double[1]);
        // At x=0, the trailing edge leaves at x=1, 60% through the ramp.
        Assert.Equal(ContinuumPointClassification.Boundary, stock.Classify(new(0,0,2)));
        Assert.Equal(ContinuumPointClassification.Inside, stock.Classify(new(0,0,1.99)));
        Assert.Equal(ContinuumPointClassification.Outside, stock.Classify(new(0,0,2.01)));
        Assert.Equal(ContinuumPointClassification.Inside, stock.Classify(new(0,1.01,4)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void SignedArcSweepsAnnulusWithBothCaps(int side)
    {
        var stock = Stock();
        var bins = new double[8];
        stock.Subtract(new(new(new(5,0),new(0,side*5),new(0,0),side*Math.PI/2),4,4,1),bins);
        Assert.InRange(bins.Sum(), 6*Math.PI-0.15, 6*Math.PI+0.15);
        Assert.Equal(ContinuumPointClassification.Outside, stock.Classify(new(3,side*4,4.5)));
        Assert.Equal(ContinuumPointClassification.Inside, stock.Classify(new(3,-side*4,4.5)));
        Assert.Equal(ContinuumPointClassification.Outside, stock.Classify(new(-0.9,side*5,4.5)));
        Assert.Equal(ContinuumPointClassification.Inside, stock.Classify(new(0,0,4.5)));
    }
}
