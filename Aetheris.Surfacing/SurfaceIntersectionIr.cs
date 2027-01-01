using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public enum SurfaceIntersectionClassification
{
    NoIntersection,
    SingleCurve,
    MultipleCurves,
    TangentContact,
    CoincidentRegion,
    Ambiguous,
    NumericalFailure,
    Unsupported
}

public sealed record SurfaceIntersectionToleranceEvidence(
    double IntersectionTolerance,
    double PcurveTolerance,
    double MaximumResidual,
    int Samples,
    string Method);

public sealed record SurfaceIntersectionBranch(
    string StableId,
    CurveGeometry Curve3D,
    ParameterInterval CurveDomain,
    PcurveGeometry PcurveOnA,
    PcurveGeometry PcurveOnB,
    bool OrientationOnA,
    bool OrientationOnB,
    SurfaceIntersectionToleranceEvidence Evidence)
{
    // In authority order (larger host, smaller tool), independent of request order.
    public QualifiedCylinderIntersectionPcurves? CylinderFit { get; init; }
}

public sealed record SurfaceIntersectionResult(
    string SupportA,
    string SupportB,
    SurfaceIntersectionClassification Classification,
    IReadOnlyList<SurfaceIntersectionBranch> Branches,
    string? SelectedBranch,
    IReadOnlyList<string> Diagnostics)
{
    public bool IsSuccess => Classification is SurfaceIntersectionClassification.SingleCurve or SurfaceIntersectionClassification.MultipleCurves
        && Branches.Count > 0;
}

public sealed record SurfaceIntersectionRequest(
    string SupportA,
    SurfaceGeometry SurfaceA,
    SurfaceParameterDomain DomainA,
    string SupportB,
    SurfaceGeometry SurfaceB,
    SurfaceParameterDomain DomainB,
    double IntersectionTolerance = 1e-7,
    double PcurveTolerance = 1e-6,
    SurfaceParameterPoint? SeedOnA = null);

/// <summary>
/// Bounded intersection with exact analytic and isoparametric curves where available.
/// Regular plane/spline sections carry fitted curves and sampled lift evidence.
/// </summary>
public static partial class BoundedSurfaceIntersector
{
    public static SurfaceIntersectionResult Intersect(SurfaceIntersectionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.DomainA.IsValid || !request.DomainB.IsValid ||
            !double.IsFinite(request.IntersectionTolerance) || !double.IsFinite(request.PcurveTolerance) ||
            request.IntersectionTolerance <= 0d || request.PcurveTolerance <= 0d)
            return Failure(request, SurfaceIntersectionClassification.NumericalFailure, "surf-intersection-domain-invalid");

        if (request.SurfaceA.Cylinder is { } a && request.SurfaceB.Cylinder is { } b)
            return CylinderPair(request, a, b);

        if (request.SurfaceA.Plane is { } parallelA && request.SurfaceB.Plane is { } parallelB
            && parallelA.Normal.ToVector().Cross(parallelB.Normal.ToVector()).Length <= request.IntersectionTolerance)
        {
            var separation = double.Abs((parallelB.Origin - parallelA.Origin).Dot(parallelA.Normal.ToVector()));
            return Failure(request, separation <= request.IntersectionTolerance
                ? SurfaceIntersectionClassification.CoincidentRegion : SurfaceIntersectionClassification.NoIntersection,
                separation <= request.IntersectionTolerance ? "surf-intersection-coincident-region" : "surf-intersection-none");
        }

        if (request.SurfaceA.Plane.HasValue && request.SurfaceB.Cylinder.HasValue) return PlaneCylinder(request, false);
        if (request.SurfaceB.Plane.HasValue && request.SurfaceA.Cylinder.HasValue) return PlaneCylinder(request, true);

