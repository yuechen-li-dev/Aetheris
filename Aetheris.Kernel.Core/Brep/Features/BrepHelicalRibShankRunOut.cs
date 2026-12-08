using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

public static partial class BrepHelicalRib
{
    /// <summary>
    /// Realizes an external trapezoidal ridge with a square axial end. The shank starts at the
    /// crest radius, tapers over the first part of the thread, and continues at the root radius.
    /// The rib's axial start and start angle establish the phase of the right-handed thread;
    /// the phase repeats across the taper and the axial end cuts the ridge square.
    /// </summary>
    public static KernelResult<BrepHelicalRibResult> CreateWithShankRunOut(
        HelicalRibGeometry rib, double runoutLength)
    {
        ArgumentNullException.ThrowIfNull(rib);
        var p = rib.Parameters;
        var runoutStart = p.AxialStartMm;
        var runoutEnd = runoutStart + runoutLength;
        var threadEnd = p.AxialEndMm;
        const double margin = 1e-6d;
        if (p.Intent != HelicalProfileIntent.AddRib
            || !(p.SupportAxialMinMm + margin < runoutStart && runoutStart + margin < runoutEnd
                && runoutEnd + margin < threadEnd && threadEnd + margin < p.SupportAxialMaxMm)
            || rib.Turns > 40d)
            return Failure("shank-runout-bounds", "Require an external ridge of at most 40 turns, with stock before its taper and after its square end.");
        try
        {
            return new ShankRunOutBuilder(rib, runoutStart, runoutEnd, threadEnd).Build();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OverflowException)
        {
            return Failure("shank-runout-construction-failed", ex.Message);
        }
    }

    // Each cell in the unwrapped (angle, axial) chart is a convex polygon with affine radius.
    // Comparing the ridge and stock radii clips a cell by one line. The chosen region supplies
    // its surface, and each pair of adjacent regions adds the same edge to the topology.
    private sealed class ShankRunOutBuilder(HelicalRibGeometry rib, double runoutStart, double runoutEnd, double threadEnd)
    {
        private const double Turn = 2d * double.Pi;
        private const double Epsilon = 1e-9d;
        private readonly HelicalRibParameters p = rib.Parameters;
        private readonly TopologyBuilder topology = new();
        private readonly BrepGeometryStore geometry = new();
        private readonly BrepBindingModel bindings = new();
        private readonly Dictionary<VertexId, Point3D> points = [];
        private readonly Dictionary<(VertexId, VertexId, int), RunOutEdge> edges = [];
        private readonly Dictionary<EdgeId, string> edgeRoles = [];
        private readonly Dictionary<FaceId, string> faces = [];
        private readonly Dictionary<FaceId, QualifiedHelicalRibSurface> splines = [];
        private readonly List<RunOutCell> cells = [];
        private int surfaceCount;
        private double seamAngle;

        private sealed record RunOutCell(ChartPoint[] Polygon, RunOutSupport Support);
        private sealed record RunOutSupport(SurfaceGeometryId Id, string Role, Func<ChartPoint, double> Radius,
            Func<ChartPoint, SurfaceParameterPoint> Uv, QualifiedHelicalRibSurface? Flank = null);
        private readonly record struct ChartPoint(double Angle, double Z);
        private readonly record struct ChartVertex(double Angle, double Z, double Radius);
        private readonly record struct RunOutEdge(EdgeId Id, VertexId From, ParameterInterval Trim);

