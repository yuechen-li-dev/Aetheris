using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Tests.Brep.Tessellation;

public sealed class StepPreviewRegressionTests
{
    [Fact]
    public void EarFlipsAcrossOneNeighbourButNeverAcrossANonManifoldSide()
    {
        Point3D[] vertices = [new(0, 0, 0), new(1, 0, 0), new(.5, 0, 1), new(0, 1, 0), new(0, -1, 0)];
        var patch = new DisplayFaceMeshPatch(new(1), vertices,
            Enumerable.Repeat(new Vector3D(0, 0, 1), vertices.Length).ToArray(), [0, 1, 2, 1, 0, 3]);
        var flipped = UprightEars.Remove(patch);
        Assert.Equal(new[] { 1, 2, 3, 2, 0, 3 }, flipped.TriangleIndices);
        Assert.Same(flipped, UprightEars.Remove(flipped));
        var triple = patch with { TriangleIndices = [.. patch.TriangleIndices, 1, 0, 4] };
        Assert.Same(triple, UprightEars.Remove(triple));
    }

    [Fact]
    public void RationalTrimBasisAgreesWithHomogeneousDeBoorAtRepeatedKnot()
    {
        Point3D[] controls = [new(0, 0, 0), new(2, 3, 0), new(4, 2, 0), new(5, -1, 0), new(7, 1, 0)];
        double[] weights = [1, .75, 1, 2, 1];
        var curve = new BSpline3Curve(2, controls, [3, 2, 3], [0, .5, 1],
            "UNSPECIFIED", false, false, "UNSPECIFIED");
        var trim = PcurveGeometry.RationalPolynomial(new(0, 1), curve, weights);
        foreach (var t in new[] { 0, .125, .499999, .5, .500001, .875, 1 })
        {
            var expected = curve.EvaluateRational(weights, t)!.Value;
            var uv = trim.Evaluate(t);
            Assert.Equal(expected.X, uv.U, 12);
            Assert.Equal(expected.Y, uv.V, 12);
        }
    }
}
