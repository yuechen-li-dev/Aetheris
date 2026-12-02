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
        BSplineSurfaceWithKnots surface, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans)
    {
        if (surface.DegreeV != 1 || surface.ControlPoints[0].Count != 2 || surface.UClosed || surface.VClosed
            || body.GetLoopIds(face) is not [var loop] || body.GetCoedgeIds(loop).Count != 4) return null;
        var edges = body.GetCoedgeIds(loop).Select(id => plans[body.Topology.GetCoedge(id).EdgeId]).ToArray();
        var rails = edges.Where(edge => edge.CurveKind == CurveGeometryKind.BSpline3).ToArray();
        var seams = edges.Where(edge => edge.CurveKind == CurveGeometryKind.Line3).ToArray();
        if (rails.Length != 2 || seams.Length != 2 || rails.Any(rail => rail.IsClosed) || seams.Any(seam => seam.Samples.Count != 2)) return null;

        RuledRailVertex[]? Rail(SharedEdgeSamplePlan edge, double v) =>
            MatchSplineBoundary(edge, surface.DomainStartU, surface.DomainEndU, u => surface.Evaluate(u, v));

        var low = Rail(rails[0], surface.DomainStartV);
        var high = Rail(rails[1], surface.DomainEndV);
        if (low is null || high is null)
        {
            low = Rail(rails[1], surface.DomainStartV);
            high = Rail(rails[0], surface.DomainEndV);
        }
        if (low is null || high is null || !Joins(low[0].Id, high[0].Id) || !Joins(low[^1].Id, high[^1].Id)) return null;

        var cells = new List<SurfaceMeshCell>();
        StitchSplineRows(low, high, sameSense, cells);
        var boundary = new Dictionary<Point3D, (double U, double V)>();
        foreach (var sample in low) if (!boundary.TryAdd(sample.Position, (sample.U, surface.DomainStartV))) return null;
        foreach (var sample in high) if (!boundary.TryAdd(sample.Position, (sample.U, surface.DomainEndV))) return null;
        var chart = new RuledSplineEvaluator(surface, boundary);
        return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: chart), [loop], cells, sameSense, ChartId: RuledSplineChart);

        bool Joins(int x, int y) => seams.Any(seam => (seam.Samples[0].Id == x && seam.Samples[^1].Id == y)
            || (seam.Samples[0].Id == y && seam.Samples[^1].Id == x));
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
                cells.Add(new QuadCell(Orient([low[a].Id, low[a + 1].Id, high[b + 1].Id, high[b].Id], sameSense)));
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
        string StableId = RuledSplineChart)
        : ISurfaceMeshBoundedPatch
    {
        public double MinimumU => Surface.DomainStartU;
        public double MaximumU => Surface.DomainEndU;
        public double MinimumV => Surface.DomainStartV;
        public double MaximumV => Surface.DomainEndV;

        public SurfaceMeshParametricJet Evaluate(double u, double v) => SplineJet(Surface, u, v);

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
