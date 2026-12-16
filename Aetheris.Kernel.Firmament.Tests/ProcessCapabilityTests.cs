using Aetheris.Kernel.Firmament.Analysis;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Pmi")]
public sealed class ProcessCapabilityTests
{
    private static CapabilityStudy Run(IEnumerable<double> values, int size = 4)
        => new(values.Select(x => new ProcessReading(x,"A")).ToArray(), size, 22, 22.021, null, false,
            new(1.33,100,false), true,true,true,"Consecutive pieces","Test review","Test",.0001);

    [Fact]
    public void BoreDriftIsVisibleWithNoObservedDefects()
    {
        var data = from i in Enumerable.Range(0,25)
                   from j in Enumerable.Range(0,4)
                   select 22 + (10.5 + (i-12)*2d/3 + j-1.5)/1000;
        var r = ProcessCapability.Analyze(Run(data));
        Assert.Equal(0,r.Below+r.Above);
        Assert.Equal(2.711088,r.Within.Critical!.Value,6);
        Assert.Equal(.705565,r.Overall.Critical!.Value,6);
        Assert.Equal("Hold",r.Decision);
        Assert.Contains(6,r.Location.Trends);
        Assert.Contains(9,r.Location.Runs);
        Assert.Contains(1,r.Location.Outside);
    }

    [Fact]
    public void OneSidedIndicesKeepNegativeValuesAndUndefinedWidths()
    {
        var s = Run(Enumerable.Range(1,100).Select(i=>22.025+i*.0001));
        var a = ProcessCapability.Analyze(s with { Lower = null });
        Assert.Null(a.Overall.Potential);
        Assert.Null(a.Within.Lower);
        Assert.Equal(a.Within.Upper,a.Within.Critical);
        Assert.True(a.Overall.Critical < 0);
        Assert.Equal(100,a.Above);
        var b = ProcessCapability.Analyze(s with { Upper = null });
        Assert.Null(b.Overall.Upper);
        Assert.Equal(b.Overall.Lower,b.Overall.Critical);
        Assert.True(b.Within.Critical > 0);
    }

    [Fact]
    public void OrderedSinglesUseAdjacentMovingRanges()
    {
        var r=ProcessCapability.Analyze(Run([1,2,4,3],1));
        Assert.Equal(2,r.Spread.Start);
        Assert.Equal(new double[]{1,2,1},r.Spread.Points);
        Assert.Equal(4d/3/1.128,r.Within.Sigma,12);
        Assert.Equal(3.267*4/3,r.Spread.Ucl,12);
        Assert.Equal(2.5-3*r.Within.Sigma,r.Location.Lcl,12);
        Assert.Null(r.Within.Lower95);
        Assert.Equal("Hold",r.Decision);
    }

    [Fact]
    public void MixedOrNonNormalInputCannotQualify()
    {
        var s=Run(Enumerable.Range(0,100).Select(i=>22.005+(i%5==0?.01:0)+i*.000001));
        var r=ProcessCapability.Analyze(s);
        Assert.True(r.AdjustedAd>.752);
        Assert.Contains(r.Holds,h=>h.Contains("Normality"));
        var mixed=s with { Readings=s.Readings.Select((v,i)=>i%2==0?v:v with { Stream="B" }).ToArray() };
        Assert.Contains(ProcessCapability.Analyze(mixed).Holds,h=>h.Contains("Mixed"));
    }

    [Fact]
    public void RejectIncompleteOrMalformedDataAndAvoidInfiniteIndices()
    {
        var s=Run(Enumerable.Repeat(22.010,100));
        var r=ProcessCapability.Analyze(s);
        Assert.Null(r.Within.Critical);
        Assert.Null(r.Overall.Potential);
        Assert.Null(r.AdjustedAd);
        Assert.Equal("Hold",r.Decision);
        void Reject(CapabilityStudy study) => Assert.Throws<ArgumentException>(()=>ProcessCapability.Analyze(study));
        Reject(s with { Lower=null,Upper=null });
        Reject(s with { Lower=23 });
        Reject(s with { Target=21 });
        Reject(s with { Size=3 });
        Reject(s with { Readings=[..s.Readings[1..], new(null,"A")] });
        Reject(s with { Readings=[..s.Readings[1..], new(double.NaN,"A")] });
    }
}
