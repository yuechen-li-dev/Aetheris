using Aetheris.Continuum.Boundaries;
using Aetheris.Continuum.Cir;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.FEA.Geometry;

/// <summary>
/// Analysis domain of any closed BRep, imported or built from Firmament. The STEP importer remains the
/// sole owner of STEP syntax; this type only exposes kernel spatial and face-domain queries as CIR.
/// Imported coordinates are transformed to SI before they reach mechanics.
/// </summary>
public sealed class ImportedBrepAnalysisRegion : IContinuumRegion, IBoundsClassificationCapability, IPlanarBoundaryDomainCapability, ICurvedBoundaryCapability, ISurfaceSidesCapability
{
    private readonly BrepBody _body;
    private readonly Transform3D _brepToWorld;
    private readonly Transform3D _worldToBrep;
    private readonly double _lengthScale;
    private readonly BrepSpatialQueries.PointContainmentQueryContext _queryContext;
    private readonly BrepOccupancy _occupancy;

    public ImportedBrepAnalysisRegion(RegionId id, BrepBody body, double lengthScaleToMeters = .001)
    {
        if (!double.IsFinite(lengthScaleToMeters) || lengthScaleToMeters <= 0)
            throw new ArgumentOutOfRangeException(nameof(lengthScaleToMeters));
        Id = id;
        _body = body ?? throw new ArgumentNullException(nameof(body));
        _lengthScale = lengthScaleToMeters;
        _brepToWorld = Transform3D.CreateScale(lengthScaleToMeters);
        _worldToBrep = _brepToWorld.Inverse();
        _queryContext = BrepSpatialQueries.CreatePointContainmentQueryContext(body);
        var bodyId=body.Topology.Bodies.Single().Id;
        // Whole-shell bounds include deterministic samples of curved edge trims; vertex-only bounds
        // collapse periodic faces such as an imported cylindrical rod to their seam endpoints.
        var winding=SolidWinding.TryCreate(body);
        var mesh=winding is null?(BoundingBox3D?)null:new(_brepToWorld.Apply(winding.Bounds.Min),_brepToWorld.Apply(winding.Bounds.Max));
        // An enclosed void is a shell of its own. The query bounds a body by its edges: a sphere has none, a torus bulges
        // past its own, and a spline surface may have no exact extent. There the mesh says how far the body goes.
        try
        {
            var shells=body.Topology.Shells.Select(shell=>new WholeShellBoundaryQuery(body,new(id,bodyId.Value.ToString(),shell.Id.Value.ToString()),_brepToWorld).Bounds).ToArray();
            Bounds=new(new(shells.Min(b=>b.Min.X),shells.Min(b=>b.Min.Y),shells.Min(b=>b.Min.Z)),new(shells.Max(b=>b.Max.X),shells.Max(b=>b.Max.Y),shells.Max(b=>b.Max.Z)));
        }
        catch(Exception exception) when(mesh is not null && exception is NotSupportedException or InvalidOperationException)
        {
            Bounds=mesh!.Value;
        }
        if(mesh is { } m)
        {
            var slack=1e-3*(m.Max-m.Min).Length;
            double Low(double edge,double seen)=>seen<edge-slack?seen:edge;double High(double edge,double seen)=>seen>edge+slack?seen:edge;
            Bounds=new(new(Low(Bounds.Min.X,m.Min.X),Low(Bounds.Min.Y,m.Min.Y),Low(Bounds.Min.Z,m.Min.Z)),new(High(Bounds.Max.X,m.Max.X),High(Bounds.Max.Y,m.Max.Y),High(Bounds.Max.Z,m.Max.Z)));
        }
        _occupancy=new(body,new(_worldToBrep.Apply(Bounds.Min),_worldToBrep.Apply(Bounds.Max)),winding is null
            ? point=>Classify(ExactQuery(point,1e-9))
            : point=>winding.Inside(point)?ContinuumPointClassification.Inside:ContinuumPointClassification.Outside,winding);
    }

    internal int SlowQueries => _occupancy.Queries;

    public RegionId Id { get; }
    public BoundingBox3D Bounds { get; }

    public ContinuumPointClassification Classify(Point3D point, double tolerance = 1e-9)
    {
        return _occupancy.Classify(_worldToBrep.Apply(point),tolerance/_lengthScale);
    }