        public KernelResult<BrepHelicalRibResult> Build()
        {
            var lead = p.PitchMm / Turn;
            var offsets = new[] { -p.RootWidthMm / 2d, -p.CrestWidthMm / 2d, p.CrestWidthMm / 2d,
                p.RootWidthMm / 2d, p.PitchMm - p.RootWidthMm / 2d };
            var clock = ChooseChartClock(lead, offsets);
            seamAngle = p.StartAngleRadians + clock;
            var axis = p.Axis.ToVector();
            var reference = Direction3D.Create(Radial(seamAngle));
            var high = Cylinder(p.CrestRadiusMm, "Crest");
            var low = Cylinder(p.RootRadiusMm, "RootCylinderSkin");
            var slope = (p.CrestRadiusMm - p.RootRadiusMm) / (runoutEnd - runoutStart);
            var apex = runoutStart + p.CrestRadiusMm / slope;
            var cone = new ConeSurface(p.AxisOrigin + axis * runoutStart, Direction3D.Create(-axis),
                p.CrestRadiusMm, double.Atan(slope), reference);
            var taper = new RunOutSupport(AddSurface(SurfaceGeometry.FromCone(cone)), "ShankRunOut.Cone",
                point => p.CrestRadiusMm - slope * (point.Z - runoutStart), point => new(-point.Angle, apex - point.Z));

            var startTurn = (int)double.Floor((runoutStart - p.AxialStartMm) / p.PitchMm) - 2;
            var endTurn = (int)double.Ceiling((threadEnd - p.AxialStartMm) / p.PitchMm) + 1;
            var wallFaces = new List<(ChartPoint A, ChartPoint B, RunOutSupport Support)>();
            for (var half = 0; half < 2; half++)
            {
                var a = half * double.Pi;
                var b = a + double.Pi;
                cells.Add(new(Rectangle(a, b, p.SupportAxialMinMm, runoutStart), high));
                cells.Add(new(Rectangle(a, b, threadEnd, p.SupportAxialMaxMm), low));
                for (var turn = startTurn; turn <= endTurn; turn++)
                {
                    var center = p.AxialStartMm + turn * p.PitchMm + lead * clock;
                    // At the cone's radius, the width of the ridge is affine in z.
                    // Trace the full cone gap between two turns as one polygon.
                    double RelativeHeight(ChartPoint point) => point.Z - center - lead * point.Angle;
                    double RidgeHalfWidth(ChartPoint point) => p.CrestWidthMm / 2d
                        + (p.RootWidthMm - p.CrestWidthMm) * (point.Z - runoutStart) / (2d * (runoutEnd - runoutStart));
                    var coneBand = Clip(Rectangle(a, b, runoutStart, runoutEnd),
                        point => RelativeHeight(point) - RidgeHalfWidth(point));
                    AddCell(Clip(coneBand, point => p.PitchMm - RelativeHeight(point) - RidgeHalfWidth(point)), taper);
                    for (var side = 0; side < 4; side++)
                    {
                        var start = center + offsets[side];
                        var end = center + offsets[side + 1];
                        double Profile(ChartPoint point) => point.Z - start - lead * point.Angle;
                        var band = Clip(Rectangle(a, b, runoutStart, threadEnd), Profile);
                        band = Clip(band, point => end - start - Profile(point));
                        if (!HasArea(band)) continue;

                        var ridge = side switch
                        {
                            1 => high,
                            3 => low,
                            _ => Flank(center, start, end, (HelicalRibSideRole)side)
                        };
                        double Exposed(ChartPoint point) => ridge.Radius(point) - taper.Radius(point);
                        // Past the taper the cone extension is below the minor radius. The
                        // same half-plane therefore admits the whole exposed ridge there without
                        // introducing an artificial axial seam on its crest or flanks.
                        AddCell(Clip(band, Exposed), ridge);
                    }
                }
            }

            // Transfer vertices along periodic seams and constant-z joins so neighboring
            // polygons agree about where the topological edges begin and end.
            var sites = cells.SelectMany(cell => cell.Polygon).Distinct().ToArray();
            foreach (var cell in cells)
            {
                var boundary = SplitBoundary(cell.Polygon, sites);
                var chartEdges = Sides(boundary).ToArray();
                MakeFace(cell.Support.Id, cell.Support.Role, chartEdges.Select(edge => (
                    At(edge.A, cell.Support), At(edge.B, cell.Support),
                    (SurfaceParameterPoint?)cell.Support.Uv(edge.A), (SurfaceParameterPoint?)cell.Support.Uv(edge.B))),
                    cell.Support.Flank);
                wallFaces.AddRange(chartEdges.Where(edge => Near(edge.A.Z, threadEnd) && Near(edge.B.Z, threadEnd)
                        && edge.B.Angle < edge.A.Angle && !ReferenceEquals(cell.Support, low))
                    .Select(edge => (edge.A, edge.B, cell.Support)));
            }

            var endPlane = Plane(threadEnd, p.Axis);
            foreach (var (a, b, support) in wallFaces)
            {
                // The outer side walks backwards at its upper edge. The square termination
                // reverses that edge and closes against the smaller cylinder.
                var boundary = new[] { At(b, support), At(a, support), At(a, low), At(b, low) };
                MakeFace(endPlane, "EndCap", Sides(boundary).Select(edge =>
                    (edge.A, edge.B, (SurfaceParameterPoint?)null, (SurfaceParameterPoint?)null)));
            }
            CloseEnd(p.SupportAxialMinMm, p.CrestRadiusMm, "Support.BottomCap", false);
            CloseEnd(p.SupportAxialMaxMm, p.RootRadiusMm, "Support.TopCap", true);
            var shell = topology.AddShell(faces.Keys.ToArray());
            topology.AddBody([shell]);
            var body = new BrepBody(topology.Model, geometry, bindings, points);
            var validation = BrepBindingValidator.Validate(body, true);
            if (!validation.IsSuccess) return KernelResult<BrepHelicalRibResult>.Failure(validation.Diagnostics);
            var preflight = BrepExportPreflight.Validate(body);
            if (!preflight.IsValid)
                return Failure("preflight", string.Join("; ", preflight.Diagnostics
                    .Where(d => d.Severity == BrepExportPreflightSeverity.Error)
                    .Take(8).Select(d => d.Code + ": " + d.Message)));
            return KernelResult<BrepHelicalRibResult>.Success(new(rib, body, faces, edgeRoles, splines, 1));

            RunOutSupport Cylinder(double radius, string role) => new(
                AddSurface(SurfaceGeometry.FromCylinder(new CylinderSurface(p.AxisOrigin, p.Axis, radius, reference))),
                role, _ => radius, point => new(point.Angle, point.Z));
            SurfaceGeometryId Plane(double z, Direction3D normal) => AddSurface(SurfaceGeometry.FromPlane(
                new PlaneSurface(p.AxisOrigin + axis * z, normal, reference)));
            void CloseEnd(double z, double radius, string role, bool up)
            {
                var plane = Plane(z, up ? p.Axis : Direction3D.Create(-axis));
                var angles = up ? new[] { 0d, double.Pi, Turn } : [Turn, double.Pi, 0d];
                var rim = angles.Select(angle => new ChartVertex(angle, z, radius)).ToArray();
                MakeFace(plane, role, rim.Zip(rim.Skip(1), (a, b) =>
                    (a, b, (SurfaceParameterPoint?)null, (SurfaceParameterPoint?)null)));
            }
        }

