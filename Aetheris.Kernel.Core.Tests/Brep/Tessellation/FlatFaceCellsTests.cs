using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Tests.Step242;

namespace Aetheris.Kernel.Core.Tests.Brep.Tessellation;

public sealed class FlatFaceCellsTests
{
    /// <summary>A panel with 30 cut-outs, and a casting whose clipped faces fold slivers over once their edges conform.</summary>
    [Theory]
    [InlineData("testdata/step242/nist/FTC/nist_ftc_09_asme1_ap242-e1.stp", 100, 1e-9)]
    [InlineData("testdata/step242/nist/CTC/nist_ctc_05_asme1_ap242-e1.stp", 60, 1e-4)]
    public void FlatFacesLoseTheirWebsAndTheShellStaysClosed(string part, int fanBefore, double areaTolerance)
    {
        var body = Step242Corpus.Body(part);
        var options = DisplayTessellationOptions.ForViewport(body);
        var before = Measure(body, BrepDisplayTessellator.Tessellate(body, options).Value);
        var after = Measure(body, BrepDisplayTessellator.Tessellate(body, options with { FlatCells = true }).Value);

        Assert.True(before.Fan > fanBefore && before.Slivers > 0.5);
        Assert.InRange(after.Fan, 3, 24);
        Assert.InRange(after.Slivers, 0, 0.02);
        Assert.Equal(0, after.OpenEdges);
        Assert.InRange(after.Triangles / before.Triangles, 1, 4.5);
        Assert.InRange(double.Abs(after.Area - before.Area) / before.Area, 0, areaTolerance);
    }

    [Fact]
    public void ASimpleFaceKeepsItsTwoTriangles()
    {
        var body = BrepPrimitives.CreateBox(200, 3, 40).Value;
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.ForViewport(body) with { FlatCells = true }).Value;
        Assert.All(mesh.FacePatches, patch =>
        {
            Assert.Equal(6, patch.TriangleIndices.Count);
            Assert.IsType<QuadCell>(Assert.Single(patch.Cells!));
        });
    }

    private static (double Triangles, int Fan, double Slivers, double Area, int OpenEdges) Measure(BrepBody body, DisplayTessellationResult mesh)
    {
        var (count, fan, slivers, area) = (0, 0, 0, 0d);
        var edges = new Dictionary<(Point3D, Point3D), int>();
        foreach (var patch in mesh.FacePatches)
        {
            var flat = body.TryGetFaceSurfaceGeometry(patch.FaceId, out var surface) && surface?.Plane is not null;
            var corners = new Dictionary<Point3D, int>();
            for (var i = 0; i < patch.TriangleIndices.Count; i += 3)
            {
                var p = new[] { 0, 1, 2 }.Select(k => patch.Positions[patch.TriangleIndices[i + k]]).ToArray();
                for (var k = 0; k < 3; k++)
                {
                    var (a, b) = (p[k], p[(k + 1) % 3]);
                    var key = (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0 ? (a, b) : (b, a);
                    edges[key] = edges.GetValueOrDefault(key) + 1;
                    if (flat) corners[a] = corners.GetValueOrDefault(a) + 1;
                }
                if (!flat) continue;
                count++;
                area += (p[1] - p[0]).Cross(p[2] - p[0]).Length / 2;
                var smallest = Enumerable.Range(0, 3).Min(k =>
                {
                    var (u, v) = (p[(k + 1) % 3] - p[k], p[(k + 2) % 3] - p[k]);
                    return double.Atan2(u.Cross(v).Length, u.Dot(v));
                });
                if (smallest < 5 * double.Pi / 180) slivers++;
            }
            if (corners.Count > 0) fan = int.Max(fan, corners.Values.Max());
        }
        return (count, fan, (double)slivers / count, area, edges.Values.Count(uses => uses == 1));
    }
}
