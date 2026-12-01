using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    private const string RectangularSplineChart = "RectangularSpline";

    private static SurfacePatch? TryBuildRectangularSplinePatch(BrepBody body, FaceId face, bool sameSense,
        BSplineSurfaceWithKnots surface, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextVertexId)
    {
        if (surface is not { DegreeU: 3, DegreeV: > 1, IsRational: false, UClosed: false, VClosed: false, SelfIntersect: false }
            || body.GetLoopIds(face) is not [var loop] || body.GetCoedgeIds(loop).Count != 4
            || !HasSharedSectionLaw(surface.ControlPoints)) return null;
        var edges = body.GetCoedgeIds(loop).Select(id => plans[body.Topology.GetCoedge(id).EdgeId]).ToArray();
        if (edges.Any(edge => edge.CurveKind != CurveGeometryKind.BSpline3) || edges.Select(edge => edge.EdgeId).Distinct().Count() != 4)
            return null;

        RuledRailVertex[]? Match(double start, double end, Func<double, Point3D> evaluate) =>
            edges.Select(edge => MatchSplineBoundary(edge, start, end, evaluate)).FirstOrDefault(samples => samples is not null);
        var (u0, u1, v0, v1) = (surface.DomainStartU, surface.DomainEndU, surface.DomainStartV, surface.DomainEndV);
        var bottom = Match(u0, u1, u => surface.Evaluate(u, v0));
        var top = Match(u0, u1, u => surface.Evaluate(u, v1));
        var left = Match(v0, v1, v => surface.Evaluate(u0, v));
        var right = Match(v0, v1, v => surface.Evaluate(u1, v));
        if (bottom is null || top is null || left is null || right is null || left.Length != right.Length || left.Length < 3
            || bottom[0].Id != left[0].Id || top[0].Id != left[^1].Id || bottom[^1].Id != right[0].Id || top[^1].Id != right[^1].Id
            || Enumerable.Range(0, left.Length).Any(i => double.Abs(left[i].U - right[i].U) > 1e-12d))
            return null;

        // A fillet's two section seams have matching samples. The curved rails
        // can sample at different stations, so keep both and stitch the end rows.
        var stations = bottom.Concat(top).Select(point => point.U).Distinct().Order().ToArray();
        if (stations.Length > policy.MaxBoundarySamples) return null;
        var boundary = new Dictionary<Point3D, (double U, double V)>();
        foreach (var point in bottom) boundary[point.Position] = (point.U, v0);
        foreach (var point in top) boundary[point.Position] = (point.U, v1);
        foreach (var point in left) boundary[point.Position] = (u0, point.U);
        foreach (var point in right) boundary[point.Position] = (u1, point.U);
        var previous = bottom;
        var cells = new List<SurfaceMeshCell>();
        for (var row = 1; row + 1 < left.Length; row++)
        {
            var v = left[row].U;
            var samples = new RuledRailVertex[stations.Length];
            var (a, b) = (left[row], right[row]);
            samples[0] = new(a.Id, u0, a.Position);
            samples[^1] = new(b.Id, u1, b.Position);
            for (var column = 1; column + 1 < samples.Length; column++)
            {
                var u = stations[column];
                var point = surface.Evaluate(u, v);
                var id = nextVertexId++;
                vertices.Add(new(id, point, u, v));
                samples[column] = new(id, u, point);
            }
            StitchSplineRows(previous, samples, sameSense, cells);
            previous = samples;
        }
        StitchSplineRows(previous, top, sameSense, cells);
        var chart = new RuledSplineEvaluator(surface, boundary, RectangularSplineChart);
        return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: chart),
            [loop], cells, sameSense, ChartId: RectangularSplineChart);
    }

    private static bool HasSharedSectionLaw(IReadOnlyList<IReadOnlyList<Point3D>> net)
    {
        const double tolerance = 1e-7;
        var section = net[0];
        if (!(section[1] - section[0]).TryNormalize(out var axis)) return false;
        var end = section[^1] - section[0];
        var height = end.Dot(axis);
        var inset = end - axis * height;
        if (height <= tolerance || inset.Length <= tolerance) return false;

        // The section is a common height and inset law applied between the
        // two rails. Reject general bicubic interiors inferred from the edges.
        var law = section.Select(point =>
        {
            var displacement = point - section[0];
            return (Height: displacement.Dot(axis), Inset: displacement.Dot(inset) / inset.LengthSquared);
        }).ToArray();
        foreach (var row in net)
        {
            var displacement = row[^1] - row[0];
            if (double.Abs(displacement.Dot(axis) - height) > tolerance) return false;
            var radial = displacement - axis * height;
            for (var i = 0; i < row.Count; i++)
            {
                var expected = row[0] + axis * law[i].Height + radial * law[i].Inset;
                if ((row[i] - expected).Length > tolerance) return false;
            }
        }
        return true;
    }
}