        if (request.SurfaceA.Plane.HasValue && IsTurned(request.SurfaceB)) return PlaneTurned(request, false);
        if (request.SurfaceB.Plane.HasValue && IsTurned(request.SurfaceA)) return PlaneTurned(request, true);
        if (request.SurfaceA.Plane.HasValue && request.SurfaceB.BSplineSurfaceWithKnots is not null)
            return SectionSpline(request, false);
        if (request.SurfaceB.Plane.HasValue && request.SurfaceA.BSplineSurfaceWithKnots is not null)
            return SectionSpline(Swap(request), true);
        var branches = (request.SurfaceA.Kind, request.SurfaceB.Kind) switch
        {
            (SurfaceGeometryKind.Plane, SurfaceGeometryKind.Plane) => PlanePlane(request),
            _ => null
        };
        if (branches is null) return Failure(request, SurfaceIntersectionClassification.Unsupported, "surf-intersection-class-unsupported");
        if (branches.Any(b => !(b.Evidence.MaximumResidual <= double.Min(request.IntersectionTolerance, request.PcurveTolerance))))
            return Failure(request, SurfaceIntersectionClassification.NumericalFailure, "surf-intersection-lift-exceeds-tolerance");
        return Complete(request, branches);
    }

    private static SurfaceIntersectionResult Complete(SurfaceIntersectionRequest request, IReadOnlyList<SurfaceIntersectionBranch> branches)
    {
        if (branches.Count == 0) return Failure(request, SurfaceIntersectionClassification.NoIntersection, "surf-intersection-none");

        branches = branches.OrderBy(branch => branch.StableId, StringComparer.Ordinal).ToArray();
        var selected = SelectBranch(branches, request);
        return new(request.SupportA, request.SupportB,
            branches.Count == 1 ? SurfaceIntersectionClassification.SingleCurve : SurfaceIntersectionClassification.MultipleCurves,
            branches, selected, selected is null ? ["surf-intersection-ambiguous"] :
                branches.Count > 1 && branches[0].Curve3D.CertifiedIntersection is not null
                    ? ["surf-intersection-qualified", "surf-branch-selected-by-axial-sign"]
                    : ["surf-intersection-qualified", "surf-branch-selected-by-judgment"]);
    }

    private static IReadOnlyList<SurfaceIntersectionBranch>? PlanePlane(SurfaceIntersectionRequest request)
    {
        var a = request.SurfaceA.Plane!.Value;
        var b = request.SurfaceB.Plane!.Value;
        var na = a.Normal.ToVector();
        var nb = b.Normal.ToVector();
        var direction = na.Cross(nb);
        if (direction.Length <= request.IntersectionTolerance)
        {
            var separation = double.Abs((b.Origin - a.Origin).Dot(na));
            return separation <= request.IntersectionTolerance ? null : [];
        }
        var ca = na.Dot(a.Origin - Point3D.Origin);
        var cb = nb.Dot(b.Origin - Point3D.Origin);
        var pointVector = ((nb.Cross(direction) * ca) + (direction.Cross(na) * cb)) / direction.LengthSquared;
        var origin = Point3D.Origin + pointVector;
        var dir = Direction3D.Create(direction);
        double lo = double.NegativeInfinity, hi = double.PositiveInfinity;
        foreach (var (plane, domain) in new[] { (a, request.DomainA), (b, request.DomainB) })
        {
            var uv = PlaneUv(plane, origin);
            if (!Clip(uv.U, dir.ToVector().Dot(plane.UAxis.ToVector()), domain.UMin, domain.UMax, ref lo, ref hi) ||
                !Clip(uv.V, dir.ToVector().Dot(plane.VAxis.ToVector()), domain.VMin, domain.VMax, ref lo, ref hi)) return [];
        }
        var interval = new ParameterInterval(lo, hi);
        var start = origin + (dir.ToVector() * interval.Start);
        var end = origin + (dir.ToVector() * interval.End);
        var pa = PcurveGeometry.Line(interval, PlaneUv(a, start), PlaneUv(a, end));
        var pb = PcurveGeometry.Line(interval, PlaneUv(b, start), PlaneUv(b, end));
        return [Branch(request, "line", CurveGeometry.FromLine(new Line3Curve(origin, dir)), interval, pa, pb)];
    }

    private static IReadOnlyList<SurfaceIntersectionBranch>? PlaneSpline(SurfaceIntersectionRequest request, bool reverseOutput)
    {
        var plane = request.SurfaceA.Plane!.Value;
        var spline = request.SurfaceB.BSplineSurfaceWithKnots!;
        // Only clamped polynomial edges have the boundary control rows as their exact curves.
        if (spline.IsRational || spline.KnotMultiplicitiesU[0] != spline.DegreeU + 1 ||
            spline.KnotMultiplicitiesU[^1] != spline.DegreeU + 1 || spline.KnotMultiplicitiesV[0] != spline.DegreeV + 1 ||
            spline.KnotMultiplicitiesV[^1] != spline.DegreeV + 1 || request.DomainB.UMin < spline.DomainStartU ||
            request.DomainB.UMax > spline.DomainEndU || request.DomainB.VMin < spline.DomainStartV ||
            request.DomainB.VMax > spline.DomainEndV) return null;

        PcurveGeometry Project(BSpline3Curve curve, ParameterInterval interval)
        {
            var controls = curve.ControlPoints.Select(point => PlaneUv(plane, point))
                .Select(uv => new Point3D(uv.U, uv.V, 0)).ToArray();
            return PcurveGeometry.Polynomial(interval, new(curve.Degree, controls, curve.KnotMultiplicities, curve.KnotValues,
                "UNSPECIFIED", curve.ClosedCurve, false, spline.KnotSpec));
        }
        var original = reverseOutput ? Swap(request) : request;
        var branches = new List<SurfaceIntersectionBranch>();
        foreach (var uIndex in new[] { 0, spline.ControlPoints.Count - 1 }.Distinct())
        {
            var row = spline.ControlPoints[uIndex];
            if (!row.All(point => OnPlane(plane, point, request.IntersectionTolerance))) continue;
            var u = Greville(spline.FullKnotsU, spline.DegreeU, uIndex);
            if (u < request.DomainB.UMin - request.IntersectionTolerance || u > request.DomainB.UMax + request.IntersectionTolerance) continue;
            var curve = new BSpline3Curve(spline.DegreeV, row, spline.KnotMultiplicitiesV, spline.KnotValuesV, "UNSPECIFIED", spline.VClosed, false, spline.KnotSpec);
            var interval = new ParameterInterval(request.DomainB.VMin, request.DomainB.VMax);
            var onSpline = PcurveGeometry.Line(interval, new(u, interval.Start), new(u, interval.End));
            var onPlane = Project(curve, interval);
            branches.Add(reverseOutput
                ? Branch(original, $"iso-u-{u:R}", CurveGeometry.FromBSpline(curve), interval, onSpline, onPlane)
                : Branch(original, $"iso-u-{u:R}", CurveGeometry.FromBSpline(curve), interval, onPlane, onSpline));
        }
        foreach (var vIndex in new[] { 0, spline.ControlPoints[0].Count - 1 }.Distinct())
        {
            var column = spline.ControlPoints.Select(row => row[vIndex]).ToArray();
            if (!column.All(point => OnPlane(plane, point, request.IntersectionTolerance))) continue;
            var v = Greville(spline.FullKnotsV, spline.DegreeV, vIndex);
            if (v < request.DomainB.VMin - request.IntersectionTolerance || v > request.DomainB.VMax + request.IntersectionTolerance) continue;
            var curve = new BSpline3Curve(spline.DegreeU, column, spline.KnotMultiplicitiesU, spline.KnotValuesU, "UNSPECIFIED", spline.UClosed, false, spline.KnotSpec);
            var interval = new ParameterInterval(request.DomainB.UMin, request.DomainB.UMax);
            var onSpline = PcurveGeometry.Line(interval, new(interval.Start, v), new(interval.End, v));
            var onPlane = Project(curve, interval);
            branches.Add(reverseOutput
                ? Branch(original, $"iso-v-{v:R}", CurveGeometry.FromBSpline(curve), interval, onSpline, onPlane)
                : Branch(original, $"iso-v-{v:R}", CurveGeometry.FromBSpline(curve), interval, onPlane, onSpline));
        }
        return branches.GroupBy(branch => branch.StableId, StringComparer.Ordinal).Select(group => group.First()).ToArray();
    }

    private static string? SelectBranch(IReadOnlyList<SurfaceIntersectionBranch> branches, SurfaceIntersectionRequest request)
    {
        if (branches.Count == 1) return branches[0].StableId;
        var seed = request.SeedOnA;
        // Opposite cross-drill branches are separated by the tool's axial sign.
        // Lift the seed first so a different UV seam cannot reverse the decision.
        if (seed is { } uv && branches[0].Curve3D.CertifiedIntersection is { } edge)
        {
            var point = request.SurfaceA.Cylinder!.Value.Evaluate(uv.U, uv.V);
            var axial = (point - edge.Authority.Center).Dot(edge.Authority.Tool.Axis.ToVector());
            if (!double.IsFinite(axial) || double.Abs(axial) <= request.IntersectionTolerance) return null;
            var side = axial > 0 ? CylinderIntersectionBranch.PositiveCutterAxis : CylinderIntersectionBranch.NegativeCutterAxis;
            return branches.Single(b => b.Curve3D.CertifiedIntersection!.Authority.Branch == side).StableId;
        }
        var context = new BranchSelectionContext(branches, seed);
        var candidates = branches.Select((branch, index) => new JudgmentCandidate<BranchSelectionContext>(branch.StableId,
            _ => seed.HasValue,
            c => -DistanceSquared(branch.PcurveOnA.Evaluate(Mid(branch.CurveDomain)), c.Seed!.Value),
            _ => "Multiple branches require a seed/reference boundary.", index)).ToArray();
        var result = new JudgmentEngine<BranchSelectionContext>().Evaluate(context, candidates);
        return result.IsSuccess ? result.Selection!.Value.Candidate.Name : null;
    }

    private static SurfaceIntersectionBranch Branch(SurfaceIntersectionRequest request, string suffix, CurveGeometry curve,
        ParameterInterval interval, PcurveGeometry a, PcurveGeometry b)
    {
        // Measure the actual parameter correspondence, including both endpoints.
        // A small implicit surface residual alone would miss reversed/shifted traces.
        static Point3D Lift(SurfaceGeometry support, SurfaceParameterPoint uv) =>
            support.Plane?.Evaluate(uv.U, uv.V) ?? support.Cylinder?.Evaluate(uv.U, uv.V) ?? support.Cone?.Evaluate(uv.U, uv.V)
            ?? support.Sphere?.Evaluate(uv.U, uv.V) ?? support.Torus?.Evaluate(uv.U, uv.V) ?? support.BSplineSurfaceWithKnots!.Evaluate(uv.U, uv.V);

        double residual = 0;
        for (int i = 0; i <= 64; ++i)
        {
            var t = i == 64 ? interval.End : interval.Start + (interval.End - interval.Start) * i / 64;
            var point = curve.Line3?.Evaluate(t) ?? curve.Circle3?.Evaluate(t)
                ?? curve.Ellipse3?.Evaluate(t) ?? curve.BSpline3!.Value.Evaluate(t);
            residual = double.Max(residual, double.Max((Lift(request.SurfaceA, a.Evaluate(t)) - point).Length,
                (Lift(request.SurfaceB, b.Evaluate(t)) - point).Length));
        }
        return new($"{request.SupportA}|{request.SupportB}|{suffix}", curve, interval, a, b, true, true,
            new(request.IntersectionTolerance, request.PcurveTolerance, residual, 65, "sampled-dual-lift"));
    }

    private static bool Clip(double origin, double slope, double min, double max, ref double lo, ref double hi)
    {
        if (slope == 0) return origin >= min && origin <= max;
        var a = (min - origin) / slope;
        var b = (max - origin) / slope;
        lo = double.Max(lo, double.Min(a, b));
        hi = double.Min(hi, double.Max(a, b));
        return hi > lo;
    }

    private static SurfaceIntersectionRequest Swap(SurfaceIntersectionRequest r)
        => new(r.SupportB, r.SurfaceB, r.DomainB, r.SupportA, r.SurfaceA, r.DomainA, r.IntersectionTolerance, r.PcurveTolerance, r.SeedOnA);
    private static SurfaceIntersectionResult Failure(SurfaceIntersectionRequest r, SurfaceIntersectionClassification c, string d)
        => new(r.SupportA, r.SupportB, c, [], null, [d]);
    private static bool OnPlane(PlaneSurface plane, Point3D point, double tolerance)
        => double.Abs((point - plane.Origin).Dot(plane.Normal.ToVector())) <= tolerance;
    private static SurfaceParameterPoint PlaneUv(PlaneSurface plane, Point3D point)
    {
        var delta = point - plane.Origin;
        return new(delta.Dot(plane.UAxis.ToVector()), delta.Dot(plane.VAxis.ToVector()));
    }
    private static double Greville(IReadOnlyList<double> knots, int degree, int index)
        => Enumerable.Range(1, degree).Average(offset => knots[index + offset]);
    private static double Mid(ParameterInterval interval) => (interval.Start + interval.End) * .5d;
    private static double DistanceSquared(SurfaceParameterPoint a, SurfaceParameterPoint b)
        => ((a.U - b.U) * (a.U - b.U)) + ((a.V - b.V) * (a.V - b.V));
    private sealed record BranchSelectionContext(IReadOnlyList<SurfaceIntersectionBranch> Branches, SurfaceParameterPoint? Seed);
}
