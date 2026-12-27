using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Tessellation;

public static partial class SurfaceMeshIrTessellator
{
    private const string CircularWallChart = "CircularWall";
    private const string ParaboloidChart = "Paraboloid";
    private const string SphericalLuneChart = "SphericalLune";
    private const string SphericalCapChart = "SphericalCap";
    private const string SphericalBandChart = "SphericalBand";
    private const string ConicalCapChart = "ConicalCap";
    private const string ToroidalHalfTurnChart = "ToroidalHalfTurn";
    private const string RevolvedSplineChart = "RevolvedSpline";

    private static SurfacePatch? TryBuildRevolvedCubicTip(BrepBody body, FaceId face, bool sameSense,
        SurfaceOfRevolutionSurface surface, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (surface.Directrix.BSpline3 is not { Degree: 3, ClosedCurve: false } cubic
            || cubic.KnotMultiplicities[0] != 4 || cubic.KnotMultiplicities[^1] != 4
            || cubic.KnotMultiplicities.Skip(1).SkipLast(1).Any(m => m > 3)
            || body.GetLoopIds(face) is not [var loop]
            || (surface.DirectrixTrim is { } trim && (trim.Start != cubic.DomainStart || trim.End != cubic.DomainEnd))) return null;
        var axis = surface.AxisDirection.ToVector();
        var pole = cubic.ControlPoints[0];
        var along = (cubic.ControlPoints[^1] - pole).Dot(axis);
        var radialVector = cubic.ControlPoints[1] - pole;
        if ((pole - surface.AxisOrigin).Cross(axis).Length > Epsilon || double.Abs(along) <= Epsilon
            || double.Abs(radialVector.Dot(axis)) > Epsilon || !radialVector.TryNormalize(out var radial)) return null;
        var meridianNormal = axis.Cross(radial);
        var previous = 0d;
        foreach (var control in cubic.ControlPoints.Skip(1))
        {
            var offset = control - pole;
            var fraction = offset.Dot(axis) / along;
            if (double.Abs(offset.Dot(meridianNormal)) > Epsilon || offset.Dot(radial) <= Epsilon
                || fraction < previous - Epsilon || fraction > 1d + Epsilon) return null;
            previous = fraction;
        }

        var evaluator = new RevolvedCubicTipEvaluator(surface, cubic, radial, pole, along);
        return BuildRevolvedTipPatch(face, sameSense,
            new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: evaluator), loop,
            body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray(), plans, CurveGeometryKind.BSpline3,
            pole, cubic.DomainStart, Project, (u, v) => evaluator.Evaluate(u, v).Point, vertices, ref nextId);

