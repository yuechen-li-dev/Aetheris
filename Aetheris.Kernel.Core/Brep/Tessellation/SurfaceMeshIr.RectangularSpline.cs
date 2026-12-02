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
        if (surface is not { DegreeV: > 1, IsRational: false, UClosed: false, VClosed: false, SelfIntersect: false }
            || body.GetLoopIds(face) is not [var loop] || body.GetCoedgeIds(loop).Count != 4) return null;
        var sharedSection = surface.DegreeU == 3 && HasSharedSectionLaw(surface.ControlPoints);
        var monotoneGraph = !sharedSection && HasMonotoneGraph(surface);
        var coedges = body.GetCoedgeIds(loop);
        // Isoparametric pcurves back the complete rectangle on transported tube
        // patches whose control net does not form a graph over world coordinates.
        if (!sharedSection && !monotoneGraph && !coedges.All(id =>
                body.Bindings.TryGetPcurveBinding(id, out var trace) && trace.Pcurve.Kind == PcurveGeometryKind.Line)) return null;
        var edges = coedges.Select(id => plans[body.Topology.GetCoedge(id).EdgeId]).ToArray();
        if (edges.Any(edge => edge.CurveKind != CurveGeometryKind.BSpline3) || edges.Select(edge => edge.EdgeId).Distinct().Count() != 4)
            return null;

        RuledRailVertex[]? Match(double start, double end, Func<double, Point3D> evaluate) =>
            edges.Select(edge => MatchSplineBoundary(edge, start, end, evaluate)).FirstOrDefault(samples => samples is not null);
        var (u0, u1, v0, v1) = (surface.DomainStartU, surface.DomainEndU, surface.DomainStartV, surface.DomainEndV);
        var bottom = Match(u0, u1, u => surface.Evaluate(u, v0));
        var top = Match(u0, u1, u => surface.Evaluate(u, v1));
        var left = Match(v0, v1, v => surface.Evaluate(u0, v));
        var right = Match(v0, v1, v => surface.Evaluate(u1, v));
        if (bottom is null || top is null || left is null || right is null
            || bottom[0].Id != left[0].Id || top[0].Id != left[^1].Id || bottom[^1].Id != right[0].Id || top[^1].Id != right[^1].Id)
            return null;
        var boundary = new Dictionary<Point3D, (double U, double V)>();
        foreach (var point in bottom) boundary[point.Position] = (point.U, v0);
        foreach (var point in top) boundary[point.Position] = (point.U, v1);
        foreach (var point in left) boundary[point.Position] = (u0, point.U);
        foreach (var point in right) boundary[point.Position] = (u1, point.U);
        var cells = new List<SurfaceMeshCell>();
        var chart = new RuledSplineEvaluator(surface, boundary, RectangularSplineChart);
        if (!sharedSection)
        {
            // The four neighboring faces need not sample their edges at matching
            // stations. Connect each exact edge plan to its own interior grid side.
            const int maximumTriangles = 200_000;
            // The tube's interior grid can be denser than the independently
            // sampled shared edges. Its total triangle budget bounds that work.
            var maximumSegments = monotoneGraph ? policy.MaxBoundarySamples : maximumTriangles / 2;
            var options = new DisplayTessellationOptions(policy.TargetNormalErrorRadians, policy.TargetChordalError, 8, maximumSegments);
            var grid = SplineRectangleTessellator.PlanGrid(surface, u0, u1, v0, v1, options, null, maximumTriangles, out var incomplete);
            if (grid is null || incomplete) return null;
            var us = grid.Value.U.Skip(1).SkipLast(1).ToArray();
            var vs = grid.Value.V.Skip(1).SkipLast(1).ToArray();
            var rows = new RuledRailVertex[vs.Length][];
            for (var row = 0; row < vs.Length; row++)
            {
                var v = vs[row];
                var samples = new RuledRailVertex[us.Length];
                for (var column = 0; column < us.Length; column++)
                {
                    var u = us[column];
                    var point = surface.Evaluate(u, v);
                    var id = nextVertexId++;
                    vertices.Add(new(id, point, u, v));
                    samples[column] = new(id, u, point);
                }
                rows[row] = samples;
                if (row > 0) StitchSplineRows(rows[row - 1], samples, sameSense, cells);
            }
            var innerLeft = rows.Select((row, index) => row[0] with { U = vs[index] }).ToArray();
            var innerRight = rows.Select((row, index) => row[^1] with { U = vs[index] }).ToArray();
            StitchSplineRows(bottom, rows[0], sameSense, cells);
            StitchSplineRows(rows[^1], top, sameSense, cells);
            StitchSplineRows(left, innerLeft, !sameSense, cells);
            StitchSplineRows(innerRight, right, !sameSense, cells);
            return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: chart),
                [loop], cells, sameSense, ChartId: RectangularSplineChart);
        }

        // The shared section law requires the two section seams to agree.
        if (left.Length != right.Length || left.Length < 3
            || Enumerable.Range(0, left.Length).Any(i => double.Abs(left[i].U - right[i].U) > 1e-12d))
            return null;
        var stations = bottom.Concat(top).Select(point => point.U).Distinct().Order().ToArray();
        if (stations.Length > policy.MaxBoundarySamples) return null;
        var previous = bottom;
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
        return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: chart),
            [loop], cells, sameSense, ChartId: RectangularSplineChart);
    }

    private static bool HasMonotoneGraph(BSplineSurfaceWithKnots surface)
    {
        var net = surface.ControlPoints;
        var degree = surface.DegreeU;
        if (net[0].Count != surface.DegreeV + 1 || surface.KnotValuesV.Count != 2
            || surface.KnotMultiplicitiesU[0] != degree + 1 || surface.KnotMultiplicitiesU[^1] != degree + 1) return false;
        const double tolerance = 1e-7;
        var x0 = net[0][0].X;
        var width = net[^1][0].X - x0;
        if (width <= tolerance) return false;
        var knots = surface.KnotValuesU.SelectMany((knot, index) => Enumerable.Repeat(knot, surface.KnotMultiplicitiesU[index])).ToArray();
        var domain = surface.DomainEndU - surface.DomainStartU;
        for (var i = 0; i < net.Count; i++)
        {
            var row = net[i];
            var station = knots.AsSpan(i + 1, degree);
            var sum = 0d;
            foreach (var knot in station) sum += knot - surface.DomainStartU;
            var x = x0 + width * (sum / (degree * domain));
            if (row[^1].Y - row[0].Y <= tolerance || row.Any(point => double.Abs(point.X - x) > tolerance)) return false;
            for (var j = 1; j < row.Count; j++)
                if (row[j].Y < row[j - 1].Y - tolerance) return false;
        }
        return true;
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
