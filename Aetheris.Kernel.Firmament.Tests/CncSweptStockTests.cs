using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Continuum.Cir;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class CncSweptStockTests
{
    private static SweptStock Stock() =>
        new(new SdfContinuumRegion(new("stock"), new SdfBoxNode(20,20,10)), 0.1);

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
