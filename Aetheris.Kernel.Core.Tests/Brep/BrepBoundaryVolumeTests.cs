using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Tests.Brep;

/// <summary>Volume, area and centroid by the divergence theorem over exact surfaces and trims, against closed forms.</summary>
public sealed class BrepBoundaryVolumeTests
{
    private static BrepBody Traced(Aetheris.Kernel.Core.Results.KernelResult<BrepBody> built)
    {
        Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
        var body = built.Value;
        // Primitives carry no pcurves; the trims are recovered from their edges as an import would.
        if (body.Topology.Coedges.Any(coedge => !body.Bindings.TryGetPcurveBinding(coedge.Id, out _)))
            Assert.True(BrepPcurveRecovery.Populate(body.Topology, body.Geometry, body.Bindings).IsSuccess);
        return body;
    }

    private static BrepBoundaryMassProperties Measure(BrepBody body)
    {
        Assert.True(BrepBoundaryVolume.TryEvaluate(body, body.Topology.Faces.Select(face => face.Id), out var properties, out var reason), reason);
        return properties;
    }

    private static void Near(double expected, double actual, double relative = 1e-11)
        => Assert.True(double.Abs(actual - expected) <= relative * double.Abs(expected), $"expected {expected:R}, got {actual:R}");

    [Fact]
    public void Box()
    {
        var body = Traced(BrepPrimitives.CreateBox(4, 6, 9));
        var properties = Measure(body);
        Near(4 * 6 * 9, properties.Volume);
        Near(2 * (4 * 6 + 6 * 9 + 4 * 9), properties.Area);
        AssertCentroid(body, properties);
    }

    [Fact]
    public void Cylinder()
    {
        var body = Traced(BrepPrimitives.CreateCylinder(3, 7));
        var properties = Measure(body);
        Near(double.Pi * 9 * 7, properties.Volume);
        // Halfway between the two rims' centres.
        var centres = body.Geometry.Curves.Select(pair => pair.Value).Where(curve => curve.Circle3 is not null)
            .Select(curve => curve.Circle3!.Value.Center).Distinct().ToArray();
        Assert.Equal(2, centres.Length);
        var middle = new Aetheris.Kernel.Core.Math.Point3D((centres[0].X + centres[1].X) / 2, (centres[0].Y + centres[1].Y) / 2, (centres[0].Z + centres[1].Z) / 2);
        Assert.True((properties.Centroid - middle).Length <= 1e-10, $"centroid {properties.Centroid} against {middle}");
        Near(2 * double.Pi * 9 + 2 * double.Pi * 3 * 7, properties.Area);
    }

    [Fact]
    public void Sphere()
    {
        var properties = Measure(Traced(BrepPrimitives.CreateSphere(5)));
        Near(4d / 3d * double.Pi * 125, properties.Volume);
        Near(4 * double.Pi * 25, properties.Area);
    }

    [Fact]
    public void Torus()
    {
        var properties = Measure(Traced(BrepPrimitives.CreateTorus(10, 2)));
        Near(2 * double.Pi * double.Pi * 10 * 4, properties.Volume);
        Near(4 * double.Pi * double.Pi * 10 * 2, properties.Area);
    }

    [Fact]
    public void ExactMassPropertiesUseTheBoundaryIntegralWhereNoRecognizerApplies()
    {
        var body = Traced(BrepPrimitives.CreateTorus(10, 2));
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var result));
        Assert.Equal("ExactBoundaryIntegral", result.EvaluationMethod);
        Assert.True(result.IsAuthoritativeForVolumeAssertion);
        Near(2 * double.Pi * double.Pi * 10 * 4, result.AbsoluteVolume);
        Assert.NotNull(result.ErrorBound);
    }

    [Fact]
    public void AFaceTurnedOnAnOpenSurfaceKeepsItsRegionAndTurnsItsShare()
    {
        var body = Traced(BrepPrimitives.CreateBox(1, 2, 3));
        var face = body.Topology.Faces.First().Id;
        body.Bindings.TryGetFaceBinding(face, out var binding);
        Assert.True(BrepBoundaryVolume.TryFaceTerm(body, face, out var own, out _));
        Assert.True(BrepBoundaryVolume.TryFaceTerm(body, face, !binding.Orientation.IsAlignedWithSurface, out var turned, out _));
        Near(-own.Share, turned.Share, 1e-12);
        Near(own.Area, turned.Area, 1e-12);
        Assert.NotEqual(own.AgainstLoops, turned.AgainstLoops);
    }

    /// <summary>Against the tessellated estimate, which places it independently to a fraction of its chord.</summary>
    private static void AssertCentroid(BrepBody body, BrepBoundaryMassProperties properties)
    {
        var estimate = BrepMassProperties.Evaluate(body);
        Assert.NotNull(estimate.Centroid);
        Assert.True((properties.Centroid - estimate.Centroid!.Value).Length <= 1e-2, $"centroid {properties.Centroid} against {estimate.Centroid}");
    }
}
