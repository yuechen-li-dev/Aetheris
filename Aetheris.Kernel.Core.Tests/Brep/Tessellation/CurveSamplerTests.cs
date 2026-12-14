using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Tests.Brep.Tessellation;

public sealed class CurveSamplerTests
{
    [Fact]
    public void CubicWithInflectionOnChordStaysWithinPresentationTolerance()
    {
        // The midpoint lies on the chord, so a midpoint-only test misses both lobes.
        var spline = new BSpline3Curve(3, [new(0, 0, 0), new(1, 2, 0), new(2, -2, 0), new(3, 0, 0)],
            [4, 4], [0, 1], "UNSPECIFIED", false, false, "PIECEWISE_BEZIER_KNOTS");
        var options = new DisplayTessellationOptions(double.Pi / 36, .005, 2, 1024) { Presentation = true };
        var points = CurveSampler.SampleBSpline(spline, new(0, 1), options);
        for (var i = 0; i <= 256; i++)
        {
            var p = spline.Evaluate(i / 256d);
            var distance = points.Zip(points.Skip(1), (a, b) =>
            {
                var ab = b - a;
                var t = double.Clamp((p - a).Dot(ab) / ab.Dot(ab), 0, 1);
                return (p - (a + ab * t)).Length;
            }).Min();
            Assert.InRange(distance, 0, options.ChordTolerance);
        }
    }

    [Fact]
    public void RepeatedEndpointHasTheOneSidedTangentInEitherDirection()
    {
        Point3D[] controls = [new(0, 0, 0), new(0, 0, 0), new(1, 0, 0), new(2, 1, 0)];
        var forward = new List<Vector3D>();
        var reverse = new List<Vector3D>();
        var samples = CurveSampler.SampleBezier(controls, DisplayTessellationOptions.Default, forward);
        var back = CurveSampler.SampleBezier(controls.Reverse().ToArray(), DisplayTessellationOptions.Default, reverse);
        Assert.Equal(samples.Count, forward.Count);
        Assert.Equal(back.Count, reverse.Count);
        Assert.True(forward[0].TryNormalize(out var start));
        Assert.True(reverse[^1].TryNormalize(out var end));
        Assert.Equal(new Vector3D(1, 0, 0), start);
        Assert.Equal(new Vector3D(-1, 0, 0), end);
    }
}
