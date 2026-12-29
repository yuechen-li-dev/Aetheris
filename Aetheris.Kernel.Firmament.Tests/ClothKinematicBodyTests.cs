using System.Collections.Immutable;
using System.Numerics;
using Aetheris.Cloth3D;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Experimental")]
public sealed class ClothKinematicBodyTests
{
    [Fact]
    public void RefitMatchesRebuiltHierarchyAndRejectsInvalidGeometryAtomically()
    {
        // Eighteen triangles exercise internal nodes as well as leaves.
        var grid = Grid();
        var surface = new ClothTriangleBody3D(grid.Positions, grid.Indices);
        var moved = grid.Positions.Select(point => new Vector3(point.X * 1.2f + .2f,
            .1f * point.X + .3f, point.Z * .8f - .2f)).ToImmutableArray();
        surface.Refit(moved);
        var rebuilt = new ClothTriangleBody3D(moved, grid.Indices);
        Vector3[] queries = [new(.4f, .5f, .2f), new(-1, .1f, -.5f), new(2, 1, 3)];
        foreach (var point in queries)
        {
            var expected = rebuilt.Query(point);
            var actual = surface.Query(point);
            Assert.InRange(Vector3.Distance(expected.Point, actual.Point), 0, 1e-6f);
            Assert.InRange(Vector3.Distance(expected.Normal, actual.Normal), 0, 1e-6f);
            Assert.InRange(MathF.Abs(expected.SignedDistance - actual.SignedDistance), 0, 1e-6f);
        }
        var before = surface.Query(queries[0]);
        var degenerate = moved.ToArray();
        degenerate[grid.Indices[1]] = degenerate[grid.Indices[0]];
        Assert.Throws<ArgumentException>(() => surface.Refit(degenerate));
        Assert.Equal(before, surface.Query(queries[0]));
        Assert.Throws<ArgumentException>(() => surface.Refit(moved.Take(3).ToArray()));
        var nonfinite = moved.ToArray();
        nonfinite[^1] = new(float.NaN, 0, 0);
        Assert.Throws<ArgumentException>(() => surface.Refit(nonfinite));
        Assert.Equal(before, surface.Query(queries[0]));
    }

    [Fact]
    public void ABodyThatMovedReportsHowFarItsSkinMoved()
    {
        var (positions, indices) = Grid();
        var surface = new ClothTriangleBody3D(positions, indices);
        Assert.Equal(Vector3.Zero, surface.Query(new(.5f, .1f, .5f)).Motion);
        surface.Refit(positions.Select(point => point + new Vector3(0, .01f, .02f)).ToImmutableArray());
        Assert.InRange(Vector3.Distance(new(0, .01f, .02f), surface.Query(new(.5f, .1f, .5f)).Motion), 0, 1e-6f);
    }

    private static (ImmutableArray<Vector3> Positions, ImmutableArray<int> Indices) Grid()
    {
        var positions = Enumerable.Range(0, 16).Select(i => new Vector3(i % 4 / 3f, 0, i / 4 / 3f)).ToImmutableArray();
        var indices = Enumerable.Range(0, 9).SelectMany(cell =>
        {
            int a = cell / 3 * 4 + cell % 3;
            return new[] { a, a + 4, a + 1, a + 1, a + 4, a + 5 };
        }).ToImmutableArray();
        return (positions, indices);
    }
}
