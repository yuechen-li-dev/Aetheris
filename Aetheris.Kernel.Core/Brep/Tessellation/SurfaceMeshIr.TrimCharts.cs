using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    private const string CylinderTrimChart = "CylinderTrim";
    private const string ConeTrimChart = "ConeTrim";
    private const string SphereTrimChart = "SphereTrim";
    private const string TorusTrimChart = "TorusTrim";
    private const string SplineTrimChart = "SplineTrim";
    private const int TrimChartTriangleLimit = 65_536;

    private readonly record struct TrimChartLayout(double ScaleU, double ScaleV = 1d, bool SeedInterior = false);

    private static bool RefineSplineBoundaryNormals(BrepBody body, FaceBoundaryUse[] uses, BSpline3Curve curve,
        ParameterInterval interval, SurfaceMeshPolicy policy, bool refineAnalyticTrims,
        ref List<(double Parameter, Point3D Point)> samples)
    {
        var charts = new List<(BSplineSurfaceWithKnots Surface, CoedgePcurveBinding Binding)>();
        var analytic = new List<SurfaceGeometry>();
        foreach (var use in uses)
        {
            if (!body.TryGetFaceSurfaceGeometry(use.FaceId, out var surface) || surface is null) continue;
            if (refineAnalyticTrims && HasAnalyticTrimNormal(surface))
                analytic.Add(surface);
            if (body.GetLoopIds(use.FaceId).Count == 2 && surface.BSplineSurfaceWithKnots is { } spline
                && body.Bindings.TryGetPcurveBinding(use.CoedgeId, out var binding))
                charts.Add((spline, binding));
        }
        // Structured faces already plan the edges they share with planar and
        // spline supports. Use this chart-normal rule for shared analytic trims.
        if (analytic.Count != uses.Length) analytic.Clear();
        if (charts.Count == 0 && analytic.Count == 0) return true;

        // The edge tangent alone does not bound the variation of the incident
        // surface normals. Resolve both before the face charts reuse this edge.
        var cosine = double.Cos(policy.TargetNormalErrorRadians * 0.8d);
        var refined = new List<(double Parameter, Point3D Point)> { samples[0] };
        for (var i = 0; i + 1 < samples.Count; i++)
            if (!Append(samples[i], samples[i + 1], 0)) return false;
        samples = refined;
        return true;

        bool Append((double Parameter, Point3D Point) a, (double Parameter, Point3D Point) b, int depth)
        {
            var mid = (a.Parameter + b.Parameter) / 2d;
            var middle = (Parameter: mid, Point: curve.Evaluate(mid));
            if (charts.All(chart => WithinBudget(chart, a.Parameter, mid, b.Parameter))
                && analytic.All(surface =>
                    AnalyticNormal(surface, a.Point, out var first)
                    && AnalyticNormal(surface, middle.Point, out var center)
                    && AnalyticNormal(surface, b.Point, out var last)
                    && first.Dot(center) >= cosine && center.Dot(last) >= cosine && first.Dot(last) >= cosine))
            {
                if (refined.Count >= policy.MaxBoundarySamples) return false;
                refined.Add(b);
                return true;
            }
            if (depth >= policy.MaxRefinementDepth) return false;
            return Append(a, middle, depth + 1) && Append(middle, b, depth + 1);
        }

        static bool AnalyticNormal(SurfaceGeometry surface, Point3D point, out Vector3D normal)
        {
            if (surface.Sphere is { } sphere) return (point - sphere.Center).TryNormalize(out normal);
            var cylinder = surface.Cylinder!.Value;
            var offset = point - cylinder.Origin;
            var axis = cylinder.Axis.ToVector();
            return (offset - axis * offset.Dot(axis)).TryNormalize(out normal);
        }

        bool WithinBudget((BSplineSurfaceWithKnots Surface, CoedgePcurveBinding Binding) chart, double a, double m, double b) =>
            Normal(chart, a, out var first) && Normal(chart, m, out var middle) && Normal(chart, b, out var last)
                && first.Dot(middle) >= cosine && middle.Dot(last) >= cosine && first.Dot(last) >= cosine;

        bool Normal((BSplineSurfaceWithKnots Surface, CoedgePcurveBinding Binding) chart, double parameter, out Vector3D normal)
        {
            var t = chart.Binding.SameSense ? parameter : interval.End - (parameter - interval.Start);
            var uv = chart.Binding.Pcurve.Evaluate(t);
            return SplineJet(chart.Surface, uv.U, uv.V).TryNormal(out normal);
        }
    }

    private static bool HasAnalyticTrimNormal(SurfaceGeometry? surface) =>
        surface?.Kind is SurfaceGeometryKind.Cylinder or SurfaceGeometryKind.Sphere;

    private static bool IsSharedAnalyticSpline(BrepBody body, SharedEdgeSamplePlan plan) =>
        plan.CurveKind == CurveGeometryKind.BSpline3 && plan.Uses.Count == 2 && plan.Uses.All(use =>
            body.TryGetFaceSurfaceGeometry(use.FaceId, out var support) && HasAnalyticTrimNormal(support));

    private static SurfacePatch? TryBuildSplineTrimChart(BrepBody body, FaceId face, bool sameSense, BSplineSurfaceWithKnots spline,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices,
        ref int nextId, out string? failure)
    {
        failure = null;
        var loops = body.GetLoopIds(face);
        if (spline.UClosed || spline.VClosed || loops.Count is < 1 or > 2) { failure = $"The spline is closed or the face has {loops.Count} loops."; return null; }
        var coordinates = new Dictionary<int, (double U, double V)>();
        var boundary = new Dictionary<Point3D, (double U, double V)>();
        var positions = new Dictionary<int, Point3D>();
        var trims = new List<SurfaceMeshTrimLoop>(loops.Count);
        foreach (var loop in loops)
        {
            var uses = body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray();
            foreach (var use in uses)
            {
                var plan = plans[use.EdgeId];
                // Any edge kind (a line or arc bounding a spline face too) lifts through its pcurve at its own parameters.
                if (plan.CurveParameters is not { } parameters || !body.Bindings.TryGetPcurveBinding(use.Id, out var binding)) { failure = $"Edge {use.EdgeId.Value} has no {(plan.CurveParameters is null ? "sample parameters" : "pcurve")} on this face."; return null; }
                for (var i = 0; i < plan.Samples.Count; i++)
                {
                    var sample = plan.Samples[i];
                    var parameter = binding.SameSense ? parameters[i] : plan.Interval.End - (parameters[i] - plan.Interval.Start);
                    var uv = binding.Pcurve.Evaluate(parameter);
                    if (!double.IsFinite(uv.U) || !double.IsFinite(uv.V)
                        || uv.U < spline.DomainStartU - 1e-9 || uv.U > spline.DomainEndU + 1e-9
                        || uv.V < spline.DomainStartV - 1e-9 || uv.V > spline.DomainEndV + 1e-9) { failure = $"Edge {use.EdgeId.Value}'s pcurve leaves the surface domain at ({uv.U:G6}, {uv.V:G6})."; return null; }
                    if (coordinates.TryGetValue(sample.Id, out var previous)
                        && double.Hypot(previous.U - uv.U, previous.V - uv.V) > 1e-7) { failure = $"Edge {use.EdgeId.Value}'s pcurve disagrees with its neighbour at a shared vertex by {double.Hypot(previous.U - uv.U, previous.V - uv.V):G3}."; return null; }
                    coordinates[sample.Id] = (uv.U, uv.V);
                    boundary[sample.Position] = (uv.U, uv.V);
                    positions[sample.Id] = sample.Position;
                }
            }
            var ids = FlattenLoop(uses, plans);
            if (ids.Count < 3 || ids.Distinct().Count() != ids.Count) { failure = "A trim loop repeats a boundary sample."; return null; }
            var chart = ids.Select(id => coordinates[id]).ToArray();
            var area = SignedArea(chart);
            if (double.Abs(area) <= Epsilon) { failure = "A trim loop has no area in the surface's parameters."; return null; }
            trims.Add(new(loop, ids, chart, false, area));
        }
        var outer = trims.MaxBy(trim => double.Abs(trim.SignedArea))!;
        if ((outer.SignedArea > 0d) != sameSense || trims.Any(trim => trim != outer && (trim.SignedArea > 0d) == sameSense))
        { failure = "The trim loops wind against the face's orientation in the surface's parameters."; return null; }
        var ordered = new[] { outer }.Concat(trims.Where(trim => trim != outer).Select(trim => trim with { IsInner = true })).ToArray();
        var evaluator = new RuledSplineEvaluator(spline, boundary, SplineTrimChart);
        var support = new SurfaceMeshSupport(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: evaluator);
        if (spline.DegreeV == 1 && spline.ControlPoints[0].Count == 2 && ordered.Length == 1)
        {
            var added = new List<SurfaceMeshVertex>();
            var candidateId = nextId;
            if (TryBuildMonotoneTrimStrip(face, sameSense, support, outer, spline.Evaluate,
                    added, ref candidateId, out var strip))
            {
                foreach (var vertex in added)
                {
                    coordinates.Add(vertex.Id, (vertex.U!.Value, vertex.V!.Value));
                    positions.Add(vertex.Id, vertex.Position);
                }
                if (strip.Cells.Count > 0 && strip.Cells.All(WithinChordBudget))
                {
                    vertices.AddRange(added);
                    nextId = candidateId;
                    return strip with { ChartId = SplineTrimChart };
                }
                foreach (var vertex in added)
                {
                    positions.Remove(vertex.Id);
                    coordinates.Remove(vertex.Id);
                }
            }

            bool WithinChordBudget(SurfaceMeshCell cell)
            {
                var ids = cell.VertexIds;
                for (var i = 0; i < ids.Count; i++)
                for (var j = i + 1; j < ids.Count; j++)
                {
                    var (u0, v0) = coordinates[ids[i]];
                    var (u1, v1) = coordinates[ids[j]];
                    var a = positions[ids[i]];
                    var b = positions[ids[j]];
                    var mid = spline.Evaluate((u0 + u1) / 2d, (v0 + v1) / 2d);
                    if ((mid - (a + (b - a) / 2d)).Length > policy.TargetChordalError) return false;
                }
                return true;
            }
        }
        var normalLimit = double.Cos(policy.TargetNormalErrorRadians);
        var layout = new TrimChartLayout(1d);
        // A complete rectangular chart can have several shared B-rep edges
        // along one side when its neighbor splits at a different station.
        // Seed this chart as a rectangle instead of refining an ear fan.
        if (ordered.Length > 1 || outer.LocalCoordinates.All(uv =>
                double.Abs(uv.U - spline.DomainStartU) < 1e-9d || double.Abs(uv.U - spline.DomainEndU) < 1e-9d
                || double.Abs(uv.V - spline.DomainStartV) < 1e-9d || double.Abs(uv.V - spline.DomainEndV) < 1e-9d))
        {
            var center = evaluator.Evaluate((spline.DomainStartU + spline.DomainEndU) / 2d, (spline.DomainStartV + spline.DomainEndV) / 2d);
            var step = double.Sqrt(policy.TargetChordalError);
            layout = new(double.Max(center.Du.Length / step, 1d), double.Max(center.Dv.Length / step, 1d), SeedInterior: true);
        }
        return TryBuildConformingChart(face, sameSense, support,
            ordered, positions, layout, spline.Evaluate, ExceedsStep,
            policy, vertices, ref nextId, SplineTrimChart, out failure);

        bool ExceedsStep(Point3D a, Point3D b)
        {
            var first = evaluator.Evaluate(a.X / layout.ScaleU, a.Y / layout.ScaleV);
            var last = evaluator.Evaluate(b.X / layout.ScaleU, b.Y / layout.ScaleV);
            var mid = spline.Evaluate((a.X + b.X) / (2d * layout.ScaleU), (a.Y + b.Y) / (2d * layout.ScaleV));
            return (mid - (first.Point + (last.Point - first.Point) / 2d)).Length > policy.TargetChordalError
                   || !first.TryNormal(out var firstNormal) || !last.TryNormal(out var lastNormal) || firstNormal.Dot(lastNormal) < normalLimit;
        }
    }

    private static SurfacePatch? TryBuildSphereTrimChart(BrepBody body, FaceId face, bool sameSense, SphereSurface sphere,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, bool refineAnalyticTrims,
        List<SurfaceMeshVertex> vertices, ref int nextId,
        out string? failure)
    {
        failure = null;
        var loops = body.GetLoopIds(face);
        if (loops.Count is < 1 or > 2) return null;
        var coedges = loops.Select(loop => body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray()).ToArray();
        // Analytic latitude and meridian arcs can bound a small patch without
        // forming a full spherical cap or a pole-to-pole lune.
        var allUses = coedges.SelectMany(uses => uses).ToArray();
        if (!allUses.Any(use => plans[use.EdgeId].CurveKind == CurveGeometryKind.BSpline3)
            && !allUses.All(use => plans[use.EdgeId].CurveKind == CurveGeometryKind.Circle3)) return null;
        var sharedAnalyticTrim = refineAnalyticTrims && allUses.Any(use => IsSharedAnalyticSpline(body, plans[use.EdgeId]));
        var ids = coedges.Select(uses => FlattenLoop(uses, plans)).ToArray();
        if (ids.Any(ring => ring.Count < 3 || ring.Distinct().Count() != ring.Count)) return null;
        var positions = ChartBoundaryPositions(body, loops, plans);
        var directions = ids.Select(ring => ring.Select(id => (positions[id] - sphere.Center) / sphere.Radius).ToArray()).ToArray();
        var pole = sphere.Axis.ToVector();
        var mean = directions[0].Aggregate(Vector3D.Zero, (sum, direction) => sum + direction);
        foreach (var center in new[] { pole, -pole, mean.TryNormalize(out var average) ? average : pole })
        {
            // The antipodal stereographic pole is outside any such bounded
            // chart. At the equator this chart has no spherical UV singularity.
            if (directions.SelectMany(ring => ring).Any(direction => center.Dot(direction) < -1e-7d)) continue;
            var reference = double.Abs(center.Dot(sphere.XAxis.ToVector())) > 0.9d ? pole : sphere.XAxis.ToVector();
            if (!(reference - center * reference.Dot(center)).TryNormalize(out var x)) continue;
            var y = center.Cross(x);
            var trim = directions.Select((ring, index) =>
            {
                var uv = ring.Select(direction => (U: direction.Dot(x) / (1d + direction.Dot(center)),
                    V: direction.Dot(y) / (1d + direction.Dot(center)))).ToArray();
                return new SurfaceMeshTrimLoop(loops[index], ids[index], uv, index != 0, SignedArea(uv));
            }).ToArray();
            if (trim.Any(loop => double.Abs(loop.SignedArea) <= Epsilon
                || (loop.SignedArea > 0d) != (sameSense != loop.IsInner)))
            { failure ??= "The spherical trim does not enclose the support side of the chart."; continue; }
            // Wide spherical charts need distributed interior points to avoid refining a fan of long diagonals.
            // The coarser lattice leaves room for adaptive refinement within the chart's vertex budget.
            var wide = double.Abs(trim[0].SignedArea) > 1d;
            var seed = wide || sharedAnalyticTrim || loops.Count == 2;
            var scale = (wide ? 2d : 4d) / policy.TargetNormalErrorRadians;
            if (!seed) scale = 1d;
            var candidate = TryBuildConformingChart(face, sameSense, new(SurfaceMeshSupportKind.Sphere, Sphere: sphere),
                trim, positions, new(scale, scale, SeedInterior: seed), Evaluate, ExceedsStep,
                policy, vertices, ref nextId, SphereTrimChart, out var chartFailure);
            if (candidate is not null) return candidate;
            failure = chartFailure ?? "The spherical trim could not be lifted in a shared chart.";

            Point3D Evaluate(double u, double v)
            {
                var square = u * u + v * v;
                var unit = (x * (2d * u) + y * (2d * v) + center * (1d - square)) / (1d + square);
                return sphere.Center + unit * sphere.Radius;
            }

            bool ExceedsStep(Point3D a, Point3D b)
            {
                var p = Evaluate(a.X / scale, a.Y / scale);
                var q = Evaluate(b.X / scale, b.Y / scale);
                var midpoint = Evaluate((a.X + b.X) / (2d * scale), (a.Y + b.Y) / (2d * scale));
                return (midpoint - (p + (q - p) * 0.5d)).Length > policy.TargetChordalError
                    || ((p - sphere.Center) / sphere.Radius).Dot((q - sphere.Center) / sphere.Radius) < double.Cos(policy.TargetNormalErrorRadians);
            }
        }
        failure ??= "The trim does not fit a single regular spherical chart.";
        return null;
    }

    private static SurfacePatch? TryBuildCylinderTrimChart(BrepBody body, FaceId face, bool sameSense, CylinderSurface cylinder,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId,
        out string? failure)
    {
        failure = null;
        var loops = body.GetLoopIds(face);
        if (loops.Count == 0) return null;
        var positions = ChartBoundaryPositions(body, loops, plans);
        var trims = new List<SurfaceMeshTrimLoop>(loops.Count);
        var rings = loops.Select(loop => (Loop: loop, Ids: FlattenLoop(body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray(), plans).ToList())).ToList();
        if (rings.Count > 2) JoinRims(rings, id => TryProjectPointToCylinderUv(cylinder, positions[id])?.U ?? double.NaN);
        foreach (var (loop, ids) in rings)
        {
            if (ids.Count < 3) return null;
            // A face that goes all the way round has its seam twice in its loop. Unrolled, these are two sides of the
            // chart, so the second pass gets names of its own until the triangles are made.
            var seen = new HashSet<int>(); var round = false;
            for (var i = 0; i < ids.Count; i++)
            {
                if (seen.Add(ids[i])) continue;
                var twin = -2 - ids[i]; if (!seen.Add(twin)) return null;
                positions.TryAdd(twin, positions[ids[i]]); ids[i] = twin; round = true;
            }
            var projected = ids.Select(id => TryProjectPointToCylinderUv(cylinder, positions[id])).ToArray();
            if (projected.Any(uv => uv is null)) return null;
            var chart = UnwrapPeriodicU(projected.Select(uv => uv!.Value).ToArray());
            if (double.Abs(chart[0].U - chart[^1].U) >= double.Pi
                || !round && chart.Max(uv => uv.U) - chart.Min(uv => uv.U) >= double.Tau - Epsilon) return null;
            trims.Add(new(loop, ids, chart, false, SignedArea(chart)));
        }
        var outer = trims.MaxBy(trim => double.Abs(trim.SignedArea))!;
        var whole = outer.VertexIds.Any(id => id < -1);
        var centre = whole ? (outer.LocalCoordinates.Min(p => p.U) + outer.LocalCoordinates.Max(p => p.U)) / 2d : outer.LocalCoordinates.Average(p => p.U);
        var holes = trims.Where(trim => trim != outer).Select(trim =>
        {
            var shift = double.Tau * double.Round((centre - trim.LocalCoordinates.Average(p => p.U)) / double.Tau);
            return trim with { IsInner = true, LocalCoordinates = trim.LocalCoordinates.Select(p => (p.U + shift, p.V)).ToArray() };
        }).ToArray();
        var ordered = new[] { outer }.Concat(holes).ToArray();
        var step = double.Tau / ResolveCircleSegments(cylinder.Radius, double.Tau, policy);
        var height = outer.LocalCoordinates.Max(uv => uv.V) - outer.LocalCoordinates.Min(uv => uv.V);
        if (height <= 0d) return null;
        // Only the angular direction curves. Use a few rows along the straight
        // generators so the seed follows the contour without overfilling them.
        var support = new SurfaceMeshSupport(SurfaceMeshSupportKind.Cylinder, Cylinder: cylinder);
        var patch = TryBuildConformingChart(face, sameSense, support, ordered,
            positions, new(1d / step, 4d / height, SeedInterior: true), cylinder.Evaluate,
            (a, b) => double.Abs(a.X - b.X) > 1d, policy, vertices, ref nextId, CylinderTrimChart, out failure)
            ?? TryBuildConformingChart(face, sameSense, support, ordered, positions, new(cylinder.Radius), cylinder.Evaluate,
                (a, b) => double.Abs(a.X - b.X) > step * cylinder.Radius, policy, vertices, ref nextId, CylinderTrimChart, out failure);
        if (patch is null || !whole) return patch;
        // The two sides of the seam are one again.
        int Real(int id) => id < -1 ? -2 - id : id;
        return patch with { HasPeriodicUSeam = true, TrimLoopData = ordered.Select(trim => trim with { VertexIds = trim.VertexIds.Select(Real).ToArray() }).ToArray(), Cells = patch.Cells.Select(cell => cell is TriangleCell t && t.VertexIds.Any(id => id < -1)
            ? new TriangleCell(t.VertexIds.Select(Real).ToArray()) : cell).ToArray() };
    }

    /// <summary>
    /// A round face with openings may have its two rims as loops of their own, without a seam. They become one loop, along a line from
    /// a sample of one rim to one of the other, where it is farthest from every opening.
    /// </summary>
    private static void JoinRims(List<(LoopId Loop, List<int> Ids)> rings, Func<int, double> angle)
    {
        double Turn(List<int> ids) => ids.Select((id, i) => double.Ieee754Remainder(angle(ids[(i + 1) % ids.Count]) - angle(id), double.Tau)).Sum();
        var rims = rings.Where(ring => double.Abs(double.Abs(Turn(ring.Ids)) - double.Tau) < 1e-6d).ToArray();
        if (rims.Length != 2 || Turn(rims[0].Ids) > 0d == Turn(rims[1].Ids) > 0d) return;
        static double Apart(double a, double b) => double.Abs(double.Ieee754Remainder(a - b, double.Tau));
        var openings = rings.Except(rims).SelectMany(ring => ring.Ids).Select(angle).ToArray();
        var from = rims[0].Ids.MaxBy(id => openings.Min(opening => Apart(opening, angle(id))));
        var to = rims[1].Ids.MinBy(id => Apart(angle(id), angle(from)));
        static IEnumerable<int> Round(List<int> ids, int start) { var at = ids.IndexOf(start); return ids.Skip(at).Concat(ids.Take(at)).Append(start); }
        var joined = Round(rims[0].Ids, from).Concat(Round(rims[1].Ids, to)).ToList();
        rings.RemoveAll(ring => rims.Contains(ring)); rings.Insert(0, (rims[0].Loop, joined));
    }

    private static SurfacePatch? TryBuildConeTrimChart(BrepBody body, FaceId face, bool sameSense, ConeSurface cone,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices,
        ref int nextId)
    {
        if (body.GetLoopIds(face) is not [var loop]) return null;
        var uses = body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray();
        var ids = FlattenLoop(uses, plans);
        if (ids.Count < 3 || ids.Distinct().Count() != ids.Count) return null;
        var positions = ChartBoundaryPositions(body, [loop], plans);
        var bound = new Dictionary<int, (double U, double V)>();
        foreach (var use in uses)
        {
            var plan = plans[use.EdgeId];
            if (!body.Bindings.TryGetPcurveBinding(use.Id, out var binding) || plan.CurveParameters is not { } parameters)
                continue;
            for (var i = 0; i < plan.Samples.Count; i++)
            {
                var parameter = binding.SameSense ? parameters[i] : plan.Interval.End - (parameters[i] - plan.Interval.Start);
                var uv = binding.Pcurve.Evaluate(parameter);
                bound.TryAdd(plan.Samples[i].Id, (NormalizeAngle(uv.U), uv.V));
            }
        }
        var projected = ids.Select(id => bound.TryGetValue(id, out var uv)
            ? uv : TryProjectPointToConeUv(cone, positions[id])).ToArray();
        if (projected.Any(uv => uv is null)) return null;
        var chart = UnwrapPeriodicU(projected.Select(uv => uv!.Value).ToArray());
        if (chart.Where((uv, index) => (cone.Evaluate(uv.U, uv.V) - positions[ids[index]]).Length
                > policy.TargetChordalError).Any()) return null;
        var axialMin = chart.Min(uv => uv.V);
        var axialMax = chart.Max(uv => uv.V);
        var area = SignedArea(chart);
        if (axialMin <= Epsilon || axialMax - axialMin <= Epsilon || double.Abs(area) <= Epsilon
            || double.Abs(chart[0].U - chart[^1].U) >= double.Pi
            || chart.Max(uv => uv.U) - chart.Min(uv => uv.U) >= double.Tau - Epsilon) return null;

        var radius = axialMax * double.Tan(cone.SemiAngleRadians);
        var step = double.Tau / ResolveCircleSegments(radius, double.Tau, policy);
        var axialScale = 4d / (axialMax - axialMin);
        var trim = new SurfaceMeshTrimLoop(loop, ids, chart, false, area);
        var support = new SurfaceMeshSupport(SurfaceMeshSupportKind.Cone, Cone: cone);
        if (TryBuildMonotoneTrimStrip(face, sameSense, support, trim, cone.Evaluate,
                vertices, ref nextId, out var strip)) return strip;
        // Refine diagonals in the cone's chart. The physical endpoints may lie
        // on different generators as well as different radii.
        return TryBuildConformingChart(face, sameSense, support, [trim], positions,
            new(1d / step, axialScale), cone.Evaluate, ExceedsStep,
            policy, vertices, ref nextId, ConeTrimChart, out _);

        bool ExceedsStep(Point3D a, Point3D b)
        {
            if (double.Abs(a.X - b.X) > 1d) return true;
            var start = cone.Evaluate(a.X * step, a.Y / axialScale);
            var end = cone.Evaluate(b.X * step, b.Y / axialScale);
            var middle = cone.Evaluate((a.X + b.X) * step / 2d, (a.Y + b.Y) / (2d * axialScale));
            return (middle - (start + (end - start) / 2d)).Length > policy.TargetChordalError;
        }
    }

    private static SurfacePatch? TryBuildTorusTrimChart(BrepBody body, FaceId face, bool sameSense, TorusSurface torus,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId,
        out string? failure)
    {
        failure = null;
        if (body.GetLoopIds(face) is not [var loop] || torus.MajorRadius <= torus.MinorRadius) return null;
        var ids = FlattenLoop(body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray(), plans);
        if (ids.Count < 3 || ids.Distinct().Count() != ids.Count) return null;
        var positions = ChartBoundaryPositions(body, [loop], plans);
        var projected = ids.Select(id => TryProjectPointToTorusUv(torus, positions[id])).ToArray();
        if (projected.Any(point => point is null)) return null;
        var u = UnwrapPeriodicU(projected.Select(point => point!.Value).ToArray());
        var chart = UnwrapPeriodicU(u.Select(point => (point.V, point.U)).ToArray()).Select(point => (U: point.V, V: point.U)).ToArray();
        if (double.Abs(chart[0].U - chart[^1].U) >= double.Pi || double.Abs(chart[0].V - chart[^1].V) >= double.Pi
            || chart.Max(point => point.U) - chart.Min(point => point.U) >= double.Tau - Epsilon
            || chart.Max(point => point.V) - chart.Min(point => point.V) >= double.Tau - Epsilon) return null;
        var area = SignedArea(chart);
        if (double.Abs(area) <= Epsilon || (area > 0d) != sameSense) return null;

        var scale = torus.MajorRadius + torus.MinorRadius;
        var stepU = double.Tau / ResolveCircleSegments(scale, double.Tau, policy);
        var stepV = double.Tau / ResolveCircleSegments(torus.MinorRadius, double.Tau, policy);
        var normalLimit = double.Cos(policy.TargetNormalErrorRadians);
        // Measure distance in tolerated angular steps on each axis, so the
        // major and minor directions contribute at comparable resolution.
        var support = new SurfaceMeshSupport(SurfaceMeshSupportKind.Torus, Torus: torus);
        SurfaceMeshTrimLoop[] trim = [new(loop, ids, chart, false, area)];
        return TryBuildConformingChart(face, sameSense, support, trim, positions, new(1d / stepU, 1d / stepV, SeedInterior: true),
            torus.Evaluate, (a, b) => double.Abs(a.X - b.X) > 1d || double.Abs(a.Y - b.Y) > 1d
                || ExceedsSurfaceError(a.X * stepU, a.Y * stepV, b.X * stepU, b.Y * stepV),
            policy, vertices, ref nextId, TorusTrimChart, out failure)
            ?? TryBuildConformingChart(face, sameSense, support, trim, positions, new(scale), torus.Evaluate,
                (a, b) => double.Abs(a.X / scale - b.X / scale) > stepU || double.Abs(a.Y - b.Y) > stepV
                    || ExceedsSurfaceError(a.X / scale, a.Y, b.X / scale, b.Y),
                policy, vertices, ref nextId, TorusTrimChart, out failure);

        bool ExceedsSurfaceError(double u0, double v0, double u1, double v1)
        {
            if (torus.Normal(u0, v0).ToVector().Dot(torus.Normal(u1, v1).ToVector()) < normalLimit) return true;
            var p = torus.Evaluate(u0, v0);
            var q = torus.Evaluate(u1, v1);
            var middle = torus.Evaluate((u0 + u1) / 2d, (v0 + v1) / 2d);
            return (middle - (p + (q - p) / 2d)).Length > policy.TargetChordalError;
        }
    }

    private static Dictionary<int, Point3D> ChartBoundaryPositions(BrepBody body, IReadOnlyList<LoopId> loops,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans)
    {
        var positions = new Dictionary<int, Point3D>();
        foreach (var loop in loops)
        foreach (var id in body.GetCoedgeIds(loop))
        foreach (var sample in plans[body.Topology.GetCoedge(id).EdgeId].Samples)
            positions.TryAdd(sample.Id, sample.Position);
        return positions;
    }

    private static SurfacePatch? TryBuildConformingChart(FaceId face, bool sameSense, SurfaceMeshSupport support,
        IReadOnlyList<SurfaceMeshTrimLoop> ordered, IReadOnlyDictionary<int, Point3D> positions, TrimChartLayout layout,
        Func<double, double, Point3D> evaluate,
        Func<Point3D, Point3D, bool> exceedsStep, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices,
        ref int nextId, string chartId, out string? failure)
    {
        failure = null;
        var outer = ordered[0];
        var flatById = new Dictionary<int, Point3D>();
        foreach (var trim in ordered)
        for (var i = 0; i < trim.VertexIds.Count; i++)
        {
            var uv = trim.LocalCoordinates[i];
            var id = trim.VertexIds[i];
            if ((evaluate(uv.U, uv.V) - positions[id]).Length > policy.TargetChordalError
                || !flatById.TryAdd(id, new(uv.U * layout.ScaleU, uv.V * layout.ScaleV, 0d))) return null;
        }
        var idByFlat = new Dictionary<Point3D, int>();
        IReadOnlyList<Point3D> points = []; IReadOnlyList<int> indices = []; PlanarPolygonTriangulationFailure? triangulationFailure = null;
        // Generators and rims are straight in a chart, and with openings between them many corners lie on one line, on which
        // no ear can be cut. A chart bent by next to nothing has the same triangles and no such lines.
        var spread = double.Max(flatById.Values.Max(p => p.X) - flatById.Values.Min(p => p.X), flatById.Values.Max(p => p.Y) - flatById.Values.Min(p => p.Y));
        foreach (var bend in new[] { 0d, 1e-5d, -1e-5d })
        {
            Point3D Bent(Point3D p) => bend == 0d ? p : new(p.X + bend / spread * p.Y * p.Y, p.Y + bend * 0.7d / spread * p.X * p.X, 0d);
            idByFlat.Clear();
            foreach (var (id, point) in flatById)
                if (!idByFlat.TryAdd(Bent(point), id)) return null;
            IReadOnlyList<Point3D> Flatten(SurfaceMeshTrimLoop trim) => trim.VertexIds.Select(id => Bent(flatById[id])).ToArray();
            if (PlanarPolygonTriangulator.TryTriangulateWithHoles(Flatten(outer), ordered.Skip(1).Select(Flatten).ToArray(), new(0d, 0d, 1d),
                out points, out indices, out triangulationFailure) && points.All(idByFlat.ContainsKey)) break;
            indices = [];
        }
        if (indices.Count == 0) { failure = $"Chart triangulation failed ({triangulationFailure})."; return null; }
        var seed = new List<SurfaceMeshCell>();
        for (var i = 0; i < indices.Count; i += 3)
            seed.Add(new TriangleCell([idByFlat[points[indices[i]]], idByFlat[points[indices[i + 1]]], idByFlat[points[indices[i + 2]]]]));
        var cells = PreserveBoundaryVerticesInParameterSpace(seed, ordered);
        // Keep every shared edge sample. Mark interior diagonals once per
        // round, then split both uses of each marked edge.
        var boundary = new HashSet<(int, int)>();
        foreach (var trim in ordered)
        for (var i = 0; i < trim.VertexIds.Count; i++)
            boundary.Add(Key(trim.VertexIds[i], trim.VertexIds[(i + 1) % trim.VertexIds.Count]));
        var triangles = cells.Select(cell => (A: cell.VertexIds[0], B: cell.VertexIds[1], C: cell.VertexIds[2])).ToList();
        TurnFoldedTriangles(triangles, flatById);
        var triangulatedEdges = triangles.SelectMany(t => new[] { Key(t.A, t.B), Key(t.B, t.C), Key(t.C, t.A) }).ToHashSet();
        if (!boundary.IsSubsetOf(triangulatedEdges)) { failure = "Chart triangulation lost a shared boundary sample."; return null; }
        var boundaryVertices = flatById.Keys.ToHashSet();
        var added = new List<SurfaceMeshVertex>();
        var firstNewId = nextId;
        if (layout.SeedInterior)
        {
            // A coarse staggered lattice breaks up ear-clipping fans before
            // adaptive refinement. Boundary points keep their IDs and positions.
            var ids = flatById.Keys.ToList();
            var byIndex = ids.Select((id, index) => (id, index)).ToDictionary(pair => pair.id, pair => pair.index);
            var fill = PlanarMeshQuality.TryFillChartInterior(ids.Select(id => flatById[id]).ToArray(),
                triangles.SelectMany(t => new[] { byIndex[t.A], byIndex[t.B], byIndex[t.C] }).ToArray(), 2d);
            if (fill is not null)
            {
                for (var i = ids.Count; i < fill.Points.Count; i++)
                    ids.Add(AddInterior(fill.Points[i]));
                triangles.Clear();
                for (var i = 0; i < fill.Indices.Count; i += 3)
                    triangles.Add((ids[fill.Indices[i]], ids[fill.Indices[i + 1]], ids[fill.Indices[i + 2]]));
            }
        }
        for (var level = 0; ; level++)
        {
            var split = new Dictionary<(int, int), int>();
            foreach (var (a, b, c) in triangles)
            {
                Mark(a, b);
                Mark(b, c);
                Mark(c, a);
            }
            if (split.Count == 0) break;
            var nextCount = triangles.Count + 2 * split.Count;
            if (nextCount > TrimChartTriangleLimit)
            {
                failure = $"Chart refinement would need {nextCount} triangles at level {level + 1}, above the {TrimChartTriangleLimit} triangle limit.";
                return null;
            }
            if (level >= policy.MaxRefinementDepth)
            {
                // Splitting cannot shorten an edge at the rim below half the rim's own spacing, which the chart may not change.
                foreach (var (a, b) in split.Keys)
                {
                    if (boundaryVertices.Contains(a)) policy.Rims?.Stalled.Add(a);
                    if (boundaryVertices.Contains(b)) policy.Rims?.Stalled.Add(b);
                }
                failure = $"Chart did not meet chordal and angular tolerances after {level} refinement levels.";
                return null;
            }
            var refined = new List<(int, int, int)>(nextCount);
            foreach (var (a, b, c) in triangles) SplitTriangle(a, b, c);
            triangles = refined;

            void Mark(int a, int b)
            {
                var key = Key(a, b);
                var pa = flatById[a];
                var pb = flatById[b];
                if (boundary.Contains(key) || split.ContainsKey(key)) return;
                // A diagonal joining shared samples must have a face-owned
                // vertex. Otherwise both supports can emit the same chord.
                if (!exceedsStep(pa, pb)
                    && !(boundaryVertices.Contains(a) && boundaryVertices.Contains(b))) return;
                var mid = new Point3D((pa.X + pb.X) / 2d, (pa.Y + pb.Y) / 2d, 0d);
                split.Add(key, AddInterior(mid));
            }

            void SplitTriangle(int a, int b, int c)
            {
                var ab = split.GetValueOrDefault(Key(a, b), -1);
                var bc = split.GetValueOrDefault(Key(b, c), -1);
                var ca = split.GetValueOrDefault(Key(c, a), -1);
                if (ab >= 0 && bc >= 0 && ca >= 0)
                    refined.AddRange([(a, ab, ca), (ab, b, bc), (ca, bc, c), (ab, bc, ca)]);
                else if (ab >= 0 && bc >= 0) AddTwo(a, b, c, ab, bc);
                else if (bc >= 0 && ca >= 0) AddTwo(b, c, a, bc, ca);
                else if (ca >= 0 && ab >= 0) AddTwo(c, a, b, ca, ab);
                else if (ab >= 0) AddOne(a, b, c, ab);
                else if (bc >= 0) AddOne(b, c, a, bc);
                else if (ca >= 0) AddOne(c, a, b, ca);
                else refined.Add((a, b, c));
            }
            void AddOne(int a, int b, int c, int m) => refined.AddRange([(a, m, c), (m, b, c)]);
            void AddTwo(int a, int b, int c, int ab, int bc)
            {
                if ((flatById[ab] - flatById[c]).LengthSquared <= (flatById[a] - flatById[bc]).LengthSquared)
                    refined.AddRange([(a, ab, c), (ab, bc, c), (ab, b, bc)]);
                else
                    refined.AddRange([(a, ab, bc), (a, bc, c), (ab, b, bc)]);
            }
        }
        vertices.AddRange(added);
        nextId += added.Count;
        var oriented = triangles.Select(t => (SurfaceMeshCell)new TriangleCell(Orient([t.A, t.B, t.C], sameSense))).ToArray();
        return new(face, support, ordered.Select(trim => trim.LoopId).ToArray(), oriented, sameSense,
            TrimLoopData: ordered, ChartId: chartId);

        int AddInterior(Point3D point)
        {
            var id = firstNewId + added.Count;
            flatById.Add(id, point);
            var u = point.X / layout.ScaleU;
            var v = point.Y / layout.ScaleV;
            added.Add(new(id, evaluate(u, v), u, v));
            return id;
        }

        static (int, int) Key(int a, int b) => a < b ? (a, b) : (b, a);
    }

    /// <summary>
    /// Where corners of several trims lie nearly on one line, clipping ears can leave a triangle flat or folded over its neighbour.
    /// Its long side goes instead, and the triangle beyond that side is joined to the corner between.
    /// </summary>
    private static void TurnFoldedTriangles(List<(int A, int B, int C)> triangles, IReadOnlyDictionary<int, Point3D> flat)
    {
        for (var tries = triangles.Count; tries > 0; tries--)
        {
            var at = triangles.FindIndex(t => IsFolded(t.A, t.B, t.C)); if (at < 0) return;
            var (a, b, c) = triangles[at];
            // Turn it so that c lies between a and b.
            for (var i = 0; i < 2 && (flat[a] - flat[b]).Length < double.Max((flat[b] - flat[c]).Length, (flat[c] - flat[a]).Length); i++) (a, b, c) = (b, c, a);
            var beyond = triangles.FindIndex(t => (t.A, t.B) == (b, a) || (t.B, t.C) == (b, a) || (t.C, t.A) == (b, a)); if (beyond < 0) return;
            var other = triangles[beyond]; var d = other.A != a && other.A != b ? other.A : other.B != a && other.B != b ? other.B : other.C;
            triangles[at] = (a, d, c); triangles[beyond] = (d, b, c);
        }

        bool IsFolded(int a, int b, int c)
        {
            Vector3D u = flat[b] - flat[a], v = flat[c] - flat[a], w = flat[c] - flat[b];
            return u.X * v.Y - u.Y * v.X <= 1e-9 * double.Max(u.LengthSquared, double.Max(v.LengthSquared, w.LengthSquared));
        }
    }
}
