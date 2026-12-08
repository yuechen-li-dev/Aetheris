using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    private const string BilinearDiskChart = "BilinearDisk";

    private static SurfacePatch? TryBuildBilinearDisk(BrepBody body, FaceId face, bool sameSense,
        BSplineSurfaceWithKnots spline, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        var loops = body.GetLoopIds(face);
        if (loops.Count is < 1 or > 2 || spline is not { DegreeU: 1, DegreeV: 1, IsRational: false }
            || spline.ControlPoints.Count != 2 || spline.ControlPoints[0].Count != 2) return null;
        var firstEdges = body.GetCoedgeIds(loops[0]).Select(use => body.Topology.GetCoedge(use).EdgeId).ToHashSet();
        if (firstEdges.Count == 0 || firstEdges.Any(edge => plans[edge].CurveKind != CurveGeometryKind.BSpline3)) return null;
        var wall = body.Topology.Faces.Where(other => other.Id != face)
            .FirstOrDefault(other => body.TryGetFaceSurfaceGeometry(other.Id, out var support) && support?.Cylinder is not null
                && body.GetEdges(other.Id).Any(firstEdges.Contains));
        if (wall is null || body.GetFaceSurface(wall.Id).Cylinder is not { } cylinder) return null;

        var chart = new BilinearDiskEvaluator(spline, cylinder);
        var net = spline.ControlPoints;
        var mixed = (net[1][1] - net[1][0]) - (net[0][1] - net[0][0]);
        var determinant = chart.TransverseU.Cross(chart.TransverseV).Dot(cylinder.Axis.ToVector());
        if (double.Abs(determinant) <= Epsilon || chart.Transverse(mixed).Length > 1e-9d * double.Max(1d, mixed.Length))
            return null;
        var rings = loops.Select(loop => ReadCircularRing(body, loop, plans, Project, allowSplineEdges: true)).ToArray();
        if (rings.Any(ring => ring is null)) return null;
        var outer = rings.MaxBy(ring => ring!.Station)!;
        var inner = rings.Length == 2 ? rings.Single(ring => ring != outer) : null;
        var forward = sameSense == (determinant > 0d);
        if (outer.Forward != forward || (inner is not null
                && (inner.Forward == forward || outer.Station - inner.Station <= Epsilon))) return null;

        var radius = outer.Station;
        var low = inner?.Station ?? 0d;
        var span = radius - low;
        var minimumWidth = double.Abs(determinant) / double.Hypot(chart.TransverseU.Length, chart.TransverseV.Length);
        var curvature = mixed.Length / (minimumWidth * minimumWidth);
        var rows = double.Ceiling(double.Max(4d, double.Max(
            double.Sqrt(curvature * span * span / (4d * policy.TargetChordalError)),
            curvature * span / policy.TargetNormalErrorRadians)));
        if (!double.IsFinite(rows) || rows > policy.MaxBoundarySamples
            || rows * outer.Samples.Length * 2d > TrimChartTriangleLimit) return null;
        var pole = -1;
        if (inner is null)
        {
            var center = Evaluate(0d, 0d);
            pole = nextId++;
            vertices.Add(new(pole, center));
        }
        var cells = new List<SurfaceMeshCell>();
        var previous = inner?.Samples;
        for (var row = 1; row <= (int)rows; row++)
        {
            var current = row == (int)rows ? outer.Samples : AddRing(outer.Samples, low + span * row / rows, Evaluate, vertices, ref nextId);
            if (previous is null)
                for (var i = 0; i < current.Length; i++)
                    cells.Add(new TriangleCell(Orient([pole, current[i].Id, current[(i + 1) % current.Length].Id], forward)));
            else StitchRings(previous, current, !forward, cells);
            previous = current;
        }
        return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: chart),
            loops, cells, sameSense, ChartId: BilinearDiskChart);

        (double U, double V)? Project(Point3D point)
        {
            if (!chart.TryProject(point, out var u, out var v)
                || (spline.Evaluate(u, v) - point).Length > 1e-7d) return null;
            var transverse = chart.Transverse(point - cylinder.Origin);
            return (double.Atan2(transverse.Dot(cylinder.YAxis.ToVector()), transverse.Dot(cylinder.XAxis.ToVector())), transverse.Length);
        }

        Point3D Evaluate(double angle, double radius)
        {
            chart.TryProject(cylinder.Origin + (cylinder.XAxis.ToVector() * double.Cos(angle)
                + cylinder.YAxis.ToVector() * double.Sin(angle)) * radius, out var u, out var v);
            return spline.Evaluate(u, v);
        }
    }

    private sealed record BilinearDiskEvaluator(BSplineSurfaceWithKnots Surface, CylinderSurface Cylinder) : ISurfaceMeshBoundedPatch
    {
        public string StableId => BilinearDiskChart;
        public double MinimumU => Surface.DomainStartU;
        public double MaximumU => Surface.DomainEndU;
        public double MinimumV => Surface.DomainStartV;
        public double MaximumV => Surface.DomainEndV;
        public Vector3D TransverseU => Transverse(Surface.ControlPoints[1][0] - Surface.ControlPoints[0][0]);
        public Vector3D TransverseV => Transverse(Surface.ControlPoints[0][1] - Surface.ControlPoints[0][0]);

        public Vector3D Transverse(Vector3D vector)
        {
            var axis = Cylinder.Axis.ToVector();
            return vector - axis * vector.Dot(axis);
        }

        public SurfaceMeshParametricJet Evaluate(double u, double v) => SplineJet(Surface, u, v);

        public bool TryProject(Point3D point, out double u, out double v)
        {
            var axis = Cylinder.Axis.ToVector();
            var offset = Transverse(point - Surface.ControlPoints[0][0]);
            var across = TransverseU;
            var along = TransverseV;
            var area = across.Cross(along).Dot(axis);
            var a = offset.Cross(along).Dot(axis) / area;
            var b = across.Cross(offset).Dot(axis) / area;
            u = double.Lerp(MinimumU, MaximumU, double.Clamp(a, 0d, 1d));
            v = double.Lerp(MinimumV, MaximumV, double.Clamp(b, 0d, 1d));
            return a >= -1e-9d && a <= 1d + 1e-9d && b >= -1e-9d && b <= 1d + 1e-9d;
        }
    }
}
