using Aetheris.Kernel.Core.Math;
using Xunit;

namespace Aetheris.Reconstruction.Tests;

public class CylinderFitProbeTests
{
    // Deliberately offset and aligned to X instead of the CLI sweep's Z axis.
    private static readonly Direction3D Axis = Direction3D.Create(new Vector3D(1,0,0));

    private static TriangleSurfaceMesh Tube(int n, double dent = 0)
    {
        var points = new List<Point3D>();
        var faces = new List<Triangle>();
        foreach (var x in new[] { -8, 8 })
        for (int i = 0; i < n; ++i)
        {
            var angle = double.Tau*i/n;
            var radius = i == 0 ? 5 - dent : 5;
            points.Add(new(x, 12 + radius * double.Cos(angle), -7 + radius * double.Sin(angle)));
        }
        for (int i = 0; i < n; ++i)
        {
            var j = (i+1)%n;
            faces.Add(new(i,j,j+n));
            faces.Add(new(i,j+n,i+n));
        }
        return new(points, faces, null, "tube", "generated", new Dictionary<string,string>());
    }

    [Theory]
    [InlineData(12,24)]
    [InlineData(48,96)]
    [InlineData(64,0)]
    public void ChecksFacetSagEvenWithPerfectVertices(int sides, int unresolved)
    {
        var result = CylinderFitProbe.Measure(Tube(sides), Axis, .01);
        Assert.False(result.Promoted);
        Assert.Equal(5, result.Radius!.Value, 10);
        Assert.Equal(12, result.AxisPoint!.Value.Y, 10);
        Assert.Equal(-7, result.AxisPoint!.Value.Z, 10);
        Assert.Equal(0, result.MaximumVertexResidual!.Value, 10);
        Assert.Equal(5 * (1 - double.Cos(double.Pi / sides)), result.MaximumFacetResidual!.Value, 10);
        Assert.Equal(unresolved, result.UnresolvedTriangles.Length);
    }

    [Fact]
    public void ALocalDefectSurvivesAQuietGlobalRms()
    {
        var result = CylinderFitProbe.Measure(Tube(128, .1), Axis, .01);
        Assert.True(result.VertexRms < result.Tolerance);
        Assert.Equal("Unresolved", result.Status);
        Assert.Equal(new[] { 0,1,254,255 }, result.UnresolvedTriangles);
    }

    [Fact]
    public void AFlatStripCannotIdentifyARadius()
    {
        var result = CylinderFitProbe.Measure(Tube(2), Axis, .01);
        Assert.Equal("Underdetermined", result.Status);
        Assert.Null(result.Radius);
        Assert.Equal(4, result.UnresolvedTriangles.Length);
    }
}