        private void AddCell(ChartPoint[] polygon, RunOutSupport support)
        {
            if (HasArea(polygon)) cells.Add(new(polygon, support));
        }

        private double ChooseChartClock(double lead, double[] offsets)
        {
            // Diametrically opposite chart seams share a clock modulo pi.
            // Keep them away from profile corners on the taper and end planes
            // without moving the authored phase of the helical ridge.
            var stations = new[] { runoutStart, runoutEnd, threadEnd };
            var events = stations.SelectMany(z => offsets.Take(4).Select(offset =>
            {
                var angle = (z - p.AxialStartMm - offset) / lead % double.Pi;
                return angle < 0d ? angle + double.Pi : angle;
            })).Order().ToArray();
            var wrapped = events.Skip(1).Append(events[0] + double.Pi);
            var gap = events.Zip(wrapped).MaxBy(pair => pair.Second - pair.First);
            return (gap.First + (gap.Second - gap.First) / 2d) % double.Pi;
        }

        private RunOutSupport Flank(double center, double start, double end, HelicalRibSideRole side)
        {
            var parameters = p with { AxialStartMm = center, AxialEndMm = center + p.PitchMm, StartAngleRadians = seamAngle,
                SupportAxialMinMm = double.Min(p.SupportAxialMinMm, center - p.RootWidthMm),
                SupportAxialMaxMm = double.Max(p.SupportAxialMaxMm, center + p.PitchMm + p.RootWidthMm) };
            var turn = HelicalRibGeometry.Create(parameters);
            if (!turn.IsSuccess) throw new InvalidOperationException(turn.Diagnostics[0].Message);
            var spline = HelicalRibSurfaceRealizer.Realize(turn.Value, side);
            if (!spline.IsSuccess) throw new InvalidOperationException(spline.Diagnostics[0].Message);
            var leading = side == HelicalRibSideRole.LeadingFlank;
            var r0 = leading ? p.RootRadiusMm : p.CrestRadiusMm;
            var r1 = leading ? p.CrestRadiusMm : p.RootRadiusMm;
            double Across(ChartPoint point) => (point.Z - start - p.PitchMm * point.Angle / Turn) / (end - start);
            return new(AddSurface(SurfaceGeometry.FromBSplineSurfaceWithKnots(spline.Value.Surface)), side.ToString(),
                point => r0 + (r1 - r0) * Across(point),
                point => new(seamAngle + point.Angle, Across(point)), spline.Value);
        }

