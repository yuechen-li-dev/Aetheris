using Aetheris.Kernel.Firmament.Analysis;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Pmi")]
public sealed class CrossedGageTests
{
    private static CrossedStudy Design(double interaction)
    {
        string[] parts = ["L", "H"], operators = ["A", "B"];
        var readings = from i in Enumerable.Range(0, 2)
                       from j in Enumerable.Range(0, 2)
                       from k in Enumerable.Range(1, 2)
                       select new GageReading(parts[i], operators[j], k,
                           10 + i*4 + j*2 + (i == j ? interaction : -interaction) + (k - 1.5));
        return new(parts, operators, 2, 8, readings.ToArray());
    }

    [Fact]
    public void StrongInteractionIsRetainedAndNegativeComponentsAreReported()
    {
        var s = Design(3);
        var result = CrossedGage.Analyze(s);
        Assert.Null(result.Reduced);
        Assert.Equal(new double[] { 32, 8, 72, 2, 114 }, result.Full.Select(x => x.Ss));
        Assert.Equal(144d, result.Full[2].F);
        var z = Math.Sqrt(144d/148);
        Assert.Equal(1 - 1.5*z + .5*z*z*z, result.Full[2].P!.Value, 12);
        Assert.Equal(36.25, result.Components[0].Variance);
        Assert.Equal(-16, result.Components[3].RawVariance);
        Assert.Equal(0, result.Components[3].Variance);
        Assert.Equal(-10, result.Components[5].RawVariance);
        Assert.Equal(1d, result.Ndc);
        var shifted = s.Readings.Reverse().Select(x => x with { Value = 1e10 + x.Value }).ToArray();
        var other = CrossedGage.Analyze(s with { Readings = shifted });
        Assert.Equal(result.Full, other.Full);
        Assert.Equal(result.Components, other.Components);
    }

    [Fact]
    public void AdditiveStudyPoolsUnlessInteractionExplicitlyRequested()
    {
        var s = Design(0);
        var result = CrossedGage.Analyze(s);
        Assert.Equal(1d, result.Full[2].P);
        Assert.Equal(5, result.Reduced![2].Df);
        Assert.Equal(.4, result.Components[1].Variance);
        Assert.Equal(80d, result.Reduced[0].F);
        Assert.Equal(20d, result.Reduced[1].F);
        var full = CrossedGage.Analyze(s with { KeepInteraction = true });
        Assert.Null(full.Reduced);
        Assert.Equal(-.25, full.Components[4].RawVariance);
        Assert.Equal(.5, full.Components[1].Variance);
    }

    [Fact]
    public void ConstantReadingsDoNotInventProbabilitiesOrCategories()
    {
        var s = Design(0);
        var result = CrossedGage.Analyze(s with { Readings = s.Readings.Select(x => x with { Value = 4 }).ToArray() });
        Assert.Null(result.Reduced);
        Assert.Null(result.Ndc);
        Assert.All(result.Full, x => Assert.Null(x.P));
        Assert.All(result.Components, x => Assert.Null(x.PercentStudy));
        Assert.NotEmpty(result.Warnings);
    }

    [Fact]
    public void IncompleteAmbiguousOrInvalidObservationsFailClosed()
    {
        var s = Design(0);
        var first = s.Readings[0];
        void Reject(CrossedStudy input) => Assert.Throws<ArgumentException>(() => CrossedGage.Analyze(input));
        Reject(s with { Readings = s.Readings[1..] });
        Reject(s with { Readings = [..s.Readings, first] });
        Reject(s with { Operators = ["A", "a"] });
        Reject(s with { Tolerance = 0 });
        Reject(s with { Trials = 1 });
        Reject(s with { Readings = [first with { Value = double.NaN }] });
        Reject(s with { Readings = [first with { Value = null }] });
        Reject(s with { Readings = [first with { Operator = "X" }] });
    }
}