    /// <summary>The kernel's own answer at a point, without the surface-side shortcut.</summary>
    internal ContinuumPointClassification ClassifyExactly(Point3D point,double tolerance=1e-9)=>Classify(ClassifyKernel(point,tolerance))??ContinuumPointClassification.Outside;

    private static ContinuumPointClassification? Classify(PointContainment answer)=>answer switch
    {
        PointContainment.Inside => ContinuumPointClassification.Inside,
        PointContainment.Boundary => ContinuumPointClassification.Boundary,
        PointContainment.Outside => ContinuumPointClassification.Outside,
        _ => null,
    };

    /// <summary>Rejects a body when the kernel cannot establish any occupied interior evidence.</summary>
    public bool TryValidateOccupancySupport(out string evidence)
    {
        var inside=0;var outside=0;
        for(var k=0;k<4;k++)for(var j=0;j<4;j++)for(var i=0;i<4;i++)
        {
            var point=new Point3D(Bounds.Min.X+(Bounds.Max.X-Bounds.Min.X)*(i+.5)/4,
                Bounds.Min.Y+(Bounds.Max.Y-Bounds.Min.Y)*(j+.5)/4,
                Bounds.Min.Z+(Bounds.Max.Z-Bounds.Min.Z)*(k+.5)/4);
            if(Classify(point)==ContinuumPointClassification.Outside)outside++;else inside++;
        }
        evidence=$"4x4x4 deterministic imported occupancy probes: inside/boundary={inside}, outside={outside}.";
        return inside>0;
    }

    private PointContainment ClassifyKernel(Point3D point,double tolerance)=>ExactQuery(_worldToBrep.Apply(point),tolerance/_lengthScale);

    private PointContainment ExactQuery(Point3D point,double tolerance)=>
        BrepSpatialQueries.ClassifyPoint(_body, point, new ToleranceContext(double.Max(tolerance, 1e-9), ToleranceContext.Default.Angular), _queryContext).Value;

    // A box that no face reaches is wholly on one side of the boundary, so its centre answers for it.
    public ContinuumBoundsClassification ClassifyBounds(BoundingBox3D bounds, double tolerance = 1e-9) =>
        bounds.Max.X < Bounds.Min.X - tolerance || bounds.Min.X > Bounds.Max.X + tolerance
        || bounds.Max.Y < Bounds.Min.Y - tolerance || bounds.Min.Y > Bounds.Max.Y + tolerance
        || bounds.Max.Z < Bounds.Min.Z - tolerance || bounds.Min.Z > Bounds.Max.Z + tolerance
            ? ContinuumBoundsClassification.Outside
        : _occupancy.Reaches(new(_worldToBrep.Apply(bounds.Min),_worldToBrep.Apply(bounds.Max))) ? ContinuumBoundsClassification.Cut
        : Classify(bounds.Min+(bounds.Max-bounds.Min)*.5,tolerance)==ContinuumPointClassification.Inside ? ContinuumBoundsClassification.Inside : ContinuumBoundsClassification.Outside;

    public IReadOnlyList<SurfaceSide>? SidesNear(BoundingBox3D box) => _occupancy.SidesNear(new(_worldToBrep.Apply(box.Min), _worldToBrep.Apply(box.Max)))
        .Select(side => side.Distance is { } distance ? side with { Distance = point => distance(_worldToBrep.Apply(point)) } : side).ToArray();

    public bool TryResolvePlanarBoundary(string semanticPath, string? exactBrepFaceId, out PlanarBoundaryDomain domain)
    {
        domain = null!;
        var faceId = ResolveFace(semanticPath, exactBrepFaceId);
        if (faceId is null || !_body.TryGetFaceSurface(faceId.Value, out var geometry)
            || geometry?.Kind != SurfaceGeometryKind.Plane || geometry.Plane is not PlaneSurface plane)
            return false;
        if (!TryLoops(faceId.Value, plane, out var outer, out var inner)) return false;
        var origin = _brepToWorld.Apply(plane.Origin);
        var u = _brepToWorld.Apply(plane.UAxis.ToVector());
        var v = _brepToWorld.Apply(plane.VAxis.ToVector());
        var n = plane.Normal.ToVector();
        u.TryNormalize(out u); v.TryNormalize(out v); n.TryNormalize(out n);
        var reference = new BoundaryReference("ImportedBRep", $"face:{faceId.Value.Value}", faceId.Value.Value.ToString(), semanticPath,
            Id.Value, _body.Topology.Bodies.Single().Id.Value.ToString(), _body.Topology.Shells.First().Id.Value.ToString());
        domain = new(reference, origin, u, v, n,
            outer.Select(p => (p.U * _lengthScale, p.V * _lengthScale)).ToArray(),
            inner.Select(loop => (IReadOnlyList<(double U, double V)>)loop.Select(p => (p.U * _lengthScale, p.V * _lengthScale)).ToArray()).ToArray(),
            "Imported BRep planar trim; outward orientation resolved by CIR two-sided probe");
        return true;
    }

