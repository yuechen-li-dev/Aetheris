using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Tests.Brep.Tessellation;

public sealed class PlanarDisplayLoopClassifierTests
{
    [Fact]
    public void PlanarLoopClassifier_ClassifiesOuterAndHoleLoops()
    {
        var result = Classifier().Classify(9, [(2, Rect(3, 3, 7, 7)), (1, Rect(0, 0, 10, 10))]);

        Assert.Contains(result, item => item.Loop.LoopId == 1 && item.Role == PlanarDisplayLoopRole.Outer && item.Reasons.Contains("largest-absolute-area"));
        Assert.Contains(result, item => item.Loop.LoopId == 2 && item.Role == PlanarDisplayLoopRole.Hole && item.Reasons.Contains("containment-depth-odd"));
    }

    [Fact]
    public void PlanarLoopClassifier_RejectsDegenerateLoop()
    {
        var result = Classifier().Classify(9, [(1, new[] { new Point3D(0, 0, 0), new Point3D(0, 0, 0), new Point3D(1, 0, 0) })]);

        var classification = Assert.Single(result);
        Assert.Equal(PlanarDisplayLoopRole.Degenerate, classification.Role);
        Assert.Contains("duplicate-point-collapse", classification.Reasons);
    }

    [Fact]
    public void PlanarLoopClassifier_Deterministic()
    {
        var loops = new (int, IReadOnlyList<Point3D>)[] { (2, Rect(3, 3, 7, 7)), (1, Rect(0, 0, 10, 10)) };

        var first = Classifier().Classify(9, loops);
        var second = Classifier().Classify(9, loops);

        Assert.Equal(first.Select(item => (item.Loop.LoopId, item.Role, string.Join("|", item.Reasons))), second.Select(item => (item.Loop.LoopId, item.Role, string.Join("|", item.Reasons))));
    }

    [Fact]
    public void PlanarWithHoles_BoundedFailureHasStableDiagnostic()
    {
        var result = Classifier().Classify(9, [(1, Rect(0, 0, 10, 10)), (2, Rect(2, 2, 8, 8)), (3, Rect(4, 4, 6, 6))]);

        Assert.Contains(result, item => item.Role == PlanarDisplayLoopRole.Island && item.Reasons.Contains("unsupported-nesting"));
    }

    [Fact]
    public void SweepChecksCrossingsIncludingTheClosingEdgeAndVerticalSegments()
    {
        Point3D[] loop = [new(2, -1, 0), new(6, -1, 0), new(6, 0, 0), new(0, 0, 0), new(2, 4, 0)];
        var result = Assert.Single(Classifier().Classify(9, [(1, loop)]));
        Assert.Equal(PlanarDisplayLoopRole.Degenerate, result.Role);
        Assert.Contains("self-intersection", result.Reasons);
    }

    [Fact]
    public void DenseConcaveCapWithHoleKeepsEveryBoundaryAndCoversTheMaterialOnce()
    {
        static (double X, double Y)[] Ring(int count, double outer, double inner)
            => Enumerable.Range(0, count).Select(i =>
            {
                var radius = i % 2 == 0 ? outer : inner;
                var angle = 2 * double.Pi * i / count;
                return (radius * double.Cos(angle), radius * double.Sin(angle));
            }).ToArray();

        var outer = Ring(256, 40, 36);
        var hole = Ring(64, 12, 12);
        static Point3D[] Lift((double X, double Y)[] ring)
            => ring.Select(p => new Point3D(p.X, p.Y, 0)).ToArray();
        var loops = Classifier().Classify(9, [(1, Lift(outer)), (2, Lift(hole))]);
        Assert.Equal(PlanarDisplayLoopRole.Outer, loops.Single(l => l.Loop.LoopId == 1).Role);
        Assert.Equal(PlanarDisplayLoopRole.Hole, loops.Single(l => l.Loop.LoopId == 2).Role);
        Assert.True(EarCutTriangulator.TryTriangulate(outer, [hole], out var points, out var indices));
        Assert.Equal(3 * points.Count, indices.Count);
        var boundary = new HashSet<(int, int)>();
        for (var i = 0; i < indices.Count; i += 3)
        for (var j = 0; j < 3; j++)
        {
            var a = indices[i + j];
            var b = indices[i + (j + 1) % 3];
            if (!boundary.Remove((b, a))) Assert.True(boundary.Add((a, b)));
        }
        Assert.Equal(points.Count, boundary.Count);
        for (var i = 0; i < outer.Length; i++) Assert.Contains((i, (i + 1) % outer.Length), boundary);
        for (var i = 0; i < hole.Length; i++)
            Assert.Contains((outer.Length + (i + 1) % hole.Length, outer.Length + i), boundary);
    }

    private static PlanarDisplayLoopClassifier Classifier() => new();

    private static Point3D[] Rect(double minX, double minY, double maxX, double maxY) =>
    [
        new(minX, minY, 0),
        new(maxX, minY, 0),
        new(maxX, maxY, 0),
        new(minX, maxY, 0),
    ];
}
