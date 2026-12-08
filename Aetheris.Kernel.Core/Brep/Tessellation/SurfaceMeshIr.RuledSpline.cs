using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    private const string RuledSplineChart = "RuledSpline";
    private readonly record struct RuledRailVertex(int Id, double U, Point3D Position);

    private static SurfacePatch? TryBuildRuledSplinePatch(BrepBody body, FaceId face, bool sameSense,
        BSplineSurfaceWithKnots surface, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (surface.DegreeV != 1 || surface.ControlPoints[0].Count != 2 || surface.UClosed || surface.VClosed
            || body.GetLoopIds(face) is not [var loop] || body.GetCoedgeIds(loop).Count != 4) return null;
        var edges = body.GetCoedgeIds(loop).Select(id => plans[body.Topology.GetCoedge(id).EdgeId]).ToArray();
        var rails = edges.Where(edge => edge.CurveKind == CurveGeometryKind.BSpline3).ToArray();
        var seams = edges.Where(edge => edge.CurveKind == CurveGeometryKind.Line3).ToArray();
        if (rails.Length != 2 || seams.Length != 2 || rails.Any(rail => rail.IsClosed)) return null;

        RuledRailVertex[]? Rail(SharedEdgeSamplePlan edge, double v) =>
            MatchSplineBoundary(edge, surface.DomainStartU, surface.DomainEndU, u => surface.Evaluate(u, v));

        var low = Rail(rails[0], surface.DomainStartV);
        var high = Rail(rails[1], surface.DomainEndV);
        if (low is null || high is null)
        {
            low = Rail(rails[1], surface.DomainStartV);
            high = Rail(rails[0], surface.DomainEndV);
        }
        if (low is null || high is null || Seam(low[0].Id, high[0].Id) is not { } start
            || Seam(low[^1].Id, high[^1].Id) is not { } end) return null;

        var cells = new List<SurfaceMeshCell>();
        if (start.Length > 2 && start.Length == end.Length)
        {
            // Twisted ruled faces have curved diagonals even though each
            // generator is straight. Interpolate matching cap samples
            // across the interior without replacing the shared rail samples.
            var stations = low.Concat(high).Select(sample => sample.U).Distinct().Order().Skip(1).SkipLast(1).ToArray();
            var transverse = start.Length - 1;
            if ((long)(stations.Length + 2) * transverse > 200_000) return null;
            var parameters = new Dictionary<int, (double U, double V)>();
            foreach (var sample in low) parameters.Add(sample.Id, (sample.U, surface.DomainStartV));
            foreach (var sample in high) parameters.Add(sample.Id, (sample.U, surface.DomainEndV));
            var previous = low;
            for (var row = 1; row < transverse; row++)
            {
                var v = surface.DomainStartV + (surface.DomainEndV - surface.DomainStartV) * row / transverse;
                var next = new RuledRailVertex[stations.Length + 2];
                next[0] = new(start[row].Id, surface.DomainStartU, start[row].Position);
                next[^1] = new(end[row].Id, surface.DomainEndU, end[row].Position);
                parameters.Add(next[0].Id, (next[0].U, v));
                parameters.Add(next[^1].Id, (next[^1].U, v));
                for (var col = 0; col < stations.Length; col++)
                {
                    var u = stations[col];
                    var point = surface.Evaluate(u, v);
                    var id = nextId++;
                    vertices.Add(new(id, point, u, v));
                    parameters.Add(id, (u, v));
                    next[col + 1] = new(id, u, point);
                }
                StitchSplineRows(previous, next, sameSense, cells);
                previous = next;
            }
            StitchSplineRows(previous, high, sameSense, cells);
            // Either diagonal alone introduces a systematic bias on a twisted
            // strip. Sampling the chart center balances the two orientations.
            var triangles = new List<SurfaceMeshCell>(cells.Count * 4);
            foreach (var cell in cells)
            {
                if (cell is not QuadCell quad)
                {
                    triangles.Add(cell);
                    continue;
                }
                var u = quad.VertexIds.Average(id => parameters[id].U);
                var v = quad.VertexIds.Average(id => parameters[id].V);
                var center = nextId++;
                vertices.Add(new(center, surface.Evaluate(u, v), u, v));
                for (var i = 0; i < 4; i++)
                    triangles.Add(new TriangleCell([quad.VertexIds[i], quad.VertexIds[(i + 1) % 4], center]));
            }
            cells = triangles;
        }
        else if (start.Length == 2 && end.Length == 2)
            StitchSplineRows(low, high, sameSense, cells);
        else return null;
        var boundary = new Dictionary<Point3D, (double U, double V)>();
        foreach (var sample in low) if (!boundary.TryAdd(sample.Position, (sample.U, surface.DomainStartV))) return null;
        foreach (var sample in high) if (!boundary.TryAdd(sample.Position, (sample.U, surface.DomainEndV))) return null;
        for (var i = 1; i + 1 < start.Length; i++)
        {
            var v = surface.DomainStartV + (surface.DomainEndV - surface.DomainStartV) * i / (start.Length - 1);
            boundary[start[i].Position] = (surface.DomainStartU, v);
            boundary[end[i].Position] = (surface.DomainEndU, v);
        }
        var chart = new RuledSplineEvaluator(surface, boundary);
        return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: chart), [loop], cells, sameSense, ChartId: RuledSplineChart);

        SurfaceMeshVertex[]? Seam(int x, int y)
        {
            foreach (var seam in seams)
            {
                if (seam.Samples[0].Id == x && seam.Samples[^1].Id == y) return seam.Samples.ToArray();
                if (seam.Samples[0].Id == y && seam.Samples[^1].Id == x) return seam.Samples.Reverse().ToArray();
            }
            return null;
        }
    }

    private static bool RulingsTurnAtConstantRise(BSplineSurfaceWithKnots surface)
    {
        if (surface is not { DegreeV: 1, IsRational: false, UClosed: false, VClosed: false }
            || surface.ControlPoints[0].Count != 2) return false;
        var first = surface.ControlPoints[0][1] - surface.ControlPoints[0][0];
        if (surface.ControlPoints.Any(row => double.Abs(row[1].Z - row[0].Z - first.Z) > 1e-8)) return false;
        // A nonzero rise here is the gap between two level section rails.
        // A sweep whose rails themselves rise needs its own boundary sampling.
        if (double.Abs(first.Z) > 1e-8
            && surface.ControlPoints.Any(row => double.Abs(row[0].Z - surface.ControlPoints[0][0].Z) > 1e-8)) return false;
        if (!first.TryNormalizeNonzero(out var direction)) return false;
        return Enumerable.Range(1, 8).Any(i =>
        {
            var u = surface.DomainStartU + (surface.DomainEndU - surface.DomainStartU) * i / 8;
            return (surface.Evaluate(u, surface.DomainEndV) - surface.Evaluate(u, surface.DomainStartV))
                .TryNormalizeNonzero(out var ruling) && ruling.Dot(direction) < 0.97;
        });
    }

    private static SurfacePatch? TryBuildCollapsedRuledSplinePatch(BrepBody body, FaceId face, bool sameSense,
        BSplineSurfaceWithKnots surface, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (surface is not { IsRational: false, UClosed: false, VClosed: false }
            || surface.DegreeU != 1 && surface.DegreeV != 1
            || body.GetLoopIds(face) is not [var loop] || body.GetCoedgeIds(loop).Count != 3) return null;
        var (u0, u1, v0, v1) = (surface.DomainStartU, surface.DomainEndU, surface.DomainStartV, surface.DomainEndV);
        const double epsilon = 1e-8;
        bool Collapsed(int j)
        {
            var origin = surface.ControlPoints[0][j];
            return surface.ControlPoints.All(row => (row[j] - origin).Length < epsilon);
        }
        var atStart = Collapsed(0);
        if (atStart == Collapsed(surface.ControlPoints[0].Count - 1)) return null;
        var endV = atStart ? v1 : v0;
        RuledRailVertex[]? left = null;
        RuledRailVertex[]? right = null;
        RuledRailVertex[]? rim = null;
        var boundary = new Dictionary<Point3D, (double U, double V)>();
        foreach (var id in body.GetCoedgeIds(loop))
        {
            var plan = plans[body.Topology.GetCoedge(id).EdgeId];
            if (plan.CurveParameters is not { } parameters || !body.Bindings.TryGetPcurveBinding(id, out var binding)) return null;
            var samples = plan.Samples.Select((sample, i) =>
            {
                var t = binding.SameSense ? parameters[i] : plan.Interval.End - (parameters[i] - plan.Interval.Start);
                var uv = binding.Pcurve.Evaluate(t);
                return (Sample: sample, UV: uv);
            }).ToArray();
            if (samples.Any(item => (surface.Evaluate(item.UV.U, item.UV.V) - item.Sample.Position).Length > 1e-6)) return null;
            foreach (var (sample, uv) in samples) boundary[sample.Position] = (uv.U, uv.V);
            if (samples.All(x => double.Abs(x.UV.U - u0) < epsilon))
                left = samples.Select(x => new RuledRailVertex(x.Sample.Id, x.UV.V, x.Sample.Position)).OrderBy(x => x.U).ToArray();
            else if (samples.All(x => double.Abs(x.UV.U - u1) < epsilon))
                right = samples.Select(x => new RuledRailVertex(x.Sample.Id, x.UV.V, x.Sample.Position)).OrderBy(x => x.U).ToArray();
            else if (samples.All(x => double.Abs(x.UV.V - endV) < epsilon))
                rim = samples.Select(x => new RuledRailVertex(x.Sample.Id, x.UV.U, x.Sample.Position)).OrderBy(x => x.U).ToArray();
            else return null;
        }
        if (left is null || right is null || rim is null || left.Length < 2 || right.Length < 2 || rim.Length < 2
            || double.Abs(left[0].U - v0) >= epsilon || double.Abs(right[0].U - v0) >= epsilon
            || double.Abs(left[^1].U - v1) >= epsilon || double.Abs(right[^1].U - v1) >= epsilon
            || double.Abs(rim[0].U - u0) >= epsilon || double.Abs(rim[^1].U - u1) >= epsilon
            || (atStart ? left[0].Id != right[0].Id || left[^1].Id != rim[0].Id || right[^1].Id != rim[^1].Id
                : left[^1].Id != right[^1].Id || left[0].Id != rim[0].Id || right[0].Id != rim[^1].Id)) return null;

        var cells = new List<SurfaceMeshCell>();
        if (surface.DegreeU == 1 && rim.Length == 2)
            StitchSplineRows(left, right, !sameSense, cells);
        else if (surface.DegreeV == 1 && left.Length == right.Length
            && left.Zip(right).All(pair => double.Abs(pair.First.U - pair.Second.U) < epsilon))
        {
            var apex = atStart ? left[0] : left[^1];
            var previous = atStart ? [apex] : rim;
            for (var row = 1; row + 1 < left.Length; row++)
            {
                var v = left[row].U;
                var next = new RuledRailVertex[rim.Length];
                next[0] = left[row] with { U = u0 };
                next[^1] = right[row] with { U = u1 };
                for (var i = 1; i + 1 < next.Length; i++)
                {
                    var u = rim[i].U;
                    var point = surface.Evaluate(u, v);
                    var id = nextId++;
                    vertices.Add(new(id, point, u, v));
                    next[i] = new(id, u, point);
                }
                StitchSplineRows(previous, next, sameSense, cells);
                previous = next;
            }
            StitchSplineRows(previous, atStart ? rim : [apex], sameSense, cells);
        }
        else return null;
        var chart = new RuledSplineEvaluator(surface, boundary, SingularV: atStart ? v0 : v1);
        return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: chart), [loop], cells, sameSense, ChartId: RuledSplineChart);
    }

    private static RuledRailVertex[]? MatchSplineBoundary(SharedEdgeSamplePlan edge, double start, double end,
        Func<double, Point3D> evaluate)
    {
        if (edge.IsClosed || edge.SplineParameters is not { Count: > 1 } parameters) return null;
        var reversed = parameters[0] > parameters[^1];
        if (double.Abs((reversed ? parameters[^1] : parameters[0]) - start) > 1e-9
            || double.Abs((reversed ? parameters[0] : parameters[^1]) - end) > 1e-9) return null;
        var rail = new RuledRailVertex[parameters.Count];
        for (var i = 0; i < rail.Length; i++)
        {
            var index = reversed ? rail.Length - 1 - i : i;
            var sample = edge.Samples[index];
            if ((evaluate(parameters[index]) - sample.Position).Length > 1e-7) return null;
            rail[i] = new(sample.Id, parameters[index], sample.Position);
        }
        return rail;
    }

    private static void StitchSplineRows(RuledRailVertex[] low, RuledRailVertex[] high, bool sameSense, List<SurfaceMeshCell> cells)
    {
        var a = 0;
        var b = 0;
        while (a < low.Length - 1 || b < high.Length - 1)
        {
            var nextLow = a + 1 < low.Length ? low[a + 1].U : double.PositiveInfinity;
            var nextHigh = b + 1 < high.Length ? high[b + 1].U : double.PositiveInfinity;
            if (double.Abs(nextLow - nextHigh) <= 1e-12)
            {
                var ids = new[] { low[a].Id, low[a + 1].Id, high[b + 1].Id, high[b].Id };
                if (ids[1] == ids[2])
                    cells.Add(new TriangleCell(Orient([ids[0], ids[1], ids[3]], sameSense)));
                else if (ids[0] == ids[3])
                    cells.Add(new TriangleCell(Orient([ids[0], ids[1], ids[2]], sameSense)));
                else
                    cells.Add(new QuadCell(Orient(ids, sameSense)));
                a++;
                b++;
            }
            else if (nextLow < nextHigh)
            {
                cells.Add(new TriangleCell(Orient([low[a].Id, low[a + 1].Id, high[b].Id], sameSense)));
                a++;
            }
            else
            {
                cells.Add(new TriangleCell(Orient([low[a].Id, high[b + 1].Id, high[b].Id], sameSense)));
                b++;
            }
        }
    }

    private sealed record RuledSplineEvaluator(BSplineSurfaceWithKnots Surface, IReadOnlyDictionary<Point3D, (double U, double V)> Boundary,
        string StableId = RuledSplineChart, double? SingularV = null)
        : ISurfaceMeshBoundedPatch
    {
        public double MinimumU => Surface.DomainStartU;
        public double MaximumU => Surface.DomainEndU;
        public double MinimumV => Surface.DomainStartV;
        public double MaximumV => Surface.DomainEndV;

        public SurfaceMeshParametricJet Evaluate(double u, double v)
        {
            if (SingularV is not { } singular || double.Abs(v - singular) > 1e-10)
                return SplineJet(Surface, u, v);
            var inside = v + (v == MinimumV ? 1 : -1) * (MaximumV - MinimumV) * 1e-5;
            return SplineJet(Surface, u, inside) with { Point = Surface.Evaluate(u, v) };
        }

        public bool TryProject(Point3D point, out double u, out double v)
        {
            if (Boundary.TryGetValue(point, out var uv)) { (u, v) = uv; return true; }
            var result = BrepPcurveRecovery.ProjectSplinePoint(Surface, point, null, 1e-7);
            (u, v) = (result.Uv.U, result.Uv.V);
            return result.Success;
        }
    }

    private static SurfaceMeshParametricJet SplineJet(BSplineSurfaceWithKnots surface, double u, double v)
    {
        var stepU = (surface.DomainEndU - surface.DomainStartU) * 1e-6d;
        var loU = double.Max(surface.DomainStartU, u - stepU);
        var hiU = double.Min(surface.DomainEndU, u + stepU);
        var du = (surface.Evaluate(hiU, v) - surface.Evaluate(loU, v)) * (1d / (hiU - loU));
        var stepV = (surface.DomainEndV - surface.DomainStartV) * 1e-6d;
        var loV = surface.DegreeV == 1 ? surface.DomainStartV : double.Max(surface.DomainStartV, v - stepV);
        var hiV = surface.DegreeV == 1 ? surface.DomainEndV : double.Min(surface.DomainEndV, v + stepV);
        var dv = (surface.Evaluate(u, hiV) - surface.Evaluate(u, loV)) * (1d / (hiV - loV));
        return new(surface.Evaluate(u, v), du, dv);
    }
}
