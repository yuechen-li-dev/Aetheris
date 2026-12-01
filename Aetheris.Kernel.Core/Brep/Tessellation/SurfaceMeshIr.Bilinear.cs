using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    private readonly record struct BilinearBoundary(EdgeId Edge, bool Reversed);

    private static BilinearBoundary[]? BilinearEdges(BrepBody body, FaceId face, BSplineSurfaceWithKnots surface)
    {
        if (surface is not { DegreeU: 1, DegreeV: 1, IsRational: false, UClosed: false, VClosed: false, ControlPoints.Count: 2 }
            || surface.ControlPoints[0].Count != 2 || body.GetLoopIds(face) is not [var loop]
            || body.GetCoedgeIds(loop).Count != 4) return null;
        Point3D[] corners = [surface.ControlPoints[0][0], surface.ControlPoints[1][0],
            surface.ControlPoints[1][1], surface.ControlPoints[0][1]];
        var bounds = new BilinearBoundary[4];
        foreach (var use in body.GetCoedgeIds(loop))
        {
            var edge = body.Topology.GetCoedge(use).EdgeId;
            if (!body.TryGetEdgeCurveGeometry(edge, out var curve) || curve?.Line3 is null
                || !body.TryGetEdgeVertices(edge, out var start, out var end)
                || !body.TryGetVertexPoint(start, out var first) || !body.TryGetVertexPoint(end, out var last)) return null;
            var a = Array.FindIndex(corners, point => (point - first).Length <= 1e-7);
            var b = Array.FindIndex(corners, point => (point - last).Length <= 1e-7);
            if (a < 0 || b < 0) return null;
            var reversed = (b + 1) % 4 == a;
            if (!reversed && (a + 1) % 4 != b) return null;
            var index = reversed ? b : a;
            if (bounds[index].Edge.IsValid) return null;
            bounds[index] = new(edge, reversed);
        }
        return bounds;
    }

    private static int BilinearSegments(BSplineSurfaceWithKnots surface, SurfaceMeshPolicy policy)
    {
        var p = surface.ControlPoints[0][0];
        var u = surface.ControlPoints[1][0] - p;
        var v = surface.ControlPoints[0][1] - p;
        var twist = (surface.ControlPoints[1][1] - p) - u - v;
        var n = u.Cross(v);
        var dnU = u.Cross(twist);
        var dnV = twist.Cross(v);
        if (!(n + (dnU + dnV) * 0.5d).TryNormalize(out var center)) return 0;
        // The unnormalized normal is affine over the parameter rectangle.
        var minimum = new[] { n, n + dnU, n + dnV, n + dnU + dnV }.Min(normal => normal.Dot(center));
        if (!(minimum > 0d)) return 0;
        var chord = double.Sqrt(twist.Length / (4d * policy.TargetChordalError));
        var normal = (dnU.Length + dnV.Length) / (minimum * policy.TargetNormalErrorRadians);
        var count = double.Ceiling(double.Max(1d, double.Max(chord, normal)));
        return count < policy.MaxBoundarySamples ? (int)count : 0;
    }

    private static SurfacePatch? TryBuildBilinearPatch(BrepBody body, FaceId face, bool sameSense,
        BSplineSurfaceWithKnots surface, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextVertexId)
    {
        if (BilinearEdges(body, face, surface) is not { } rectangle) return null;
        var minimum = BilinearSegments(surface, policy);
        var edges = rectangle.Select(edge => edge.Reversed ? plans[edge.Edge].Samples.Reverse().ToArray()
            : plans[edge.Edge].Samples.ToArray()).ToArray();
        var columns = edges[0].Length;
        var rows = edges[1].Length;
        if (minimum == 0 || columns <= minimum || rows <= minimum || columns != edges[2].Length || rows != edges[3].Length
            || Enumerable.Range(0, 4).Any(i => edges[i][^1].Id != edges[(i + 1) % 4][0].Id)) return null;

        var boundary = new Dictionary<Point3D, (double U, double V)>();
        var ids = new int[rows, columns];
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            var u = double.Lerp(surface.DomainStartU, surface.DomainEndU, (double)column / (columns - 1));
            var v = double.Lerp(surface.DomainStartV, surface.DomainEndV, (double)row / (rows - 1));
            SurfaceMeshVertex? vertex = row == 0 ? edges[0][column] : column == columns - 1 ? edges[1][row]
                : row == rows - 1 ? edges[2][columns - 1 - column] : column == 0 ? edges[3][rows - 1 - row] : null;
            if (vertex is { } shared) boundary[shared.Position] = (u, v);
            else
            {
                vertex = new(nextVertexId++, surface.Evaluate(u, v), u, v);
                vertices.Add(vertex);
            }
            ids[row, column] = vertex.Id;
        }
        var cells = new List<SurfaceMeshCell>();
        for (var row = 0; row + 1 < rows; row++)
        for (var column = 0; column + 1 < columns; column++)
            cells.Add(new QuadCell(Orient([ids[row, column], ids[row, column + 1],
                ids[row + 1, column + 1], ids[row + 1, column]], sameSense)));
        return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: new RuledSplineEvaluator(surface, boundary)),
            body.GetLoopIds(face), cells, sameSense, ChartId: RuledSplineChart);
    }
}
