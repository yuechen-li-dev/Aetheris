using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>An extruded ellipse's side is meshed as one row of quads on its rims' own samples, as a cylinder is.</summary>
[Trait("Suite", "Profile")]
public sealed class EllipticExtrusionBandTests
{
    [Fact]
    public void ExtrudedEllipseSideIsOneBandThatMeetsItsCaps()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot(), "fixtures", "Regression", "IntelliDraft", "draw-ellipse2.firmament"));
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join("; ", build.Diagnostics.Select(d => d.Message)));
        var body = build.Value.RuntimeBody!;
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.ForViewport(body)).Value;
        var side = Assert.Single(mesh.FacePatches, p => body.TryGetFaceSurfaceGeometry(p.FaceId, out var g) && g!.Kind == SurfaceGeometryKind.LinearExtrusion);
        var columns = side.Positions.Count / 2;
        Assert.Equal(2 * columns, side.TriangleIndices.Count / 3);
        // Every side vertex is a vertex of a cap: the rims are the edges' own samples on both faces.
        var caps = mesh.FacePatches.Where(p => p != side).SelectMany(p => p.Positions).ToHashSet();
        Assert.All(side.Positions, p => Assert.Contains(p, caps));
        Assert.All(side.Normals, n => Assert.Equal(0d, n.Z, 9));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