        (double U, double V)? Project(Point3D point) =>
            evaluator.TryProject(point, out var u, out var v) ? (u, v) : null;
    }

    private sealed record RevolvedCubicTipEvaluator(SurfaceOfRevolutionSurface Surface, BSpline3Curve Meridian,
        Vector3D Radial, Point3D Pole, double Rise) : ISurfaceMeshBoundedPatch
    {
        public string StableId => "RevolvedCubicTip";
        public double MinimumU => 0d;
        public double MaximumU => double.Tau;
        public double MinimumV => Meridian.DomainStart;
        public double MaximumV => Meridian.DomainEnd;

        public SurfaceMeshParametricJet Evaluate(double u, double v)
        {
            var axis = Surface.AxisDirection.ToVector();
            var offset = Surface.Rotate(Meridian.Evaluate(v) - Surface.AxisOrigin, u);
            var tangent = v == MinimumV ? Surface.Rotate(Radial, u) : offset;
            return new(Surface.AxisOrigin + offset, axis.Cross(tangent), Surface.Rotate(Meridian.EvaluateTangent(v), u));
        }

        public bool TryProject(Point3D point, out double u, out double v)
        {
            var axis = Surface.AxisDirection.ToVector();
            var delta = point - Pole;
            var axial = delta.Dot(axis);
            var lateral = delta - axis * axial;
            u = NormalizeAngle(double.Atan2(lateral.Dot(axis.Cross(Radial)), lateral.Dot(Radial)));
            var low = MinimumV;
            var high = MaximumV;
            if (lateral.Length > Epsilon && axial / Rise is > 0d and < 1d)
                for (var i = 0; i < 52; i++)
                {
                    var mid = (low + high) / 2d;
                    if ((Meridian.Evaluate(mid) - Pole).Dot(axis) / Rise < axial / Rise) low = mid;
                    else high = mid;
                }
            else if (lateral.Length <= Epsilon) high = low;
            else low = high;
            v = (low + high) / 2d;
            return (Evaluate(u, v).Point - point).Length <= 1e-8d * double.Max(1d, delta.Length);
        }
    }

    private static SurfacePatch? TryBuildHyperboloidTip(BrepBody body, FaceId face, bool sameSense,
        SurfaceOfRevolutionSurface surface, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (surface.Directrix.Hyperbola3 is not { } meridian || surface.DirectrixTrim is not { Start: 0d } domain
            || body.GetLoopIds(face) is not [var loop]) return null;
        var axis = surface.AxisDirection.ToVector();
        if (axis.Dot(meridian.AxisU.ToVector()) * meridian.BranchSign < 1d - 1e-12d
            || double.Abs(axis.Dot(meridian.AxisV.ToVector())) > 1e-12d
            || (meridian.Center - surface.AxisOrigin).Cross(axis).Length > Epsilon) return null;
        var evaluator = new HyperboloidTipEvaluator(surface, meridian, domain.End);
        return BuildRevolvedTipPatch(face, sameSense,
            new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: evaluator), loop,
            body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray(), plans, CurveGeometryKind.Hyperbola3,
            meridian.Evaluate(0d), 0d, Project, (u, v) => evaluator.Evaluate(u, v).Point, vertices, ref nextId);

        (double U, double V)? Project(Point3D point) =>
            evaluator.TryProject(point, out var u, out var v) ? (u, v) : null;
    }

    private sealed record HyperboloidTipEvaluator(SurfaceOfRevolutionSurface Surface, Hyperbola3Curve Meridian,
        double MaximumV) : ISurfaceMeshBoundedPatch
    {
        public string StableId => "HyperboloidTip";
        public double MinimumU => 0d;
        public double MaximumU => double.Tau;
        public double MinimumV => 0d;

        public SurfaceMeshParametricJet Evaluate(double u, double v)
        {
            var axis = Surface.AxisDirection.ToVector();
            var offset = Surface.Rotate(Meridian.Evaluate(v) - Surface.AxisOrigin, u);
            var tangent = v == 0d ? Surface.Rotate(Meridian.AxisV.ToVector(), u) : offset;
            return new(Surface.AxisOrigin + offset, axis.Cross(tangent), Surface.Rotate(Meridian.FirstDerivative(v), u));
        }

        public bool TryProject(Point3D point, out double u, out double v)
        {
            var axis = Surface.AxisDirection.ToVector();
            var radial = Meridian.AxisV.ToVector();
            var offset = point - Surface.AxisOrigin;
            var r = offset - axis * offset.Dot(axis);
            u = NormalizeAngle(double.Atan2(r.Dot(axis.Cross(radial)), r.Dot(radial)));
            v = double.Min(MaximumV, double.Asinh(r.Length / Meridian.SemiAxisB));
            return (Evaluate(u, v).Point - point).Length <= 1e-8d * double.Max(1d, offset.Length);
        }
    }

    private static SurfacePatch? TryBuildRevolvedCurveWall(BrepBody body, FaceId face, bool sameSense,
        SurfaceOfRevolutionSurface surface, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        RevolvedMeridian meridian;
        if (surface.Directrix.BSpline3 is { ClosedCurve: false } spline)
            meridian = new(spline.DomainStart, spline.DomainEnd, spline.Evaluate, spline.EvaluateTangent);
        else if (surface.Directrix.Ellipse3 is { } ellipse && surface.DirectrixTrim is { } trim)
            meridian = new(trim.Start, trim.End, ellipse.Evaluate, angle =>
                ellipse.YAxis.ToVector() * (ellipse.MinorRadius * double.Cos(angle))
                - ellipse.XAxis.ToVector() * (ellipse.MajorRadius * double.Sin(angle)));
        else return null;
        var axis = surface.AxisDirection.ToVector();
        var origin = surface.AxisOrigin;
        var reference = meridian.Evaluate(meridian.DomainStart) - origin;
        reference -= axis * reference.Dot(axis);
        if (!reference.TryNormalizeNonzero(out var radial)) return null;
        var cross = axis.Cross(radial);
        for (var offset = 0; offset < 4; offset++)
        {
            if (!TryGetFourSidedBoundary(body, face, plans, out var boundary, offset, allowClosed: true)
                || boundary.TopKind != CurveGeometryKind.Circle3 || boundary.BottomKind != CurveGeometryKind.Circle3
                || !boundary.TopPlan.IsClosed || !boundary.BottomPlan.IsClosed
                || boundary.LeftPlan.EdgeId != boundary.RightPlan.EdgeId
                || boundary.LeftPlan.CurveKind != surface.Directrix.Kind) continue;
            var seam = surface.Directrix.Ellipse3 is not null
                ? MatchEllipseSeam(boundary.LeftPlan, meridian)
                : MatchSplineBoundary(boundary.LeftPlan, meridian.DomainStart, meridian.DomainEnd, meridian.Evaluate);
            if (seam is null) continue;
            var top = boundary.Top[0].Id == seam[0].Id ? boundary.Top : boundary.Bottom;
            var bottom = ReferenceEquals(top, boundary.Top) ? boundary.Bottom : boundary.Top;
            if (top[0].Id != seam[0].Id || bottom[0].Id != seam[^1].Id) continue;
            var angles = top.Select(sample =>
            {
                var d = sample.Position - origin;
                return double.Atan2(d.Dot(cross), d.Dot(radial));
            }).ToArray();
            if (top.Where((sample, col) => (World(meridian.DomainStart, angles[col]) - sample.Position).Length > 1e-7d
                    || (World(meridian.DomainEnd, angles[col]) - bottom[col].Position).Length > 1e-7d).Any()) continue;
            var chart = new Dictionary<Point3D, (double U, double V)>();
            var grid = new int[seam.Length, angles.Length];
            for (var row = 0; row < seam.Length; row++)
            for (var col = 0; col < angles.Length; col++)
            {
                var u = angles[col];
                var v = seam[row].U;
                var vertex = row == 0 ? top[col] : row == seam.Length - 1 ? bottom[col]
                    : col == 0 || col == angles.Length - 1 ? new SurfaceMeshVertex(seam[row].Id, seam[row].Position)
                    : new SurfaceMeshVertex(nextId++, World(v, u), u, v);
                if (vertex.U is not null) vertices.Add(vertex);
                grid[row, col] = vertex.Id;
                chart.TryAdd(vertex.Position, (u, v));
            }
            var aligned = angles[1] > 0d;
            var evaluator = new RevolvedCurveEvaluator(surface, meridian, chart);
            return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: evaluator),
                body.GetLoopIds(face), BuildOrientedGrid(grid, aligned == sameSense), sameSense,
                HasPeriodicUSeam: true, ChartId: RevolvedSplineChart);
        }
        return null;

        Point3D World(double u, double v) => origin + surface.Rotate(meridian.Evaluate(u) - origin, v);
    }

    // The STEP edge can use a different conic frame or period from the surface.
    // Ellipse edges are sampled uniformly in angle. Match every shared point
    // against the trimmed directrix before using those same rows in the wall.
    private static RuledRailVertex[]? MatchEllipseSeam(SharedEdgeSamplePlan edge, RevolvedMeridian curve)
    {
        if (edge.IsClosed || edge.Samples.Count < 2) return null;
        var rail = new RuledRailVertex[edge.Samples.Count];
        var reversed = (curve.Evaluate(curve.DomainStart) - edge.Samples[0].Position).Length > 1e-7;
        for (var i = 0; i < rail.Length; i++)
        {
            var sample = edge.Samples[reversed ? rail.Length - 1 - i : i];
            var angle = curve.DomainStart + (curve.DomainEnd - curve.DomainStart) * i / (rail.Length - 1);
            if ((curve.Evaluate(angle) - sample.Position).Length > 1e-7) return null;
            rail[i] = new(sample.Id, angle, sample.Position);
        }
        return rail;
    }

    private sealed record RevolvedMeridian(double DomainStart, double DomainEnd,
        Func<double, Point3D> Evaluate, Func<double, Vector3D> EvaluateTangent);

    private sealed record RevolvedCurveEvaluator(SurfaceOfRevolutionSurface Surface, RevolvedMeridian Meridian,
        IReadOnlyDictionary<Point3D, (double U, double V)> Chart) : ISurfaceMeshBoundedPatch
    {
        public string StableId => RevolvedSplineChart;
        public double MinimumU => -double.Pi;
        public double MaximumU => double.Pi;
        public double MinimumV => Meridian.DomainStart;
        public double MaximumV => Meridian.DomainEnd;
        public SurfaceMeshParametricJet Evaluate(double u, double v)
        {
            var offset = Surface.Rotate(Meridian.Evaluate(v) - Surface.AxisOrigin, u);
            return new(Surface.AxisOrigin + offset, Surface.AxisDirection.ToVector().Cross(offset),
                Surface.Rotate(Meridian.EvaluateTangent(v), u));
        }
        public bool TryProject(Point3D point, out double u, out double v)
        {
            var found = Chart.TryGetValue(point, out var uv);
            (u, v) = uv;
            return found;
        }
    }

    private static SurfacePatch? TryBuildEllipticalWall(BrepBody body, FaceId face, bool sameSense,
        Ellipse3Curve ellipse, Vector3D advance, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (double.Abs(advance.Dot(ellipse.Normal.ToVector())) <= Epsilon) return null;
        var evaluator = new EllipticalWallEvaluator(ellipse, advance);
        var support = new SurfaceMeshSupport(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: evaluator);
        for (var offset = 0; offset < 4; offset++)
        {
            if (!TryGetFourSidedBoundary(body, face, plans, out var boundary, offset, allowClosed: true)
                || boundary.TopKind != CurveGeometryKind.Ellipse3 || boundary.BottomKind != CurveGeometryKind.Ellipse3
                || boundary.LeftKind != CurveGeometryKind.Line3 || boundary.RightKind != CurveGeometryKind.Line3) continue;
            var patch = BuildFourSidedPatch(face, sameSense, support, body.GetLoopIds(face), boundary,
                point => evaluator.TryProject(point, out var u, out var v) ? (u, v) : null,
                (u, v) => ellipse.Evaluate(u) + advance * v, vertices, ref nextId,
                hasPeriodicUSeam: boundary.TopPlan.IsClosed && boundary.BottomPlan.IsClosed);
            if (patch is not null) return patch with { ChartId = evaluator.StableId };
        }
        return null;
    }

    private sealed record EllipticalWallEvaluator(Ellipse3Curve Ellipse, Vector3D Advance) : ISurfaceMeshBoundedPatch
    {
        public string StableId => "EllipticalExtrusion";
        public double MinimumU => 0d;
        public double MaximumU => double.Tau;
        public double MinimumV => 0d;
        public double MaximumV => 1d;
        public SurfaceMeshParametricJet Evaluate(double u, double v) => new(
            Ellipse.Evaluate(u) + Advance * v,
            Ellipse.XAxis.ToVector() * (-Ellipse.MajorRadius * double.Sin(u))
                + Ellipse.YAxis.ToVector() * (Ellipse.MinorRadius * double.Cos(u)), Advance);
        public bool TryProject(Point3D point, out double u, out double v)
        {
            var normal = Ellipse.Normal.ToVector();
            v = (point - Ellipse.Center).Dot(normal) / Advance.Dot(normal);
            var radial = point - (Ellipse.Center + Advance * v);
            u = NormalizeAngle(double.Atan2(radial.Dot(Ellipse.YAxis.ToVector()) / Ellipse.MinorRadius,
                radial.Dot(Ellipse.XAxis.ToVector()) / Ellipse.MajorRadius));
            return (Ellipse.Evaluate(u) + Advance * v - point).Length <= 1e-7d * Ellipse.MajorRadius;
        }
    }

    private static SurfacePatch? TryBuildSpindleSector(BrepBody body, FaceId face, bool sameSense, TorusSurface torus,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (torus.MajorRadius >= torus.MinorRadius || body.GetLoopIds(face) is not [var loop]
            || body.GetCoedgeIds(loop).Count != 3) return null;
        var curves = body.GetCoedgeIds(loop).Select(id => plans[body.Topology.GetCoedge(id).EdgeId]).ToArray();
        if (curves.Any(plan => plan.CurveKind != CurveGeometryKind.Circle3 || plan.IsClosed)) return null;
        var axis = torus.Axis.ToVector();
        var tolerance = 1e-8d * torus.MinorRadius;
        // The parallel opposite the pole can be a trimmed latitude, including
        // the circle tangent to a planar cap on the inner side of a spindle.
        var parallels = curves.Where(plan => plan.Samples.All(sample =>
        {
            var delta = sample.Position - plan.Samples[0].Position;
            return double.Abs(delta.Dot(axis)) < tolerance;
        })).ToArray();
        if (parallels is not [var parallel]) return null;
        var rim = parallel.Samples.ToArray();
        var sides = curves.Where(plan => plan.EdgeId != parallel.EdgeId).ToArray();
        if (Rows(sides[0], rim[0].Id) is null) Array.Reverse(sides);
        if (Rows(sides[0], rim[0].Id) is not { } left || Rows(sides[1], rim[^1].Id) is not { } right
            || left.Length != right.Length || left[^1].Id != right[^1].Id
            || !torus.TryCollapsedLatitude(left[^1].Position, out var collapsed)) return null;

        var us = UnwrapPeriodicU(rim.Select(sample => TryProjectPointToTorusUv(torus, sample.Position)!.Value).ToArray());
        var vs = left.Select(sample =>
        {
            var vector = sample.Position - torus.Center;
            var z = vector.Dot(axis);
            return double.Atan2(z, (vector - axis * z).Length - torus.MajorRadius);
        }).ToArray();
        vs[^1] = collapsed;
        if (Enumerable.Range(0, rim.Length).Any(i => (torus.Evaluate(us[i].U, vs[0]) - rim[i].Position).Length > tolerance)) return null;
        if (Enumerable.Range(0, vs.Length).Any(row => (torus.Evaluate(us[0].U, vs[row]) - left[row].Position).Length > tolerance
            || (torus.Evaluate(us[^1].U, vs[row]) - right[row].Position).Length > tolerance)) return null;
        var grid = new int[vs.Length, rim.Length];
        for (var row = 0; row < vs.Length; row++)
        for (var column = 0; column < rim.Length; column++)
        {
            if (row == 0) grid[row, column] = rim[column].Id;
            else if (row == vs.Length - 1) grid[row, column] = left[^1].Id;
            else if (column == 0) grid[row, column] = left[row].Id;
            else if (column == rim.Length - 1) grid[row, column] = right[row].Id;
            else
            {
                grid[row, column] = nextId++;
                vertices.Add(new(grid[row, column], torus.Evaluate(us[column].U, vs[row]), us[column].U, vs[row]));
            }
        }
        var aligned = (us[^1].U - us[0].U) * (collapsed - vs[0]) > 0d;
        return new(face, new(SurfaceMeshSupportKind.Torus, Torus: torus), [loop], BuildOrientedGrid(grid, aligned == sameSense),
            sameSense, ChartId: "SpindleSector");

        static SurfaceMeshVertex[]? Rows(SharedEdgeSamplePlan plan, int equatorId) => plan.Samples[0].Id == equatorId
            ? plan.Samples.ToArray() : plan.Samples[^1].Id == equatorId ? plan.Samples.Reverse().ToArray() : null;
    }

    private static SurfacePatch? TryBuildConicalCap(BrepBody body, FaceId face, bool sameSense, ConeSurface cone,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (body.GetLoopIds(face) is not [var loop]) return null;
        (double U, double V)? Project(Point3D point)
        {
            var uv = TryProjectPointToConeUv(cone, point);
            if (uv is not { } p || p.V <= Epsilon
                || (cone.Evaluate(p.U, p.V) - point).Length > 1e-8d * double.Max(1d, p.V)) return null;
            return p;
        }
        if (ReadCircularRing(body, loop, plans, Project) is not { } rim || rim.Forward == sameSense) return null;
        var apex = nextId++;
        vertices.Add(new(apex, cone.Apex));
        var cells = new List<SurfaceMeshCell>(rim.Samples.Length);
        for (var i = 0; i < rim.Samples.Length; i++)
            cells.Add(new TriangleCell(Orient([rim.Samples[i].Id, rim.Samples[(i + 1) % rim.Samples.Length].Id, apex], rim.Forward)));
        return new(face, new(SurfaceMeshSupportKind.Cone, Cone: cone), [loop], cells, sameSense, ChartId: ConicalCapChart);
    }

    private static SurfacePatch? TryBuildSphericalCap(BrepBody body, FaceId face, bool sameSense, SphereSurface sphere,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (body.GetLoopIds(face) is not [var loop]) return null;
        // A polynomial tube can share its equator with an analytic hemisphere.
        // Check the sampled loop against the support before using the latitude chart.
        var chart = sphere;
        var rim = ReadCircularRing(body, loop, plans, point => ProjectSphereLatitude(chart, point, 1e-7d), allowSplineEdges: true);
        if (rim is null && body.GetCoedgeIds(loop) is [var coedge]
            && body.TryGetEdgeCurveGeometry(body.Topology.GetCoedge(coedge).EdgeId, out var curve)
            && curve?.Circle3 is { } circle)
        {
            var offset = circle.Center - sphere.Center;
            if (offset.Cross(circle.Normal.ToVector()).Length > 1e-8d * sphere.Radius) return null;
            chart = new SphereSurface(sphere.Center, circle.Normal, sphere.Radius, circle.XAxis);
            rim = ReadCircularRing(body, loop, plans, point => ProjectSphereLatitude(chart, point, 1e-7d));
        }
        if (rim is null) return null;
        var axis = chart.Axis.ToVector();
        var north = rim.Forward == sameSense;
        var pole = (north ? 1d : -1d) * double.Pi / 2d;
        var span = pole - rim.Station;
        if (double.Abs(span) < Epsilon) return null;
        var rows = int.Max(2, ResolveCircleSegments(sphere.Radius, span, policy));
        if (rows > policy.MaxBoundarySamples) return null;
        var cells = new List<SurfaceMeshCell>();
        var previous = rim.Samples;
        var forward = north == sameSense;
        for (var i = 1; i < rows; i++)
        {
            var current = AddRing(rim.Samples, rim.Station + span * i / rows, chart.Evaluate, vertices, ref nextId);
            StitchRings(previous, current, forward, cells);
            previous = current;
        }
        var poleId = nextId++;
        vertices.Add(new(poleId, sphere.Center + axis * (north ? sphere.Radius : -sphere.Radius)));
        for (var i = 0; i < previous.Length; i++)
            cells.Add(new TriangleCell(Orient([previous[i].Id, previous[(i + 1) % previous.Length].Id, poleId], forward)));
        return new(face, new(SurfaceMeshSupportKind.Sphere, Sphere: chart), [loop], cells, sameSense, ChartId: SphericalCapChart);
    }

    private static (double U, double V)? ProjectSphereLatitude(SphereSurface sphere, Point3D point, double relativeTolerance = 1e-8d)
    {
        var delta = point - sphere.Center;
        if (double.Abs(delta.Length - sphere.Radius) > relativeTolerance * sphere.Radius) return null;
        var height = delta.Dot(sphere.Axis.ToVector());
        return (double.Atan2(delta.Dot(sphere.YAxis.ToVector()), delta.Dot(sphere.XAxis.ToVector())),
            double.Asin(double.Clamp(height / sphere.Radius, -1d, 1d)));
    }

    private static SurfacePatch? TryBuildSphericalBand(BrepBody body, FaceId face, bool sameSense, SphereSurface sphere,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (body.GetLoopIds(face) is not [var loop]) return null;
        var uses = body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray();
        var latitude = SphericalBandLatitudeOffset(body, uses, sphere);
        if (latitude < 0) return null;
        // A complete band has two closed parallels and walks the same
        // meridian twice. Keep its shared samples at both ends of the grid.
        var periodic = plans[uses[latitude].EdgeId].IsClosed && plans[uses[latitude + 2].EdgeId].IsClosed
            && uses[1 - latitude].EdgeId == uses[3 - latitude].EdgeId
            && uses[1 - latitude].IsReversed != uses[3 - latitude].IsReversed;
        if (!TryGetFourSidedBoundary(body, face, plans, out var band, latitude, allowClosed: periodic)) return null;
        if (ProjectSphereLatitude(sphere, band.Top[0].Position) is not { } start
            || ProjectSphereLatitude(sphere, band.Top[^1].Position) is not { } other
            || ProjectSphereLatitude(sphere, band.Bottom[0].Position) is not { } end)
            return null;
        var tolerance = 1e-8d * sphere.Radius;
        for (var row = 0; row < band.Left.Count; row++)
        {
            // The meridian trims must follow the same latitude interval. A
            // longer arc through a pole does not bound this rectangular chart.
            var v = double.Lerp(start.V, end.V, row / (double)(band.Left.Count - 1));
            if ((sphere.Evaluate(start.U, v) - band.Left[row].Position).Length > tolerance
                || (sphere.Evaluate(other.U, v) - band.Right[row].Position).Length > tolerance) return null;
        }
        for (var column = 0; column < band.Top.Count; column++)
        {
            if (ProjectSphereLatitude(sphere, band.Top[column].Position) is not { } uv
                || (sphere.Evaluate(uv.U, end.V) - band.Bottom[column].Position).Length > tolerance) return null;
        }
        var support = new SurfaceMeshSupport(SurfaceMeshSupportKind.Sphere, Sphere: sphere);
        var patch = BuildFourSidedPatch(face, sameSense, support, [loop], band,
            point => ProjectSphereLatitude(sphere, point), sphere.Evaluate, vertices, ref nextId, hasPeriodicUSeam: periodic);
        return patch is null ? null : patch with { ChartId = SphericalBandChart };
    }

    private static int SphericalBandLatitudeOffset(BrepBody body, IReadOnlyList<Coedge> uses, SphereSurface sphere)
    {
        if (uses.Count != 4) return -1;
        var axis = sphere.Axis.ToVector();
        var latitude = new bool[4];
        for (var i = 0; i < uses.Count; i++)
        {
            if (!body.TryGetEdgeCurveGeometry(uses[i].EdgeId, out var geometry) || geometry?.Circle3 is not { } circle)
                return -1;
            var normalDot = double.Abs(circle.Normal.ToVector().Dot(axis));
            if (normalDot >= 1d - 1e-10d)
            {
                var delta = circle.Center - sphere.Center;
                if (delta.Cross(axis).Length > 1e-8d * sphere.Radius
                    || double.Abs(double.Hypot(delta.Dot(axis), circle.Radius) - sphere.Radius) > 1e-8d * sphere.Radius)
                    return -1;
                latitude[i] = true;
            }
            else if (normalDot > 1e-10d || (circle.Center - sphere.Center).Length > 1e-8d * sphere.Radius
                || double.Abs(circle.Radius - sphere.Radius) > 1e-8d * sphere.Radius)
                return -1;
        }
        return latitude[0] == latitude[2] && latitude[1] == latitude[3] && latitude[0] != latitude[1]
            ? (latitude[0] ? 0 : 1) : -1;
    }

    private static SurfacePatch? TryBuildSphericalLune(BrepBody body, FaceId face, bool sameSense, SphereSurface sphere,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (body.GetLoopIds(face) is not [var loop] || body.GetCoedgeIds(loop) is not [var first, var second]) return null;
        var axis = sphere.Axis.ToVector();
        var a = ReadMeridian(first);
        var b = ReadMeridian(second);
        if (a is not { } ma || b is not { } mb || ma.Northward == mb.Northward || ma.Samples.Length != mb.Samples.Length
            || ma.Samples[0].Id != mb.Samples[0].Id || ma.Samples[^1].Id != mb.Samples[^1].Id) return null;
        var (left, right) = ma.Northward != sameSense ? (ma, mb) : (mb, ma);
        var width = NormalizeAngle(right.Angle - left.Angle);
        if (width <= Epsilon || double.Tau - width <= Epsilon) return null;
        var columns = int.Max(2, ResolveCircleSegments(sphere.Radius, width, policy));
        if (columns > policy.MaxBoundarySamples) return null;
        var grid = new int[left.Samples.Length, columns + 1];
        for (var row = 0; row < grid.GetLength(0); row++)
        {
            var latitude = Latitude(left.Samples[row].Position);
            for (var column = 0; column <= columns; column++)
            {
                if (column == 0 || row == 0 || row == grid.GetLength(0) - 1) grid[row, column] = left.Samples[row].Id;
                else if (column == columns) grid[row, column] = right.Samples[row].Id;
                else
                {
                    var u = left.Angle + width * column / columns;
                    grid[row, column] = nextId++;
                    vertices.Add(new(grid[row, column], sphere.Evaluate(u, latitude), u, latitude));
                }
            }
        }
        var cells = BuildOrientedGrid(grid, sameSense);
        return new(face, new(SurfaceMeshSupportKind.Sphere, Sphere: sphere), [loop], cells, sameSense, ChartId: SphericalLuneChart);

        double Latitude(Point3D point) => double.Asin(double.Clamp((point - sphere.Center).Dot(axis) / sphere.Radius, -1d, 1d));

        (SurfaceMeshVertex[] Samples, double Angle, bool Northward)? ReadMeridian(CoedgeId coedgeId)
        {
            var c = body.Topology.GetCoedge(coedgeId);
            var plan = plans[c.EdgeId];
            if (!body.TryGetEdgeCurveGeometry(c.EdgeId, out var geometry) || geometry?.Circle3 is not { } circle
                || (circle.Center - sphere.Center).Length > 1e-9d * sphere.Radius
                || double.Abs(circle.Normal.ToVector().Dot(axis)) > 1e-9d
                || double.Abs((plan.Interval.End - plan.Interval.Start) - double.Pi) > 1e-9d
                || plan.Samples.Count < 3) return null;
            var samples = plan.Samples.ToArray();
            var increasing = Latitude(samples[0].Position) < Latitude(samples[^1].Position);
            if (!increasing) Array.Reverse(samples);
            if ((samples[0].Position - (sphere.Center - axis * sphere.Radius)).Length > 1e-9d * sphere.Radius
                || (samples[^1].Position - (sphere.Center + axis * sphere.Radius)).Length > 1e-9d * sphere.Radius) return null;
            var mid = samples[samples.Length / 2].Position - sphere.Center;
            return (samples, double.Atan2(mid.Dot(sphere.YAxis.ToVector()), mid.Dot(sphere.XAxis.ToVector())), increasing != c.IsReversed);
        }
    }

    private static SurfacePatch? TryBuildToroidalHalfTurn(BrepBody body, FaceId face, bool sameSense, TorusSurface torus,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        // A half-turn can run through either side of the tube. Its endpoints
        // are insufficient to select that side; use the sampled meridian.
        for (var offset = 0; offset < 2; offset++)
        {
            if (!TryGetFourSidedBoundary(body, face, plans, out var boundary, offset)) continue;
            var top = boundary.Top.Select(s => TryProjectPointToTorusUv(torus, s.Position)).ToArray();
            var left = boundary.Left.Select(s => TryProjectPointToTorusUv(torus, s.Position)).ToArray();
            if (top.Any(uv => uv is null) || left.Any(uv => uv is null)) continue;
            var u = UnwrapPeriodicU(top.Select(uv => uv!.Value).ToArray()).Select(uv => uv.U).ToArray();
            var v = UnwrapPeriodicU(left.Select(uv => (uv!.Value.V, uv.Value.U)).ToArray()).Select(uv => uv.U).ToArray();
            if (double.Abs(double.Abs(v[^1] - v[0]) - double.Pi) > 1e-8d) continue;
            var tolerance = 1e-9d * (torus.MajorRadius + torus.MinorRadius);
            if (Enumerable.Range(0, u.Length).Any(i => (torus.Evaluate(u[i], v[0]) - boundary.Top[i].Position).Length > tolerance
                || (torus.Evaluate(u[i], v[^1]) - boundary.Bottom[i].Position).Length > tolerance)
                || Enumerable.Range(0, v.Length).Any(i => (torus.Evaluate(u[0], v[i]) - boundary.Left[i].Position).Length > tolerance
                || (torus.Evaluate(u[^1], v[i]) - boundary.Right[i].Position).Length > tolerance)) continue;
            var grid = new int[v.Length, u.Length];
            for (var row = 0; row < v.Length; row++)
            for (var column = 0; column < u.Length; column++)
            {
                if (row == 0) grid[row, column] = boundary.Top[column].Id;
                else if (row == v.Length - 1) grid[row, column] = boundary.Bottom[column].Id;
                else if (column == 0) grid[row, column] = boundary.Left[row].Id;
                else if (column == u.Length - 1) grid[row, column] = boundary.Right[row].Id;
                else
                {
                    grid[row, column] = nextId++;
                    vertices.Add(new(grid[row, column], torus.Evaluate(u[column], v[row]), u[column], v[row]));
                }
            }
            var chartAligned = ((u[^1] - u[0]) * (v[^1] - v[0])) > 0d;
            return new(face, new(SurfaceMeshSupportKind.Torus, Torus: torus), body.GetLoopIds(face),
                BuildOrientedGrid(grid, chartAligned == sameSense), sameSense, ChartId: ToroidalHalfTurnChart);
        }
        return null;
    }

    private static List<SurfaceMeshCell> BuildOrientedGrid(int[,] grid, bool forward)
    {
        var cells = new List<SurfaceMeshCell>();
        for (var row = 0; row < grid.GetLength(0) - 1; row++)
        for (var col = 0; col < grid.GetLength(1) - 1; col++)
        {
            int[] ids = [grid[row, col], grid[row, col + 1], grid[row + 1, col + 1], grid[row + 1, col]];
            var distinct = ids.Distinct().ToArray();
            cells.Add(distinct.Length == 3 ? new TriangleCell(Orient(distinct, forward)) : new QuadCell(Orient(ids, forward)));
        }
        return cells;
    }

    private static SurfacePatch? TryBuildCircularWall(BrepBody body, FaceId face, bool sameSense, SurfaceGeometry surface,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        // Two rims, each a loop of its own or both in one loop with a seam between them.
        Coedge[] Uses(LoopId loop) => body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray();
        LoopId first, second; Coedge[] firstUses, secondUses;
        if (body.GetLoopIds(face) is [var one, var other]) (first, second, firstUses, secondUses) = (one, other, Uses(one), Uses(other));
        else if (body.GetLoopIds(face) is [var only] && surface.Torus is null)
        {
            var uses = Uses(only); var seam = uses.GroupBy(use => use.EdgeId).Where(group => group.Count() == 2).Select(group => group.Key).ToArray();
            if (seam.Length != 1) return null;
            var at = Array.FindIndex(uses, use => use.EdgeId == seam[0]); uses = [.. uses[at..], .. uses[..at]]; var back = Array.FindIndex(uses, 1, use => use.EdgeId == seam[0]);
            (first, second, firstUses, secondUses) = (only, only, uses[1..back], uses[(back + 1)..]);
        }
        else return null;
        var torus = surface.Torus;
        var cylinder = surface.Cylinder;
        var cone = surface.Cone;
        var sphere = surface.Sphere;
        (double U, double V)? Project(Point3D point)
        {
            if (torus is { } t) return TryProjectPointToTorusUv(t, point);
            if (cylinder is { } c) return TryProjectPointToCylinderUv(c, point);
            if (sphere is { } s) return ProjectSphereLatitude(s, point);
            if (cone is not { } taper || TryProjectPointToConeUv(taper, point) is not { } uv || uv.V <= Epsilon
                || (taper.Evaluate(uv.U, uv.V) - point).Length > 1e-8d * double.Max(1d, uv.V)) return null;
            return uv;
        }
        Point3D Evaluate(double u, double v) => torus is { } t ? t.Evaluate(u, v) : cylinder is { } c ? c.Evaluate(u, v)
            : sphere is { } s ? s.Evaluate(u, v) : cone!.Value.Evaluate(u, v);
        if (torus is { } capped)
        {
            var pole = body.Topology.GetLoop(second).VertexLoopVertexId;
            var rim = first;
            if (pole is null) { pole = body.Topology.GetLoop(first).VertexLoopVertexId; rim = second; }
            if (pole is { } vertex)
                return TryBuildToroidalCap(body, face, sameSense, capped, rim, vertex, plans, policy, vertices, ref nextId);
        }
        var a = ReadCircularRing(firstUses, plans, Project, torus is not null);
        var b = ReadCircularRing(secondUses, plans, Project, torus is not null);
        if (a is null || b is null || a.Forward == b.Forward) return null;
        var (lower, upper) = a.Forward == sameSense ? (a, b) : (b, a);
        var span = upper.Station - lower.Station;
        if (torus is not null && span < 0d) span += double.Tau;
        if (span <= 1e-9d) return null;
        var rows = torus is { } pipe ? ResolveCircleSegments(pipe.MinorRadius, span, policy)
            : sphere is { } ball ? ResolveCircleSegments(ball.Radius, span, policy) : 1;
        if (rows > policy.MaxBoundarySamples) return null;
        var cells = new List<SurfaceMeshCell>();
        var previous = lower.Samples;
        for (var row = 1; row <= rows; row++)
        {
            var current = row == rows ? upper.Samples : AddRing(lower.Samples, lower.Station + span * row / rows, Evaluate, vertices, ref nextId);
            StitchRings(previous, current, sameSense, cells);
            previous = current;
        }
        var support = torus is not null ? new SurfaceMeshSupport(SurfaceMeshSupportKind.Torus, Torus: torus)
            : cylinder is not null ? new SurfaceMeshSupport(SurfaceMeshSupportKind.Cylinder, Cylinder: cylinder)
            : sphere is not null ? new SurfaceMeshSupport(SurfaceMeshSupportKind.Sphere, Sphere: sphere)
            : new SurfaceMeshSupport(SurfaceMeshSupportKind.Cone, Cone: cone);
        return new(face, support, first == second ? [first] : [first, second], cells, sameSense, HasPeriodicUSeam: true, ChartId: CircularWallChart);
    }

    private static SurfacePatch? TryBuildToroidalCap(BrepBody body, FaceId face, bool sameSense, TorusSurface torus,
        LoopId rimLoop, VertexId poleVertex, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        if (!body.TryGetVertexPoint(poleVertex, out var pole) || !torus.TryCollapsedLatitude(pole, out var latitude)
            || ReadCircularRing(body, rimLoop, plans, p => TryProjectPointToTorusUv(torus, p), periodicStation: true) is not { } rim)
            return null;
        var span = double.Ieee754Remainder(latitude - rim.Station, double.Tau);
        if (double.Abs(span) <= Epsilon || rim.Forward != ((span > 0d) == sameSense)) return null;
        // A meridian that passes through the inner equator before the pole
        // enters the other branch of a spindle torus.
        var low = double.Min(rim.Station, rim.Station + span);
        var high = double.Max(rim.Station, rim.Station + span);
        var innerEquator = double.Pi + double.Ceiling((low - double.Pi) / double.Tau) * double.Tau;
        if (innerEquator > low && innerEquator < high) return null;
        var rows = int.Max(2, ResolveCircleSegments(torus.MinorRadius, double.Abs(span), policy));
        if (rows > policy.MaxBoundarySamples) return null;
        var cells = new List<SurfaceMeshCell>();
        var previous = rim.Samples;
        for (var row = 1; row < rows; row++)
        {
            var current = AddRing(rim.Samples, rim.Station + span * row / rows, torus.Evaluate, vertices, ref nextId);
            StitchRings(previous, current, rim.Forward, cells);
            previous = current;
        }
        var point = nextId++;
        vertices.Add(new(point, pole, 0d, latitude));
        for (var column = 0; column < previous.Length; column++)
            cells.Add(new TriangleCell(Orient([previous[column].Id, previous[(column + 1) % previous.Length].Id, point], rim.Forward)));
        return new(face, new(SurfaceMeshSupportKind.Torus, Torus: torus), body.GetLoopIds(face), cells,
            sameSense, HasPeriodicUSeam: true, ChartId: CircularWallChart);
    }

    private static SurfacePatch? TryBuildParaboloidPatch(BrepBody body, FaceId face, bool sameSense, BSplineSurfaceWithKnots surface,
        IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans, SurfaceMeshPolicy policy, List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        var loops = body.GetLoopIds(face);
        if (loops.Count is < 1 or > 2 || !ParaboloidMeshChart.TryCreate(surface, out var chart)) return null;
        (double U, double V)? Project(Point3D point)
        {
            chart.TryProject(point, out var u, out var v);
            var error = (chart.Evaluate(u, v).Point - point).Length;
            if (error > 1e-9d * double.Max(1d, chart.MaximumU)) return null;
            return (NormalizeAngle(double.Atan2(v, u)), double.Hypot(u, v));
        }
        var rings = loops.Select(loop => ReadCircularRing(body, loop, plans, Project)).ToArray();
        if (rings.Any(ring => ring is null)) return null;
        var outer = rings.MaxBy(ring => ring!.Station)!;
        var inner = rings.Length == 2 ? rings.Single(ring => ring != outer) : null;
        if (inner is not null && (inner.Forward == outer.Forward || outer.Station - inner.Station <= Epsilon)) return null;

        var lower = inner?.Station ?? 0d;
        var span = outer.Station - lower;
        var byChord = double.Sqrt(chart.Curvature * span * span / (4d * policy.TargetChordalError));
        var byNormal = 2d * chart.Curvature * span / policy.TargetNormalErrorRadians;
        // Keep the characteristic meridian of a shallow tip even when its
        // height falls below the absolute chord tolerance of a coarse mesh.
        var profileRows = double.Max(12d, double.Pi / (2d * policy.TargetNormalErrorRadians));
        var rows = double.Ceiling(double.Max(profileRows, double.Max(byChord, byNormal)));
        if (!double.IsFinite(rows) || rows > policy.MaxBoundarySamples) return null;
        // A disk gets an interior surface vertex even when its entire sag is
        // below the policy tolerance. A boundary-only disk would be flat.
        var poleId = -1;
        if (inner is null)
        {
            poleId = nextId++;
            vertices.Add(new(poleId, chart.Evaluate(0d, 0d).Point, 0d, 0d));
        }
        Point3D Evaluate(double angle, double radius) => chart.Evaluate(radius * double.Cos(angle), radius * double.Sin(angle)).Point;
        var cells = new List<SurfaceMeshCell>();
        var previous = inner?.Samples;
        for (var row = 1; row <= (int)rows; row++)
        {
            var current = row == (int)rows ? outer.Samples : AddRing(outer.Samples, lower + span * row / rows, Evaluate, vertices, ref nextId);
            if (previous is null)
                for (var i = 0; i < current.Length; i++)
                    cells.Add(new TriangleCell(Orient([poleId, current[i].Id, current[(i + 1) % current.Length].Id], sameSense)));
            else StitchRings(previous, current, !sameSense, cells);
            previous = current;
        }
        return new(face, new(SurfaceMeshSupportKind.BoundedParametricPatch, BoundedPatch: chart, BoundedPatchStableId: chart.StableId),
            loops, cells, sameSense, ChartId: ParaboloidChart);
    }

    private readonly record struct AngularVertex(int Id, double Angle);
    private sealed record CircularRing(AngularVertex[] Samples, double Station, bool Forward);

    private static CircularRing? ReadCircularRing(BrepBody body, LoopId loop, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        Func<Point3D, (double U, double V)?> project, bool periodicStation = false, bool allowSplineEdges = false) =>
        ReadCircularRing(body.GetCoedgeIds(loop).Select(body.Topology.GetCoedge).ToArray(), plans, project, periodicStation, allowSplineEdges);

    private static CircularRing? ReadCircularRing(Coedge[] uses, IReadOnlyDictionary<EdgeId, SharedEdgeSamplePlan> plans,
        Func<Point3D, (double U, double V)?> project, bool periodicStation = false, bool allowSplineEdges = false)
    {
        if (uses.Length == 0 || uses.Any(use => plans[use.EdgeId].CurveKind != CurveGeometryKind.Circle3
                && !(allowSplineEdges && plans[use.EdgeId].CurveKind == CurveGeometryKind.BSpline3))) return null;
        var samples = new List<AngularVertex>();
        double? station = null;
        foreach (var use in uses)
        {
            var plan = plans[use.EdgeId];
            var sequence = use.IsReversed ? plan.Samples.Reverse() : plan.Samples;
            foreach (var sample in sequence.Take(plan.Samples.Count - 1))
            {
                if (project(sample.Position) is not { } uv) return null;
                station ??= uv.V;
                var shift = uv.V - station.Value;
                if (periodicStation) shift = double.Ieee754Remainder(shift, double.Tau);
                if (double.Abs(shift) > 1e-8d * double.Max(1d, double.Abs(station.Value))) return null;
                var u = NormalizeAngle(uv.U);
                samples.Add(new(sample.Id, double.Tau - u < 1e-10d ? 0d : u));
            }
        }
        if (samples.Count < 3 || samples.Select(sample => sample.Id).Distinct().Count() != samples.Count) return null;
        var winding = 0d;
        for (var i = 0; i < samples.Count; i++)
            winding += double.Ieee754Remainder(samples[(i + 1) % samples.Count].Angle - samples[i].Angle, double.Tau);
        if (double.Abs(double.Abs(winding) - double.Tau) > 1e-8d) return null;
        return new(samples.OrderBy(sample => sample.Angle).ToArray(), station!.Value, winding > 0d);
    }

    private static AngularVertex[] AddRing(AngularVertex[] angles, double station, Func<double, double, Point3D> evaluate,
        List<SurfaceMeshVertex> vertices, ref int nextId)
    {
        var row = new AngularVertex[angles.Length];
        for (var i = 0; i < row.Length; i++)
        {
            var angle = angles[i].Angle;
            row[i] = new(nextId++, angle);
            vertices.Add(new(row[i].Id, evaluate(angle, station)));
        }
        return row;
    }

    private static void StitchRings(AngularVertex[] lower, AngularVertex[] upper, bool sameSense, List<SurfaceMeshCell> cells)
    {
        static double NextAngle(AngularVertex[] ring, int i) => i >= ring.Length ? double.PositiveInfinity
            : i == ring.Length - 1 ? ring[0].Angle + double.Tau : ring[i + 1].Angle;
        var i = 0;
        var j = 0;
        while (i < lower.Length || j < upper.Length)
        {
            var a = lower[i % lower.Length].Id;
            var b = upper[j % upper.Length].Id;
            var nextLower = NextAngle(lower, i);
            var nextUpper = NextAngle(upper, j);
            if (double.Abs(nextLower - nextUpper) <= 1e-10d)
            {
                cells.Add(new QuadCell(Orient([a, lower[(i + 1) % lower.Length].Id, upper[(j + 1) % upper.Length].Id, b], sameSense)));
                i++; j++;
            }
            else if (nextLower < nextUpper)
                cells.Add(new TriangleCell(Orient([a, lower[++i % lower.Length].Id, b], sameSense)));
            else
                cells.Add(new TriangleCell(Orient([a, upper[++j % upper.Length].Id, b], sameSense)));
        }
    }

    private sealed record ParaboloidMeshChart(Point3D Vertex, Vector3D X, Vector3D Y, Vector3D Axis, double Curvature, double Radius) : ISurfaceMeshBoundedPatch
    {
        public string StableId => "PolynomialParaboloid";
        public double MinimumU => -Radius;
        public double MaximumU => Radius;
        public double MinimumV => -Radius;
        public double MaximumV => Radius;

        public SurfaceMeshParametricJet Evaluate(double u, double v) => new(Vertex + X * u + Y * v + Axis * (Curvature * (u * u + v * v)),
            X + Axis * (2d * Curvature * u), Y + Axis * (2d * Curvature * v));

        public bool TryProject(Point3D point, out double u, out double v)
        {
            var offset = point - Vertex;
            u = offset.Dot(X);
            v = offset.Dot(Y);
            return true;
        }

        internal static bool TryCreate(BSplineSurfaceWithKnots surface, out ParaboloidMeshChart chart)
        {
            chart = default!;
            if (surface is not { SurfaceForm: "QUADRIC_SURF", DegreeU: 2, DegreeV: 2, IsRational: false, UClosed: false, VClosed: false }
                || surface.ControlPoints.Count != 3 || surface.ControlPoints[0].Count != 3) return false;
            var radius = surface.DomainEndU;
            if (radius <= 0d || surface.DomainStartU != -radius || surface.DomainStartV != -radius || surface.DomainEndV != radius) return false;
            var net = surface.ControlPoints;
            if (!(net[2][0] - net[0][0]).TryNormalize(out var x) || !(net[0][2] - net[0][0]).TryNormalize(out var y)
                || double.Abs(x.Dot(y)) > 1e-10d || !x.Cross(y).TryNormalize(out var axis)) return false;
            var vertex = surface.Evaluate(0d, 0d);
            var height = (net[0][0] - vertex).Dot(axis) / 2d;
            if (!(height > 0d)) return false;
            var tolerance = 1e-10d * double.Max(1d, double.Max(radius, height));
            for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
            {
                var expected = vertex + x * ((i - 1) * radius) + y * ((j - 1) * radius)
                    + axis * ((i == 1 ? -height : height) + (j == 1 ? -height : height));
                if ((expected - net[i][j]).Length > tolerance) return false;
            }
            chart = new(vertex, x, y, axis, height / (radius * radius), radius);
            return true;
        }
    }
}