    public bool TryResolveCurvedBoundary(string semanticPath, string? exactBrepFaceId, out CurvedBoundaryDomain domain)
    {
        domain = null!;
        if (ResolveFace(semanticPath, exactBrepFaceId) is not { } id || !_body.TryGetFaceSurface(id, out var surface) || surface is null) return false;
        Func<double, double, Point3D> at; Func<double, double, Vector3D> normal; Func<Point3D, (double U, double V)> project;
        bool wholeV = false;
        switch (surface.Kind)
        {
            case SurfaceGeometryKind.Cylinder:
            {
                var s = surface.Cylinder!.Value;
                at = s.Evaluate; normal = (u, _) => s.Normal(u).ToVector();
                project = p => { var d = p - s.Origin; return (double.Atan2(d.Dot(s.YAxis.ToVector()), d.Dot(s.XAxis.ToVector())), d.Dot(s.Axis.ToVector())); };
                break;
            }
            case SurfaceGeometryKind.Cone:
            {
                var s = surface.Cone!.Value; var x = s.Evaluate(0, 1) - s.Apex - s.Axis.ToVector(); var y = s.Evaluate(double.Pi / 2, 1) - s.Apex - s.Axis.ToVector();
                at = s.Evaluate; normal = (u, _) => s.Normal(u).ToVector();
                project = p => { var d = p - s.Apex; return (double.Atan2(d.Dot(y), d.Dot(x)), d.Dot(s.Axis.ToVector())); };
                break;
            }
            case SurfaceGeometryKind.Sphere:
            {
                var s = surface.Sphere!.Value; wholeV = true;
                at = s.Evaluate; normal = (u, v) => s.Normal(u, v).ToVector();
                project = p => { var d = p - s.Center; return (double.Atan2(d.Dot(s.YAxis.ToVector()), d.Dot(s.XAxis.ToVector())), double.Asin(double.Clamp(d.Dot(s.Axis.ToVector()) / s.Radius, -1, 1))); };
                break;
            }
            case SurfaceGeometryKind.Torus:
            {
                var s = surface.Torus!.Value; wholeV = true;
                at = s.Evaluate; normal = (u, v) => s.Normal(u, v).ToVector();
                project = p =>
                {
                    var d = p - s.Center; double u = double.Atan2(d.Dot(s.YAxis.ToVector()), d.Dot(s.XAxis.ToVector())), h = d.Dot(s.Axis.ToVector());
                    return (u, double.Atan2(h, (d - s.Axis.ToVector() * h).Length - s.MajorRadius));
                };
                break;
            }
            default: return false;
        }
        // Rectangles between the parameters at which edges run along the surface's own lines.
        var turns = new List<double>(); var heights = new List<double>(); var covered = new List<double>();
        double low = double.PositiveInfinity, high = double.NegativeInfinity;
        foreach (var loopId in _body.GetLoopIds(id))
            foreach (var coedgeId in _body.GetCoedgeIds(loopId))
            {
                var edge = _body.Topology.GetCoedge(coedgeId).EdgeId;
                if (!_body.TryGetEdgeCurve(edge, out var curve) || curve is null || !_body.Bindings.TryGetEdgeBinding(edge, out var binding)) continue;
                var interval = binding.TrimInterval ?? new ParameterInterval(0, 1);
                var uv = Enumerable.Range(0, 33).Select(i => project(Evaluate(curve, interval.Start + (interval.End - interval.Start) * (i + .5) / 33))).ToArray();
                double Turn(double a, double b) => double.Abs(Math.IEEERemainder(a - b, 2 * double.Pi));
                if (uv.All(p => Turn(p.U, uv[16].U) < 1e-6)) turns.Add(uv[16].U);
                else covered.AddRange(uv.Select(p => p.U));
                if (uv.All(p => double.Abs(p.V - uv[16].V) < 1e-6 * double.Max(1, double.Abs(uv[16].V)))) heights.Add(uv[16].V);
                low = double.Min(low, uv.Min(p => p.V)); high = double.Max(high, uv.Max(p => p.V));
            }
        if (wholeV) { low = surface.Kind == SurfaceGeometryKind.Sphere ? -double.Pi / 2 : -double.Pi; high = -low; }
        // A cone's face can close at its apex, where it has no edge.
        else if (surface.Kind == SurfaceGeometryKind.Cone) low = double.Min(low, 0);
        if (!(high > low)) return false;
        turns = Distinct(turns.Select(u => u - 2 * double.Pi * double.Floor(u / (2 * double.Pi))), 1e-6);
        if (turns.Count > 1 && turns[^1] - turns[0] > 2 * double.Pi - 1e-6) turns.RemoveAt(turns.Count - 1);
        if (turns.Count == 0) turns.Add(0);
        var levels = Distinct(heights.Append(low).Append(high), 1e-6 * double.Max(1, high - low));
        var patches = new List<ParameterPatch>();
        for (int i = 0; i < turns.Count; i++)
        {
            double u0 = turns[i], u1 = i + 1 < turns.Count ? turns[i + 1] : turns[0] + 2 * double.Pi;
            // A half cylinder shares its surface with the other half: its arcs say which half it is.
            if (turns.Count > 1 && covered.Count > 0 && !covered.Any(u => u - u0 - 2 * double.Pi * double.Floor((u - u0) / (2 * double.Pi)) is var d && d > 1e-3 && d < u1 - u0 - 1e-3)) continue;
            for (int j = 0; j + 1 < levels.Count; j++) patches.Add(new(u0, u1, levels[j], levels[j + 1]));
        }
        double step = 1e-5 * (Bounds.Max - Bounds.Min).Length;
        Vector3D? Outward(double u, double v)
        {
            var point = _brepToWorld.Apply(at(u, v)); var n = normal(u, v);
            bool front = Classify(point + n * step) == ContinuumPointClassification.Inside, back = Classify(point - n * step) == ContinuumPointClassification.Inside;
            return front == back ? null : front ? n * -1 : n;
        }
        domain = new(id.Value.ToString(), (u, v) => _brepToWorld.Apply(at(u, v)), Outward, patches);
        return true;

        static List<double> Distinct(IEnumerable<double> values, double within)
        {
            var kept = new List<double>();
            foreach (var value in values.Order()) if (kept.Count == 0 || value - kept[^1] > within) kept.Add(value);
            return kept;
        }
    }

