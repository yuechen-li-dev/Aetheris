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
        var before = Measure(body, BrepDisplayTessellator.Tessellate(body, options with { FlatFaces = FlatFaceMeshing.Outline }).Value);
        var display = Measure(body, BrepDisplayTessellator.Tessellate(body, options).Value);
        var file = Measure(body, BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.ForMeshFile(body)).Value);

        Assert.True(before.Fan > fanBefore && before.Slivers > 0.5);
        foreach (var after in new[] { display, file })
        {
            Assert.InRange(after.Fan, 3, 36);
            Assert.Equal(0, after.OpenEdges);
            Assert.InRange(double.Abs(after.Area - before.Area) / before.Area, 0, areaTolerance);
        }
        // The viewport pays for no more than clearing the web; a file gets the better triangles.
        Assert.InRange(display.Slivers, 0, 0.06);
        Assert.InRange(display.Triangles / before.Triangles, 1, 2.2);
        Assert.InRange(file.Slivers, 0, 0.02);
        Assert.InRange(file.Triangles / before.Triangles, 1, 4.5);
    }

    [Fact]
    public void AnExportDocumentKeepsItsShellAndLosesItsWebs()
    {
        var body = Step242Corpus.Body("testdata/step242/nist/FTC/nist_ftc_09_asme1_ap242-e1.stp");
        Assert.True(SurfaceMeshIrTessellator.TryBuild(body, SurfaceMeshPolicy.ForMeshExport(body), out var planned));
        var cells = SurfaceMeshIrTessellator.WithFlatCells(body, planned);

        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(planned, out _, out var before));
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(cells, out _, out var after));
        Assert.True(after.IsWatertight);
        Assert.InRange(double.Abs(after.SignedVolume - before.SignedVolume) / before.SignedVolume, 0, 1e-9);
        Assert.InRange(Fan(planned), 60, int.MaxValue);
        Assert.InRange(Fan(cells), 3, 16);
        // Edges that gained samples say so.
        Assert.Contains(cells.SharedBoundaries, b => b.Samples.Count > planned.SharedBoundaries.Single(p => p.EdgeId == b.EdgeId).Samples.Count);

        int Fan(SurfaceMeshDocument document)
        {
            Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(document with
            {
                Patches = [.. document.Patches.Where(p => p.Support.Kind == SurfaceMeshSupportKind.Plane)], SharedBoundaries = [],
            }, out var mesh, out _) || mesh.TriangleIndices.Count > 0);
            return mesh.TriangleIndices.GroupBy(i => i).Max(g => g.Count());
        }
    }

    [Fact]
    public void ASimpleFaceKeepsItsTwoTriangles()
    {
        var body = BrepPrimitives.CreateBox(200, 3, 40).Value;
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.ForViewport(body)).Value;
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
