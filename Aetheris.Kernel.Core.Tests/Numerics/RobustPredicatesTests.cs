using static Aetheris.Kernel.Core.Numerics.RobustPredicates;

namespace Aetheris.Kernel.Core.Tests.Numerics;

public sealed class RobustPredicatesTests
{
    [Theory]
    [InlineData(26)]
    [InlineData(27)]
    [InlineData(28)]
    [InlineData(29)]
    [InlineData(30)]
    [InlineData(31)]
    public void CancellationPreservesWindingUnderPermutation(int k)
    {
        var u = double.ScaleB(1, -k);
        // Exact determinant is 1 - (1-u)(1+u) = u². The rounded product loses it from k=27.
        foreach (var shift in new[] { 0d, -8d, 131072d })
        {
            var a = (shift, shift);
            var b = (shift + 1, shift + 1 - u);
            var c = (shift + 1 + u, shift + 1);
            Assert.Equal(1, Orient2D(a, b, c));
            Assert.Equal(1, Orient2D(b, c, a));
            Assert.Equal(1, Orient2D(c, a, b));
            Assert.Equal(-1, Orient2D(b, a, c));
            Assert.Equal(-1, Orient2D(a, c, b));
            Assert.Equal(-1, Orient2D(c, b, a));
        }
    }

    [Fact]
    public void ExactCollinearityAndExtremeScales()
    {
        Assert.Equal(0, Orient2D((1, 2), (2, 4), (3, 6)));
        Assert.Equal(0, Orient2D((1, 2), (2, 4), (1, 2)));
        Assert.Equal(1, Orient2D((0, 0), (double.Epsilon, 0), (0, double.Epsilon)));
        Assert.Equal(-1, Orient2D((0, 0), (0, 1e300), (1e300, 0)));
        Assert.Equal(1, Orient2D((1, 1), (2, 2), (0, double.Epsilon)));
    }

    [Fact]
    public void CircleFilterKeepsAmbiguousDiagonals()
    {
        var a = (0d, 0d);
        var b = (1d, 0d);
        var c = (1d, 1d);
        Assert.True(FilteredInCircle(a, b, c, (0.5, 0.5)) > 0);
        Assert.True(FilteredInCircle(a, b, c, (0, 2)) < 0);
        Assert.Equal(0, FilteredInCircle(a, b, c, (0, 1)));
        Assert.Equal(0, FilteredInCircle(a, b, c, (0, double.BitDecrement(1))));
    }
}