    private FaceId? ResolveFace(string path, string? exactId)
    {
        if (int.TryParse(exactId, out var id) && _body.Topology.TryGetFace(new(id), out _)) return new(id);
        var explicitMatch = System.Text.RegularExpressions.Regex.Match(path, @"\.face\(\#?(?<id>[0-9]+)\)$");
        if (explicitMatch.Success && int.TryParse(explicitMatch.Groups["id"].Value, out id) && _body.Topology.TryGetFace(new(id), out _)) return new(id);
        var token = new[] { "-X", "+X", "-Y", "+Y", "-Z", "+Z" }.FirstOrDefault(path.Contains);
        if (token is null) return null;
        var axis = token[1] switch { 'X' => new Vector3D(1, 0, 0), 'Y' => new Vector3D(0, 1, 0), _ => new Vector3D(0, 0, 1) };
        var candidates = _body.Topology.Faces.Select(face => (face.Id, Surface: _body.GetFaceSurface(face.Id)))
            .Where(item => item.Surface.Kind == SurfaceGeometryKind.Plane && item.Surface.Plane is not null
                && double.Abs(item.Surface.Plane.Value.Normal.ToVector().Dot(axis)) >= .999)
            .Select(item => (item.Id, Position: new Vector3D(item.Surface.Plane!.Value.Origin.X, item.Surface.Plane.Value.Origin.Y, item.Surface.Plane.Value.Origin.Z).Dot(axis)))
            .OrderBy(item => item.Id.Value).ToArray();
        if (candidates.Length == 0) return null;
        var extreme = token[0] == '-' ? candidates.Min(item => item.Position) : candidates.Max(item => item.Position);
        return candidates.First(item => double.Abs(item.Position - extreme) <= 1e-8).Id;
    }