        private SurfaceGeometryId AddSurface(SurfaceGeometry surface)
        {
            var id = new SurfaceGeometryId(++surfaceCount);
            geometry.AddSurface(id, surface);
            return id;
        }

        private void MakeFace(SurfaceGeometryId surface, string role,
            IEnumerable<(ChartVertex A, ChartVertex B, SurfaceParameterPoint? UvA, SurfaceParameterPoint? UvB)> boundary,
            QualifiedHelicalRibSurface? flank = null)
        {
            var uses = new List<(RunOutEdge Edge, bool Reverse, PcurveGeometry? Uv)>();
            foreach (var (a, b, uvA, uvB) in boundary)
            {
                var from = Vertex(a);
                var to = Vertex(b);
                if (from == to) continue;
                // The two half-circles of an end rim share the same endpoint pair.
                var half = Near(a.Angle, b.Angle) ? 0 : (a.Angle + b.Angle) / 2d < double.Pi ? 1 : 2;
                var key = from.Value < to.Value ? (from, to, half) : (to, from, half);
                if (!edges.TryGetValue(key, out var edge))
                {
                    var (curve, interval) = CreateCurve(a, b);
                    var id = topology.AddEdge(from, to);
                    var curveId = new CurveGeometryId(id.Value);
                    geometry.AddCurve(curveId, curve);
                    bindings.AddEdgeBinding(new(id, curveId, interval));
                    edgeRoles.Add(id, "ShankRunOut.Boundary");
                    edges.Add(key, edge = new(id, from, interval));
                }
                var reverse = from != edge.From;
                var uv = uvA is { } first && uvB is { } last
                    ? PcurveGeometry.Line(edge.Trim, reverse ? last : first, reverse ? first : last)
                    : (PcurveGeometry?)null;
                uses.Add((edge, reverse, uv));
            }
            if (uses.Count < 2) throw new InvalidOperationException($"Degenerate {role} boundary.");
            var loop = topology.AllocateLoopId();
            var coedges = uses.Select(_ => topology.AllocateCoedgeId()).ToArray();
            for (var i = 0; i < uses.Count; i++)
                topology.AddCoedge(new(coedges[i], uses[i].Edge.Id, loop, coedges[(i + 1) % uses.Count],
                    coedges[(i + uses.Count - 1) % uses.Count], uses[i].Reverse));
            topology.AddLoop(new Loop(loop, coedges));
            var face = topology.AddFace([loop]);
            bindings.AddFaceBinding(new(face, surface));
            bindings.AddFaceBoundaryRoleBinding(new(face, loop, FaceBoundaryRole.Outer));
            for (var i = 0; i < uses.Count; i++)
                if (uses[i].Uv is { } uv) bindings.AddPcurveBinding(new(coedges[i], face, surface, uv));
            faces.Add(face, role);
            if (flank is not null) splines.Add(face, flank);
        }

        private VertexId Vertex(ChartVertex vertex)
        {
            var point = World(vertex);
            foreach (var (id, prior) in points)
                if ((point - prior).LengthSquared <= Epsilon * Epsilon) return id;
            var result = topology.AddVertex();
            points.Add(result, point);
            return result;
        }

        private Point3D World(ChartVertex vertex) =>
            p.AxisOrigin + p.Axis.ToVector() * vertex.Z + Radial(vertex.Angle + seamAngle) * vertex.Radius;

        private Vector3D Radial(double angle) => p.StartRadial.ToVector() * double.Cos(angle)
            + p.Axis.ToVector().Cross(p.StartRadial.ToVector()) * double.Sin(angle);