    private bool TryLoops(FaceId faceId, PlaneSurface plane, out IReadOnlyList<(double U, double V)> outer, out IReadOnlyList<IReadOnlyList<(double U, double V)>> inner)
    {
        var loops = new List<IReadOnlyList<(double U, double V)>>();
        foreach (var loopId in _body.GetLoopIds(faceId))
        {
            var pieces = new List<List<Point3D>>();
            foreach (var coedgeId in _body.GetCoedgeIds(loopId))
            {
                var coedge = _body.Topology.GetCoedge(coedgeId);
                if (!_body.TryGetEdgeCurve(coedge.EdgeId, out var curve) || curve is null || !_body.Bindings.TryGetEdgeBinding(coedge.EdgeId, out var binding))
                    continue;
                var interval = binding.TrimInterval ?? new ParameterInterval(0, 1);
                // Chords of an arc enclose less than the arc: 128 to a turn keeps a circle's area to 0.04 percent.
                var count = curve.Kind switch
                {
                    CurveGeometryKind.Line3 => 2,
                    CurveGeometryKind.Circle3 or CurveGeometryKind.Ellipse3 => int.Max(5, (int)double.Ceiling(128 * double.Abs(interval.End - interval.Start) / (2 * double.Pi)) + 1),
                    _ => 65,
                };
                var piece = Enumerable.Range(0, count).Select(i => Evaluate(curve, interval.Start + (interval.End - interval.Start) * i / (count - 1d))).ToList();
                if (coedge.IsReversed) piece.Reverse();
                pieces.Add(piece);
            }
            // An edge's parameter can run against its coedge, so each piece is turned to start where the last one ended.
            var points = new List<Point3D>();
            for (var i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                double Gap(Point3D from, List<Point3D> to) => double.Min((to[0] - from).Length, (to[^1] - from).Length);
                if (i == 0 ? pieces.Count > 1 && Gap(piece[0], pieces[1]) < Gap(piece[^1], pieces[1]) : (piece[^1] - points[^1]).Length < (piece[0] - points[^1]).Length) piece.Reverse();
                foreach (var point in piece) if (points.Count == 0 || (point - points[^1]).Length > 1e-9) points.Add(point);
            }
            if (points.Count > 1 && (points[0] - points[^1]).Length <= 1e-6) points.RemoveAt(points.Count - 1);
            var projected = points.Select(point =>
            {
                var delta = point - plane.Origin;
                return (delta.Dot(plane.UAxis.ToVector()), delta.Dot(plane.VAxis.ToVector()));
            }).ToArray();
            if (projected.Length >= 3) loops.Add(projected);
        }
        var ordered = loops.OrderByDescending(loop => double.Abs(SignedArea(loop))).ToArray();
        outer = ordered.FirstOrDefault() ?? [];
        inner = ordered.Skip(1).ToArray();
        return outer.Count >= 3 && double.Abs(SignedArea(outer)) > 1e-12;
    }

    internal static Point3D Evaluate(CurveGeometry curve, double t) => curve.Kind switch
    {
        CurveGeometryKind.Line3 => curve.Line3!.Value.Evaluate(t),
        CurveGeometryKind.Circle3 => curve.Circle3!.Value.Evaluate(t),
        CurveGeometryKind.BSpline3 => curve.BSpline3!.Value.Evaluate(t),
        CurveGeometryKind.Ellipse3 => curve.Ellipse3!.Value.Evaluate(t),
        CurveGeometryKind.Hyperbola3 => curve.Hyperbola3!.Value.Evaluate(t),
        _ => throw new NotSupportedException($"Imported boundary curve '{curve.Kind}' is unsupported."),
    };

    private static double SignedArea(IReadOnlyList<(double U, double V)> points)
    {
        var area = 0d;
        for (var i = 0; i < points.Count; i++) area += points[i].U * points[(i + 1) % points.Count].V - points[(i + 1) % points.Count].U * points[i].V;
        return area * .5;
    }
}