        private (CurveGeometry Curve, ParameterInterval Trim) CreateCurve(ChartVertex a, ChartVertex b)
        {
            var delta = b.Angle - a.Angle;
            if (Near(delta, 0d))
            {
                var first = World(a);
                var difference = World(b) - first;
                return (CurveGeometry.FromLine(new(first, Direction3D.Create(difference))), new(0d, difference.Length));
            }
            if (Near(a.Z, b.Z) && Near(a.Radius, b.Radius))
            {
                var normal = delta > 0d ? p.Axis : Direction3D.Create(-p.Axis.ToVector());
                return (CurveGeometry.FromCircle(new(p.AxisOrigin + p.Axis.ToVector() * a.Z, normal,
                    a.Radius, Direction3D.Create(Radial(a.Angle + seamAngle)))), new(0d, double.Abs(delta)));
            }
            var interval = new ParameterInterval(0d, double.Abs(delta));
            var firstAngle = a.Angle + seamAngle;
            var sign = double.Sign(delta);
            return (CurveGeometry.FromBSpline(RealizeRunOutSpiral(p.AxisOrigin, p.Axis.ToVector(),
                angle => Radial(firstAngle + sign * angle),
                angle => Radial(firstAngle + sign * angle + double.Pi / 2d) * sign,
                interval.Start, interval.End, a.Radius, b.Radius, a.Z, b.Z)), interval);
        }

        private static ChartVertex At(ChartPoint point, RunOutSupport support) =>
            new(point.Angle, point.Z, support.Radius(point));

        private static bool Near(double a, double b) => double.Abs(a - b) <= Epsilon;

        private static ChartPoint[] Rectangle(double a, double b, double bottom, double top) =>
            [new(a, bottom), new(b, bottom), new(b, top), new(a, top)];

        private static bool HasArea(ChartPoint[] polygon) => polygon.Length >= 3 &&
            Sides(polygon).Sum(edge => edge.A.Angle * (edge.B.Z - polygon[0].Z)
                - edge.B.Angle * (edge.A.Z - polygon[0].Z)) > Epsilon * Epsilon;

        private static IEnumerable<(T A, T B)> Sides<T>(T[] polygon) =>
            polygon.Select((point, index) => (point, polygon[(index + 1) % polygon.Length]));

        private static ChartPoint[] Clip(ChartPoint[] polygon, Func<ChartPoint, double> signedDistance)
        {
            var result = new List<ChartPoint>();
            foreach (var (a, b) in Sides(polygon))
            {
                var da = signedDistance(a);
                var db = signedDistance(b);
                if (da >= -Epsilon) result.Add(a);
                if (!(da < -Epsilon && db > Epsilon || da > Epsilon && db < -Epsilon)) continue;
                var fraction = da / (da - db);
                result.Add(new(a.Angle + (b.Angle - a.Angle) * fraction, a.Z + (b.Z - a.Z) * fraction));
            }
            return result.ToArray();
        }

        private static ChartPoint[] SplitBoundary(ChartPoint[] polygon, ChartPoint[] sites)
        {
            var result = new List<ChartPoint>();
            foreach (var (a, b) in Sides(polygon))
            {
                result.Add(a);
                if (Near(a.Angle, b.Angle))
                {
                    var seam = Near(a.Angle, 0d) || Near(a.Angle, Turn);
                    var between = sites.Where(point => (Near(point.Angle, a.Angle)
                            || seam && (Near(point.Angle, 0d) || Near(point.Angle, Turn)))
                        && Between(point.Z, a.Z, b.Z));
                    result.AddRange(between.OrderBy(point => point.Z * double.Sign(b.Z - a.Z))
                        .Select(point => new ChartPoint(a.Angle, point.Z)));
                }
                else if (Near(a.Z, b.Z))
                    result.AddRange(sites.Where(point => Near(point.Z, a.Z) && Between(point.Angle, a.Angle, b.Angle))
                        .OrderBy(point => point.Angle * double.Sign(b.Angle - a.Angle))
                        .Select(point => new ChartPoint(point.Angle, a.Z)));
            }
            return result.ToArray();

            static bool Between(double value, double a, double b) =>
                value > double.Min(a, b) + Epsilon && value < double.Max(a, b) - Epsilon;
        }
    }
}
