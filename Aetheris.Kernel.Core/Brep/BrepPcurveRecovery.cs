using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep;

public sealed record BrepPcurveRecoveryResult(bool IsSuccess, int Count, double MaximumResidual, IReadOnlyList<BrepPcurveRecoveryDiagnostic> Diagnostics);
public sealed record BrepPcurveRecoveryDiagnostic(string Code, string Message, string? Entity = null);

/// <summary>Builds deterministic face-local pcurves from edge and support geometry.</summary>
public static class BrepPcurveRecovery
{
    /// <summary>Tag on qualifications accepted at the source's measured gap rather than the policy tolerance.</summary>
    public const string SourceTolerantMethod = "SourceTolerant";
    /// <summary>
    /// The largest curve-surface gap accepted as a tolerant edge when a file declares a tighter distance accuracy,
    /// or none: 10 µm. Writers whose modellers keep per-edge tolerances routinely leave sub-micron gaps; a file's
    /// global accuracy is not a promise about every edge, and declaring one must not make a file read worse
    /// than declaring nothing. Gaps are measured and recorded, never closed.
    /// </summary>
    public const double TolerantGapFloorMillimetres = 0.01d;
    /// <summary>
    /// The largest gap any single imported edge may carry beyond what its file declares: 0.1 mm, and at most
    /// <see cref="TolerantGapEdgeFraction"/> of the edge's own length. One loose edge is a fact about that edge:
    /// it keeps its own measured tolerance, and every other edge is still held to the requested one.
    /// </summary>
    public const double TolerantGapCeilingMillimetres = 0.1d;
    public const double TolerantGapEdgeFraction = 0.01d;

    /// <summary>The gap an imported trim was measured and kept at, up to the ceiling; zero for a trim that fits.</summary>
    internal static double MeasuredAllowance(CoedgePcurveBinding trim) =>
        trim.Qualification is { } q && q.RecoveryMethod.StartsWith(SourceTolerantMethod + ":", StringComparison.Ordinal)
        && double.IsFinite(q.QualificationToleranceMillimetres)
            ? double.Min(q.QualificationToleranceMillimetres, TolerantGapCeilingMillimetres) : 0d;

    /// <param name="sourceTolerance">When set, an imported edge whose 3D curve lies off its surface by more than
    /// <paramref name="tolerance"/> but no more than this is accepted as a tolerant edge: its pcurve is kept, its
    /// measured gap becomes its qualification tolerance, and nothing is repaired.</param>
    /// <summary>One coedge's recovery: a refusal, a trace to bind, and the residual it counts with.</summary>
    private readonly record struct Outcome(BrepPcurveRecoveryDiagnostic? Diagnostic, CoedgePcurveBinding? Binding, double? Residual);

    public static BrepPcurveRecoveryResult Populate(TopologyModel topology, BrepGeometryStore geometry, BrepBindingModel bindings,
        double tolerance = 1e-5, int sampleCount = 129, double? sourceTolerance = null)
        => Populate(topology, geometry, bindings, tolerance, sampleCount, sourceTolerance, preferExactNativeTrims: sourceTolerance is null);

    internal static BrepPcurveRecoveryResult Populate(TopologyModel topology, BrepGeometryStore geometry, BrepBindingModel bindings,
        double tolerance, int sampleCount, double? sourceTolerance, bool preferExactNativeTrims)
    {
        // Every coedge's trace depends on its own face and edge alone: they are built concurrently against the bindings
        // as they stand, and the outcomes are taken in face order, so the result is what one pass in that order gives.
        var uses = new List<(Face Face, FaceGeometryBinding FaceBinding, SurfaceGeometry Surface, Coedge Coedge)>();
        foreach (var face in topology.Faces.OrderBy(item => item.Id.Value))
        {
            if (!bindings.TryGetFaceBinding(face.Id, out var faceBinding) || !geometry.TryGetSurface(faceBinding.SurfaceGeometryId, out var surface) || surface is null)
                continue;
            foreach (var coedge in face.LoopIds.Select(topology.GetLoop).SelectMany(loop => loop.CoedgeIds.Select(topology.GetCoedge)))
                uses.Add((face, faceBinding, surface, coedge));
        }
        var outcomes = Execution.KernelParallel.Map(uses, use => Recover(use.Face, use.FaceBinding, use.Surface, use.Coedge));
        var diagnostics = new List<BrepPcurveRecoveryDiagnostic>();
        var count = 0;
        var maximum = 0d;
        foreach (var outcome in outcomes)
        {
            if (outcome.Diagnostic is { } diagnostic) diagnostics.Add(diagnostic);
            if (outcome.Binding is { } binding) bindings.AddPcurveBinding(binding);
            if (outcome.Residual is { } residual) { maximum = double.Max(maximum, residual); count++; }
        }
        return new(diagnostics.Count == 0, count, maximum, diagnostics);

        Outcome Recover(Face face, FaceGeometryBinding faceBinding, SurfaceGeometry surface, Coedge coedge)
        {
            static Outcome Fail(BrepPcurveRecoveryDiagnostic diagnostic) => new(diagnostic, null, null);
            if (!bindings.TryGetEdgeBinding(coedge.EdgeId, out var edgeBinding) || !geometry.TryGetCurve(edgeBinding.CurveGeometryId, out var curve) || curve is null
                || edgeBinding.TrimInterval is not { } interval)
            {
                return Fail(new("surf-pcurve-invalid", $"Coedge {coedge.Id.Value} has no bounded 3D edge curve.", coedge.Id.Value.ToString()));
            }
            var qualificationTolerance = ResolveQualificationTolerance(surface, curve, tolerance);
            if (bindings.TryGetPcurveBinding(coedge.Id, out var retained))
            {
                var residual = retained.SameSense && BrepPcurveLiftBounds.TryAnalyticBound(surface, curve, retained.Pcurve, interval, out var retainedBound)
                    && retainedBound <= qualificationTolerance
                    ? retainedBound : MaximumResidual(surface, curve, retained.Pcurve, interval, sampleCount, retained.SameSense);
                var inconsistent = retained.FaceId != face.Id || retained.SurfaceGeometryId != faceBinding.SurfaceGeometryId
                    || residual > double.Max(qualificationTolerance, retained.Qualification?.QualificationToleranceMillimetres ?? 0d);
                return new(inconsistent ? new("surf-pcurve-invalid", "Retained pcurve has inconsistent ownership or geometry.", coedge.Id.Value.ToString()) : null, null, residual);
            }
            (PcurveGeometry? Pcurve, double MaximumResidual, string? Diagnostic) built;
            var tolerant = false;
            try
            {
                built = Build(surface, curve, interval, qualificationTolerance, sampleCount, preferExactNativeTrims);
                // Measure, record, don't repair: the gap is the source's, within what it declared.
                if (built.Pcurve is null && sourceTolerance is { } declared
                    && EdgeBudget(curve, interval, declared) is var limit && limit > qualificationTolerance
                    && MeasuredGap(surface, curve, interval) is { } gap && gap <= limit)
                {
                    // Fit to this edge's own gap, not to the budget: a looser fit would record its own error as the source's.
                    var cap = double.Min(limit, double.Max(qualificationTolerance, gap + 0.05d * double.Max(gap, tolerance)));
                    var retry = Build(surface, curve, interval, cap, sampleCount, preferExactNativeTrims);
                    // A looser fit must still be a trace on the surface: on a B-spline support it may not
                    // wander outside the parameter domain.
                    if (retry.Pcurve is not null && WithinDomain(surface, retry.Pcurve))
                    { built = retry; tolerant = true; qualificationTolerance = cap; }
                    else
                    {
                        var reason = retry.Diagnostic ?? "The fitted trace leaves its surface domain.";
                        built = (null, retry.MaximumResidual, $"Source tolerance {cap:R} mm: {reason}");
                    }
                }
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
            {
                return Fail(new("surf-pcurve-invalid",
                    $"Face {face.Id.Value}, edge {coedge.EdgeId.Value}, {surface.Kind}: {exception.Message}",
                    coedge.Id.Value.ToString()));
            }
            if (built.Pcurve is null)
            {
                var faceLabel = faceBinding.SourceStepEntityId is { } stepFace ? $"STEP face #{stepFace}" : $"face {face.Id.Value}";
                var edgeLabel = edgeBinding.SourceStepEntityId is { } stepEdge ? $"STEP edge #{stepEdge}" : $"edge {coedge.EdgeId.Value}";
                return Fail(new("surf-pcurve-invalid",
                    $"{faceLabel}, {edgeLabel}: {built.Diagnostic ?? "Pcurve construction failed."}", coedge.Id.Value.ToString()));
            }
            var boundaryBounded = BrepPcurveLiftBounds.TryBoundaryBound(surface, curve, built.Pcurve, interval, out var bound)
                && bound <= qualificationTolerance;
            var analyticBound = double.PositiveInfinity;
            var analyticBounded = !boundaryBounded
                && BrepPcurveLiftBounds.TryAnalyticBound(surface, curve, built.Pcurve, interval, out analyticBound)
                && analyticBound <= qualificationTolerance;
            if (analyticBounded) { boundaryBounded = true; bound = analyticBound; }
            var liftSamples = boundaryBounded ? 0 : surface.BSplineSurfaceWithKnots is null ? 1025 : 8193;
            var liftResidual = boundaryBounded ? bound : MaximumResidual(surface, curve, built.Pcurve, interval, liftSamples);
            // An exact construction (a plane's projection) always yields a trace; the edge's own gap to the
            // surface is then its lift residual, admitted as tolerant within the source budget, never closed.
            if (!tolerant && double.IsFinite(liftResidual) && liftResidual > qualificationTolerance
                && sourceTolerance is { } declaredBudget && EdgeBudget(curve, interval, declaredBudget) is var budget
                && budget > qualificationTolerance && liftResidual <= budget
                && WithinDomain(surface, built.Pcurve))
            {
                tolerant = true;
                qualificationTolerance = budget;
            }
            if (!double.IsFinite(liftResidual) || liftResidual > qualificationTolerance)
            {
                return Fail(new("surf-pcurve-invalid",
                    $"Face {face.Id.Value}, edge {coedge.EdgeId.Value}, {surface.Kind}: lifted pcurve residual {liftResidual:R} mm exceeds {qualificationTolerance:R} mm over {liftSamples} samples.",
                    coedge.Id.Value.ToString()));
            }
            var exactPlanarProjection = surface.Plane is not null
                && (curve.Kind is CurveGeometryKind.Line3 or CurveGeometryKind.Circle3 or CurveGeometryKind.Ellipse3 || curve.BSpline3 is not null);
            var origin = exactPlanarProjection ? PcurveBindingOrigin.DerivedAnalytic
                : surface.BSplineSurfaceWithKnots is null ? PcurveBindingOrigin.RecoveredAnalytic : PcurveBindingOrigin.RecoveredSpline;
            // A tolerant edge is qualified at its measured gap (with a little headroom), not at the cap.
            var bindingTolerance = tolerant ? double.Min(qualificationTolerance, double.Max(tolerance, liftResidual * 1.01d)) : qualificationTolerance;
            return new(null, new CoedgePcurveBinding(coedge.Id, face.Id, faceBinding.SurfaceGeometryId, built.Pcurve,
                Qualification: new(origin, liftResidual, bindingTolerance, liftSamples,
                    tolerant ? $"{SourceTolerantMethod}:{built.Pcurve.Kind}" : analyticBounded ? "AnalyticClosedForm" : boundaryBounded ? "BezierBoundaryControlHull" : built.Pcurve.Kind.ToString(), surface.Kind.ToString())), liftResidual);
        }
    }

    /// <summary>What one edge may be off its surface: the source's declaration, or a small fraction of the edge itself.</summary>
    private static double EdgeBudget(CurveGeometry curve, ParameterInterval interval, double declared)
    {
        var points = Enumerable.Range(0, 65).Select(i => EvaluateCurve(curve, interval.Start + (interval.End - interval.Start) * i / 64d)).ToArray();
        var length = points.Zip(points.Skip(1), (a, b) => (b - a).Length).Sum();
        return double.Max(declared, double.Min(TolerantGapCeilingMillimetres, TolerantGapEdgeFraction * length));
    }

    /// <summary>The largest sampled distance from the edge to its surface, or null where the surface offers no distance.</summary>
    private static double? MeasuredGap(SurfaceGeometry surface, CurveGeometry curve, ParameterInterval interval)
    {
        var maximum = 0d;
        SurfaceParameterPoint? seed = null;
        for (var index = 0; index <= 256; index++)
        {
            var point = EvaluateCurve(curve, interval.Start + (interval.End - interval.Start) * index / 256d);
            double distance;
            if (surface.BSplineSurfaceWithKnots is { } spline)
            {
                var foot = ProjectSplinePoint(spline, point, seed, 0d);
                (distance, seed) = (foot.Residual, foot.Uv);
            }
            else
            {
                distance = BrepExportPreflight.SurfaceDeviation(surface, point, out var supported);
                if (!supported) return null;
            }
            if (!double.IsFinite(distance)) return null;
            maximum = double.Max(maximum, distance);
        }
        return maximum;
    }

    /// <summary>
    /// The pcurve of an edge on its support, running at the edge's parameter, built as a missing pcurve is
    /// built and proved the same way (its lift stays within <paramref name="tolerance"/> of the edge), or null.
    /// </summary>
    internal static PcurveGeometry? TryBuildAtEdgeParameter(SurfaceGeometry surface, CurveGeometry curve, ParameterInterval interval, double tolerance)
    {
        try
        {
            var built = Build(surface, curve, interval, tolerance, 129);
            if (built.Pcurve is null) return null;
            var samples = surface.BSplineSurfaceWithKnots is null ? 1025 : 8193;
            return MaximumResidual(surface, curve, built.Pcurve, interval, samples) <= tolerance ? built.Pcurve : null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool WithinDomain(SurfaceGeometry surface, PcurveGeometry pcurve)
    {
        if (surface.BSplineSurfaceWithKnots is not { } spline) return true;
        const double slack = 1e-9;
        return Enumerable.Range(0, 257).Select(i => pcurve.Evaluate(pcurve.Domain.Start + (pcurve.Domain.End - pcurve.Domain.Start) * i / 256d))
            .All(uv => double.IsFinite(uv.U) && double.IsFinite(uv.V)
                && uv.U >= spline.DomainStartU - slack && uv.U <= spline.DomainEndU + slack
                && uv.V >= spline.DomainStartV - slack && uv.V <= spline.DomainEndV + slack);
    }

    private static double ResolveQualificationTolerance(SurfaceGeometry surface, CurveGeometry curve, double baseTolerance)
    {
        var curveRecovery = curve.RecoveryProvenance;
        var surfaceRecovery = surface.RecoveryProvenance;
        if (curveRecovery is null && surfaceRecovery is null) return baseTolerance;
        var budget = double.Min(curveRecovery?.RecoveryToleranceMillimetres ?? double.PositiveInfinity,
            surfaceRecovery?.RecoveryToleranceMillimetres ?? double.PositiveInfinity);
        var observed = (curveRecovery?.MeasuredMaxDeviationMillimetres ?? 0d)
            + (surfaceRecovery?.MeasuredMaxDeviationMillimetres ?? 0d);
        return double.Min(budget, double.Max(baseTolerance, baseTolerance + observed * 1.25d));
    }

    private static (PcurveGeometry? Pcurve, double MaximumResidual, string? Diagnostic) Build(
        SurfaceGeometry surface, CurveGeometry curve, ParameterInterval interval, double tolerance, int samples,
        bool preferExactNativeTrims = false)
    {
        if (TryBuildIsoParametricPcurve(surface, curve, interval, preferExactNativeTrims) is { } exact)
            return (exact, 0d, null);
        if (surface.Plane is { } plane)
        {
            var start = PlaneUv(plane, EvaluateCurve(curve, interval.Start));
            var end = PlaneUv(plane, EvaluateCurve(curve, interval.End));
            if (curve.Kind == CurveGeometryKind.Line3) return (PcurveGeometry.Line(interval, start, end), 0d, null);
            // Imported planar ellipses already have a qualified sampled representation.
            // Keep their canonical interchange stable while using the analytic trace for native trims.
            var conicCenter = curve.Circle3?.Center ?? (preferExactNativeTrims ? curve.Ellipse3?.Center : null);
            if (conicCenter is { } center3)
            {
                var center = PlaneUv(plane, center3);
                var cosinePoint = PlaneUv(plane, EvaluateCurve(curve, 0d));
                var sinePoint = PlaneUv(plane, EvaluateCurve(curve, double.Pi / 2d));
                return (PcurveGeometry.Ellipse(interval, center,
                    new(cosinePoint.U - center.U, cosinePoint.V - center.V),
                    new(sinePoint.U - center.U, sinePoint.V - center.V)), 0d, null);
            }
            if (curve.BSpline3 is { } polynomial)
            {
                // Affine projection commutes with B-spline evaluation. The hull bound
                // certifies the whole 3D curve lies on this support, without fitting.
                var bound = polynomial.ControlPoints.Max(p => double.Abs((p - plane.Origin).Dot(plane.Normal.ToVector())));
                if (bound > tolerance) return (null, bound, "Polynomial edge control hull is not on the planar support.");
                var controls = polynomial.ControlPoints.Select(p => { var uv = PlaneUv(plane, p); return new Point3D(uv.U, uv.V, 0); }).ToArray();
                var uvCurve = new BSpline3Curve(polynomial.Degree, controls, polynomial.KnotMultiplicities, polynomial.KnotValues,
                    polynomial.CurveForm, polynomial.ClosedCurve, polynomial.SelfIntersect, polynomial.KnotSpec);
                return (PcurveGeometry.Polynomial(interval, uvCurve), bound, null);
            }
            var lineCandidate = PcurveGeometry.Line(interval, start, end);
            var lineResidual = MaximumResidual(surface, curve, lineCandidate, interval, 67);
            if (lineResidual <= tolerance) return (lineCandidate, lineResidual, null);
            const int denseSamples = 4097;
            return (PcurveGeometry.Polyline(interval, Sample(interval, denseSamples, t => PlaneUv(plane, EvaluateCurve(curve, t)))), 0d, null);
        }
        if (surface.Cylinder is { } cylinder)
            return BuildPeriodicAnalytic(surface, curve, interval, tolerance, point => CylinderUv(cylinder, point));
        if (surface.Cone is { } cone)
        {
            // A cone apex has no unique U coordinate. For a straight generator,
            // borrow its one-sided interior angle instead of fitting atan2(0,0).
            // The independent lift check still proves the complete admitted edge.
            if (curve.Line3 is { } generator)
            {
                var a = generator.Evaluate(interval.Start);
                var b = generator.Evaluate(interval.End);
                if ((a - cone.Apex).Length <= tolerance || (b - cone.Apex).Length <= tolerance)
                {
                    var interior = ConeUv(cone, generator.Evaluate((interval.Start + interval.End) / 2));
                    var start = ConeUv(cone, a) with { U = interior.U };
                    var end = ConeUv(cone, b) with { U = interior.U };
                    var candidate = PcurveGeometry.Line(interval, start, end);
                    var residual = MaximumResidual(surface, curve, candidate, interval, 1025);
                    if (residual <= tolerance) return (candidate, residual, null);
                }
            }
            return BuildPeriodicAnalytic(surface, curve, interval, tolerance, point => ConeUv(cone, point),
                singular: point => (point - cone.Apex).Length <= 1e-9 * double.Max(1d, (EvaluateCurve(curve, interval.Start) - cone.Apex).Length));
        }
        if (surface.Sphere is { } sphere)
            return BuildPeriodicAnalytic(surface, curve, interval, tolerance, point => SphereUv(sphere, point),
                singular: point => (point - sphere.Center - sphere.Axis.ToVector() * (point - sphere.Center).Dot(sphere.Axis.ToVector())).Length <= 1e-9 * sphere.Radius);
        if (surface.Ellipsoid is { } ellipsoid)
            return BuildPeriodicAnalytic(surface, curve, interval, tolerance,
                point => EllipsoidUv(ellipsoid.UnitCoordinates(point)),
                singular: point => ellipsoid.UnitCoordinates(point) is var unit && double.Hypot(unit.X, unit.Y) <= 1e-9);
        if (surface.Torus is { } torus)
            return BuildPeriodicAnalytic(surface, curve, interval, tolerance, point => TorusUv(torus, point), unwrapV: true);
        if (surface.BSplineSurfaceWithKnots is not { } spline)
            return (null, double.PositiveInfinity, $"Surface family {surface.Kind} is outside the qualified pcurve matrix.");

        var startInverse = ProjectSplinePoint(spline, EvaluateCurve(curve, interval.Start), null, tolerance);
        var endInverse = ProjectSplinePoint(spline, EvaluateCurve(curve, interval.End), startInverse.Success ? startInverse.Uv : null, tolerance);
        if (startInverse.Success && endInverse.Success)
        {
            var lineCandidate = PcurveGeometry.Line(interval, startInverse.Uv, endInverse.Uv);
            var lineResidual = MaximumResidual(surface, curve, lineCandidate, interval, 67);
            if (lineResidual <= tolerance) return (lineCandidate, lineResidual, null);
        }

        var nearestFailedProjection = double.PositiveInfinity;
        var bestLiftResidual = double.PositiveInfinity;
        for (var inverseSamples = 129; inverseSamples <= 4097; inverseSamples = (inverseSamples - 1) * 2 + 1)
        {
            var uv = new List<SurfaceParameterPoint>(inverseSamples);
            SurfaceParameterPoint? seed = null;
            var inversionFailed = false;
            for (var index = 0; index < inverseSamples; index++)
            {
                var t = interval.Start + ((interval.End - interval.Start) * index / (inverseSamples - 1d));
                var inverse = ProjectSplinePoint(spline, EvaluateCurve(curve, t), seed, tolerance);
                if (!inverse.Success)
                {
                    nearestFailedProjection = double.Min(nearestFailedProjection, inverse.Residual);
                    inversionFailed = true;
                    break;
                }
                seed = inverse.Uv;
                uv.Add(inverse.Uv);
            }
            if (inversionFailed) continue;
            var candidate = PcurveGeometry.Polyline(interval, uv);
            var residual = MaximumResidual(surface, curve, candidate, interval, (inverseSamples - 1) * 2 + 1);
            bestLiftResidual = double.Min(bestLiftResidual, residual);
            if (residual <= tolerance) return (candidate, residual, null);
        }
        var detail = double.IsFinite(bestLiftResidual)
            ? $"best complete sampled lift residual {bestLiftResidual:R} mm"
            : $"a sampled inverse missed the surface by {nearestFailedProjection:R} mm";
        return (null, double.Min(bestLiftResidual, nearestFailedProjection),
            $"Spline pcurve refinement exceeded 4097 samples at tolerance {tolerance:R} mm: {detail}.");
    }

    internal static (bool Success, SurfaceParameterPoint Uv, double Residual) ProjectSplinePoint(BSplineSurfaceWithKnots spline, Point3D target, SurfaceParameterPoint? prior, double tolerance)
    {
        // Intersection traces are parameter-continuous, so the preceding inverse is
        // the deterministic seed after the first sample. Avoiding a fresh global grid
        // search at every dense qualification point keeps high-accuracy pcurves bounded.
        var best = prior ?? GridSeed(spline, target);
        var startU = spline.DomainStartU; var endU = spline.DomainEndU;
        var startV = spline.DomainStartV; var endV = spline.DomainEndV;
        var hu = double.Max((endU - startU) * 1e-4d, 1e-7d);
        var hv = double.Max((endV - startV) * 1e-4d, 1e-7d);
        var point = spline.Evaluate(best.U, best.V);
        var residual = point - target;
        var distanceSquared = residual.LengthSquared;
        var stationary = false;
        for (var iteration = 0; iteration < 32; iteration++)
        {
            if (double.Sqrt(distanceSquared) <= 1e-8d) return (true, best, double.Sqrt(distanceSquared));
            var uLow = double.Max(best.U - hu, startU);
            var uHigh = double.Min(best.U + hu, endU);
            var vLow = double.Max(best.V - hv, startV);
            var vHigh = double.Min(best.V + hv, endV);
            // These are parameter spans, not model-space distances. Avoid the
            // Vector3D division operator's world-space near-zero threshold.
            if (uHigh - uLow <= 1e-15d || vHigh - vLow <= 1e-15d) break;
            var du = (spline.Evaluate(uHigh, best.V) - spline.Evaluate(uLow, best.V)) * (1d / (uHigh - uLow));
            var dv = (spline.Evaluate(best.U, vHigh) - spline.Evaluate(best.U, vLow)) * (1d / (vHigh - vLow));
            var a = du.Dot(du); var b = du.Dot(dv); var c = dv.Dot(dv);
            var r1 = du.Dot(residual); var r2 = dv.Dot(residual);
            var determinant = (a * c) - (b * b);
            if (double.Abs(determinant) <= 1e-18d) break;
            var deltaU = ((c * r1) - (b * r2)) / determinant;
            var deltaV = ((a * r2) - (b * r1)) / determinant;
            // Trimming curves very often run along the domain boundary, where the closest point
            // is a constrained minimum. A parameter held at its bound by the descent direction
            // (r1 or r2 is the half-gradient) is fixed there, and the step is solved in the other.
            var holdU = (best.U <= startU && r1 > 0d) || (best.U >= endU && r1 < 0d);
            var holdV = (best.V <= startV && r2 > 0d) || (best.V >= endV && r2 < 0d);
            if (holdU && holdV) { stationary = true; break; }
            if (holdU) { deltaU = 0d; deltaV = r2 / c; }
            else if (holdV) { deltaV = 0d; deltaU = r1 / a; }
            // A target off the surface (a tolerant gap, or any trace between samples) has no
            // zero-distance foot point; the Gauss-Newton step shrinks to nothing at the closest
            // point instead. A full step that moves the surface point by under 1e-12 mm, or one
            // under 1e-9 mm that no longer descends (the finite-difference tangents' floor), is
            // the foot point: the distance it leaves is second order in that step.
            var stepLength = ((du * deltaU) + (dv * deltaV)).Length;
            if (stepLength <= 1e-12d) { stationary = true; break; }
            var accepted = false;
            for (var damping = 1d; damping >= 1d / 64d; damping *= .5d)
            {
                var candidate = new SurfaceParameterPoint(
                    System.Math.Clamp(best.U - (deltaU * damping), startU, endU),
                    System.Math.Clamp(best.V - (deltaV * damping), startV, endV));
                if (candidate == best) continue;
                var candidateResidual = spline.Evaluate(candidate.U, candidate.V) - target;
                var candidateDistance = candidateResidual.LengthSquared;
                if (candidateDistance >= distanceSquared) continue;
                best = candidate; residual = candidateResidual; distanceSquared = candidateDistance; accepted = true; break;
            }
            if (!accepted) { stationary = stepLength <= 1e-9d; break; }
        }
        // Anything not shown stationary (a degenerate normal equation, descent that stalls far
        // from a foot point, the iteration bound) gets the deterministic bounded pattern search,
        // and so does a stationary point that misses the tolerance: a seed carried from the
        // previous sample can settle in a local minimum the coarse pattern steps escape.
        if (!stationary || distanceSquared > tolerance * tolerance)
        {
            var stepU = (endU - startU) / 32d;
            var stepV = (endV - startV) / 32d;
            for (var iteration = 0; iteration < 64 && (stepU > 1e-13d || stepV > 1e-13d); iteration++)
            {
                var improved = false;
                for (var offsetU = -1; offsetU <= 1; offsetU++) for (var offsetV = -1; offsetV <= 1; offsetV++)
                {
                    if (offsetU == 0 && offsetV == 0) continue;
                    var candidate = new SurfaceParameterPoint(
                        System.Math.Clamp(best.U + (offsetU * stepU), startU, endU),
                        System.Math.Clamp(best.V + (offsetV * stepV), startV, endV));
                    if (candidate == best) continue;
                    var distance = (spline.Evaluate(candidate.U, candidate.V) - target).LengthSquared;
                    if (distance >= distanceSquared) continue;
                    best = candidate; distanceSquared = distance; improved = true;
                }
                if (!improved) { stepU *= .5d; stepV *= .5d; }
            }
        }
        var finalResidual = double.Sqrt(distanceSquared);
        return (finalResidual <= tolerance, best, finalResidual);
    }

    private static SurfaceParameterPoint GridSeed(BSplineSurfaceWithKnots spline, Point3D target)
    {
        // BUILD-PERF-M2: the seed samples depend only on the surface, so they are evaluated once per
        // surface and scanned per target. Same samples, same order, same strict comparison: the
        // result is identical to evaluating them for every target (which was ~9300 surface
        // evaluations per seed and dominated spline-tube imports).
        // The first grid sample wins every tie. An exact hit cannot be
        // improved, and many trims start at the lower parameter corner.
        var corner = new SurfaceParameterPoint(spline.DomainStartU, spline.DomainStartV);
        if (spline.Evaluate(corner.U, corner.V) == target) return corner;
        var samples = SeedSamples.GetValue(spline, BuildSeedSamples);
        var best = corner;
        var distance = double.PositiveInfinity;
        for (var i = 0; i < samples.Length; i++)
        {
            var d = (samples[i].Point - target).LengthSquared;
            if (d < distance) { distance = d; best = samples[i].Uv; }
        }
        return best;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BSplineSurfaceWithKnots, (SurfaceParameterPoint Uv, Point3D Point)[]> SeedSamples = new();

    private static (SurfaceParameterPoint Uv, Point3D Point)[] BuildSeedSamples(BSplineSurfaceWithKnots spline)
    {
        const int divisions = 32;
        // Trim endpoints commonly lie on a support-domain boundary. A narrow patch can
        // be missed by a two-dimensional grid even when its boundary is easy to sample.
        const int boundaryDivisions = 2048;
        var samples = new (SurfaceParameterPoint, Point3D)[((divisions + 1) * (divisions + 1)) + (4 * (boundaryDivisions + 1))];
        var next = 0;
        for (var i = 0; i <= divisions; i++) for (var j = 0; j <= divisions; j++)
        {
            var u = spline.DomainStartU + ((spline.DomainEndU - spline.DomainStartU) * i / divisions);
            var v = spline.DomainStartV + ((spline.DomainEndV - spline.DomainStartV) * j / divisions);
            Add(u, v);
        }
        for (var i = 0; i <= boundaryDivisions; i++)
        {
            var u = spline.DomainStartU + (spline.DomainEndU - spline.DomainStartU) * i / boundaryDivisions;
            var v = spline.DomainStartV + (spline.DomainEndV - spline.DomainStartV) * i / boundaryDivisions;
            Add(u, spline.DomainStartV);
            Add(u, spline.DomainEndV);
            Add(spline.DomainStartU, v);
            Add(spline.DomainEndU, v);
        }
        return samples;

        void Add(double u, double v) => samples[next++] = (new SurfaceParameterPoint(u, v), spline.Evaluate(u, v));
    }

    private static Point3D EvaluateCurve(CurveGeometry curve, double parameter) => curve.Kind switch
    {
        CurveGeometryKind.Line3 => curve.Line3!.Value.Evaluate(parameter),
        CurveGeometryKind.Circle3 => curve.Circle3!.Value.Evaluate(parameter),
        CurveGeometryKind.BSpline3 => curve.BSpline3!.Value.Evaluate(parameter),
        CurveGeometryKind.Ellipse3 => curve.Ellipse3!.Value.Evaluate(parameter),
        CurveGeometryKind.Hyperbola3 => curve.Hyperbola3!.Value.Evaluate(parameter),
        _ => throw new NotSupportedException($"Curve family {curve.Kind} is outside the qualified pcurve matrix.")
    };
    private static SurfaceParameterPoint PlaneUv(PlaneSurface plane, Point3D point)
    {
        var d = point - plane.Origin;
        return new(d.Dot(plane.UAxis.ToVector()), d.Dot(plane.VAxis.ToVector()));
    }
    private static SurfaceParameterPoint CylinderUv(CylinderSurface cylinder, Point3D point)
    {
        var d = point - cylinder.Origin;
        return new(double.Atan2(d.Dot(cylinder.YAxis.ToVector()), d.Dot(cylinder.XAxis.ToVector())), d.Dot(cylinder.Axis.ToVector()));
    }
    private static SurfaceParameterPoint ConeUv(ConeSurface cone, Point3D point)
    {
        var fromApex = point - cone.Apex;
        var axis = cone.Axis.ToVector();
        var xAxis = cone.SampledXAxisOrFrame().ToVector();
        var yAxis = Direction3D.Create(axis.Cross(xAxis)).ToVector();
        return new(double.Atan2(fromApex.Dot(yAxis), fromApex.Dot(xAxis)), fromApex.Dot(axis));
    }
    private static SurfaceParameterPoint SphereUv(SphereSurface sphere, Point3D point)
    {
        var d = point - sphere.Center;
        var axial = d.Dot(sphere.Axis.ToVector());
        return new(double.Atan2(d.Dot(sphere.YAxis.ToVector()), d.Dot(sphere.XAxis.ToVector())),
            double.Atan2(axial, double.Sqrt(double.Max(0d, d.LengthSquared - axial * axial))));
    }
    private static SurfaceParameterPoint TorusUv(TorusSurface torus, Point3D point)
    {
        var d = point - torus.Center;
        var x = d.Dot(torus.XAxis.ToVector());
        var y = d.Dot(torus.YAxis.ToVector());
        var axial = d.Dot(torus.Axis.ToVector());
        return new(double.Atan2(y, x), double.Atan2(axial, double.Sqrt(x * x + y * y) - torus.MajorRadius));
    }
    private static SurfaceParameterPoint EllipsoidUv(Vector3D unit)
        => new(double.Atan2(unit.Y, unit.X), double.Atan2(unit.Z, double.Hypot(unit.X, unit.Y)));

    // Recognize analytic isoparametric edges before the general inverse/fit path.
    // Geometry identities, rather than the import tolerance, establish this case.
    // Populate still independently validates the lifted curve over its full span.
    internal static PcurveGeometry? TryBuildIsoParametricPcurve(
        SurfaceGeometry surface, CurveGeometry curve, ParameterInterval interval, bool preferExactNativeTrims = true)
    {
        const double angularRoundoff = 1e-12d;
        var span = interval.End - interval.Start;
        if (surface.Cylinder is { } cylinder)
        {
            var axis = cylinder.Axis.ToVector();
            var epsilon = 1e-12d * double.Max(1d, cylinder.Radius);
            if (curve.Line3 is { } generator
                && generator.Direction.ToVector().Cross(axis).Length <= angularRoundoff)
            {
                var offset = generator.Origin - cylinder.Origin;
                if (double.Abs((offset - axis * offset.Dot(axis)).Length - cylinder.Radius) > epsilon) return null;
                var start = CylinderUv(cylinder, generator.Evaluate(interval.Start));
                return PcurveGeometry.Line(interval, start,
                    new(start.U, start.V + span * generator.Direction.ToVector().Dot(axis)));
            }
            if (curve.Circle3 is { } ring && ring.Normal.ToVector().Cross(axis).Length <= angularRoundoff)
            {
                var offset = ring.Center - cylinder.Origin;
                if ((offset - axis * offset.Dot(axis)).Length > epsilon
                    || double.Abs(ring.Radius - cylinder.Radius) > epsilon) return null;
                var start = CylinderUv(cylinder, ring.Evaluate(interval.Start));
                return PcurveGeometry.Line(interval, start,
                    new(start.U + span * double.CopySign(1d, ring.Normal.ToVector().Dot(axis)), start.V));
            }
        }
        if (preferExactNativeTrims && surface.Cone is { } cone)
        {
            var axis = cone.Axis.ToVector();
            var reference = cone.ReferenceAxis.ToVector();
            var x = Direction3D.Create(reference - axis * reference.Dot(axis)).ToVector();
            var y = axis.Cross(x);
            double Azimuth(Point3D point)
            {
                var radial = point - cone.Apex;
                return double.Atan2(radial.Dot(y), radial.Dot(x));
            }
            if (curve.Line3 is { } generator)
            {
                var a = generator.Evaluate(interval.Start);
                var b = generator.Evaluate(interval.End);
                var aStation = cone.AxialParameterFromPoint(a);
                var bStation = cone.AxialParameterFromPoint(b);
                var angle = Azimuth(aStation >= bStation ? a : b);
                var epsilon = 1e-12d * double.Max(1d, double.Max((a - cone.Apex).Length, (b - cone.Apex).Length));
                // The surface at fixed U is affine in V. Agreement at both
                // endpoints proves the entire straight generator, even at the apex.
                if (double.Min(aStation, bStation) >= -epsilon
                    && (cone.Evaluate(angle, aStation) - a).Length <= epsilon
                    && (cone.Evaluate(angle, bStation) - b).Length <= epsilon)
                    return PcurveGeometry.Line(interval, new(angle, aStation), new(angle, bStation));
            }
            if (curve.Circle3 is { } ring && ring.Normal.ToVector().Cross(axis).Length <= angularRoundoff)
            {
                var offset = ring.Center - cone.Apex;
                var station = offset.Dot(axis);
                var epsilon = 1e-12d * double.Max(1d, double.Max(station, ring.Radius));
                if (station > 0d && (offset - axis * station).Length <= epsilon
                    && double.Abs(ring.Radius - station * double.Tan(cone.SemiAngleRadians)) <= epsilon)
                {
                    var start = new SurfaceParameterPoint(Azimuth(ring.Evaluate(interval.Start)), station);
                    return PcurveGeometry.Line(interval, start,
                        new(start.U + span * double.CopySign(1d, ring.Normal.ToVector().Dot(axis)), station));
                }
            }
        }
        if (preferExactNativeTrims && surface.Sphere is { } sphere && curve.Circle3 is { } latitude)
        {
            var axis = sphere.Axis.ToVector();
            var normal = latitude.Normal.ToVector();
            var offset = latitude.Center - sphere.Center;
            var height = offset.Dot(axis);
            var epsilon = 1e-12d * double.Max(1d, sphere.Radius);
            if (normal.Cross(axis).Length <= angularRoundoff && (offset - axis * height).Length <= epsilon
                && double.Abs(double.Hypot(height, latitude.Radius) - sphere.Radius) <= epsilon)
            {
                var elevation = double.Atan2(height, latitude.Radius);
                var start = SphereUv(sphere, latitude.Evaluate(interval.Start)) with { V = elevation };
                return PcurveGeometry.Line(interval, start,
                    new(start.U + span * double.CopySign(1d, normal.Dot(axis)), elevation));
            }
        }
        if (surface.Ellipsoid is { } ellipsoid && curve.Kind is CurveGeometryKind.Circle3 or CurveGeometryKind.Ellipse3)
        {
            // A principal section travels at the edge's angular rate on the scaled unit sphere.
            // Recover its phase away from the poles, and let the analytic lift bound prove the full arc.
            var mid = EllipsoidUv(ellipsoid.UnitCoordinates(EvaluateCurve(curve, interval.Start + span / 2)));
            foreach (var halfSpan in new[] { span / 2, -span / 2 })
            {
                var parallel = PcurveGeometry.Line(interval, mid with { U = mid.U - halfSpan }, mid with { U = mid.U + halfSpan });
                var meridian = PcurveGeometry.Line(interval, mid with { V = mid.V - halfSpan }, mid with { V = mid.V + halfSpan });
                foreach (var trace in new[] { parallel, meridian })
                    if (BrepPcurveLiftBounds.TryAnalyticBound(surface, curve, trace, interval, out var bound) && bound <= 1e-7)
                        return trace;
            }
        }
        if (surface.Torus is { } torus && torus.MajorRadius > torus.MinorRadius && curve.Circle3 is { } circle)
        {
            var axis = torus.Axis.ToVector();
            var normal = circle.Normal.ToVector();
            var offset = circle.Center - torus.Center;
            var epsilon = 1e-12d * double.Max(1d, torus.MajorRadius + torus.MinorRadius);
            var start = TorusUv(torus, circle.Evaluate(interval.Start));
            if (normal.Cross(axis).Length <= angularRoundoff)
            {
                // Constant minor angle: a circle about the torus axis.
                if ((offset - axis * offset.Dot(axis)).Length > epsilon
                    || double.Abs(offset.Dot(axis) - torus.MinorRadius * double.Sin(start.V)) > epsilon
                    || double.Abs(circle.Radius - torus.MajorRadius - torus.MinorRadius * double.Cos(start.V)) > epsilon) return null;
                return PcurveGeometry.Line(interval, start,
                    new(start.U + span * double.CopySign(1d, normal.Dot(axis)), start.V));
            }
            if (double.Abs(normal.Dot(axis)) <= angularRoundoff
                && double.Abs(offset.Dot(axis)) <= epsilon
                && double.Abs(offset.Length - torus.MajorRadius) <= epsilon
                && double.Abs(normal.Dot(offset)) <= epsilon
                && double.Abs(circle.Radius - torus.MinorRadius) <= epsilon)
            {
                // Constant major angle: the generating circle in a radial plane.
                var radial = offset / torus.MajorRadius;
                var positiveTangent = radial * -double.Sin(start.V) + axis * double.Cos(start.V);
                var direction = circle.Tangent(interval.Start).Dot(positiveTangent);
                return PcurveGeometry.Line(interval, start,
                    new(start.U, start.V + span * double.CopySign(1d, direction)));
            }
        }
        return null;
    }

    private static (PcurveGeometry? Pcurve, double MaximumResidual, string? Diagnostic) BuildPeriodicAnalytic(
        SurfaceGeometry surface, CurveGeometry curve, ParameterInterval interval, double tolerance,
        Func<Point3D, SurfaceParameterPoint> inverse, bool unwrapV = false, Func<Point3D, bool>? singular = null)
    {
        var best = double.PositiveInfinity;
        // Tilted circles near a sphere pole and Villarceau circles on large tori can
        // need finer UV spans to meet the same absolute 3D lift tolerance.
        var maximumSamples = (surface.Sphere is not null || surface.Torus is not null) && curve.Circle3 is not null ? 2049 : 513;
        // A curve that turns sharply somewhere has its knots close together there, and even spans do not meet the tolerance.
        var spans = Enumerable.Range(0, 20).Select(step => 16 << step).TakeWhile(step => step < maximumSamples)
            .Select(step => Enumerable.Range(0, step + 1).Select(i => i == step ? interval.End : interval.Start + (interval.End - interval.Start) * i / step).ToArray());
        if (curve.BSpline3 is { } fitted && fitted.KnotValues.Where(k => k > interval.Start && k < interval.End).Distinct().Order().ToArray() is { Length: > 2 } inside)
            spans = spans.Concat(Enumerable.Range(0, 5).Select(fine => (Knots: new[] { interval.Start }.Concat(inside).Append(interval.End).ToArray(), Parts: 1 << fine)).Where(s => s.Knots.Length * s.Parts <= 16384)
                .Select(s => s.Knots.Zip(s.Knots.Skip(1)).SelectMany(k => Enumerable.Range(0, s.Parts).Select(i => k.First + (k.Second - k.First) * i / s.Parts)).Append(interval.End).ToArray()));
        foreach (var at in spans)
        {
            var count = at.Length;
            var uv = at.Select(t => inverse(EvaluateCurve(curve, t))).ToArray();
            // A sphere pole or cone apex has no U of its own (atan2 of zero returns noise). The pcurve's
            // U there is its limit along the curve: take it from the nearest regular sample.
            if (singular is not null)
            {
                var atSingular = Enumerable.Range(0, count).Select(i => singular(EvaluateCurve(curve, at[i]))).ToArray();
                if (atSingular.Any(x => x) && !atSingular.All(x => x))
                {
                    for (var i = 0; i < count; i++)
                    {
                        if (!atSingular[i]) continue;
                        var regular = Enumerable.Range(1, count).SelectMany(d => new[] { i - d, i + d }).First(j => j >= 0 && j < count && !atSingular[j]);
                        var limit = i == 0 || i == count - 1
                            ? inverse(EvaluateCurve(curve, interval.Start + (interval.End - interval.Start) * (i == 0 ? 1e-6 : 1 - 1e-6)))
                            : uv[regular];
                        uv[i] = uv[i] with { U = limit.U };
                    }
                }
            }
            UnwrapAngles(uv, unwrapV);
            var controls = new List<Point3D>((count - 1) * 3 + 1);
            var knots = new List<double>(count);
            var multiplicities = new List<int>(count);
            for (var index = 0; index < count - 1; index++)
            {
                var start = at[index];
                // The last knot is the interval end exactly; Start + (End - Start) * 1 can fall one ulp short,
                // which leaves the trim outside the curve's domain.
                var end = at[index + 1];
                var delta = (end - start) * 1e-4d;
                var nearStart = inverse(EvaluateCurve(curve, start + delta));
                var nearEnd = inverse(EvaluateCurve(curve, end - delta));
                var p0 = uv[index];
                var p3 = uv[index + 1];
                nearStart = nearStart with { U = UnwrapNear(nearStart.U, p0.U) };
                nearEnd = nearEnd with { U = UnwrapNear(nearEnd.U, p3.U) };
                if (unwrapV)
                {
                    nearStart = nearStart with { V = UnwrapNear(nearStart.V, p0.V) };
                    nearEnd = nearEnd with { V = UnwrapNear(nearEnd.V, p3.V) };
                }
                var scale = (end - start) / (3d * delta);
                var p1 = new SurfaceParameterPoint(p0.U + (nearStart.U - p0.U) * scale,
                    p0.V + (nearStart.V - p0.V) * scale);
                var p2 = new SurfaceParameterPoint(p3.U - (p3.U - nearEnd.U) * scale,
                    p3.V - (p3.V - nearEnd.V) * scale);
                if (index == 0)
                {
                    controls.Add(new Point3D(p0.U, p0.V, 0d));
                    knots.Add(start);
                    multiplicities.Add(4);
                }
                controls.Add(new Point3D(p1.U, p1.V, 0d));
                controls.Add(new Point3D(p2.U, p2.V, 0d));
                controls.Add(new Point3D(p3.U, p3.V, 0d));
                knots.Add(end);
                multiplicities.Add(index == count - 2 ? 4 : 3);
            }
            var polynomial = new BSpline3Curve(3, controls, multiplicities, knots,
                "UNSPECIFIED", false, false, "UNSPECIFIED");
            var candidate = PcurveGeometry.Polynomial(interval, polynomial);
            var residual = MaximumResidual(surface, curve, candidate, interval, (count - 1) * 4 + 1);
            best = double.Min(best, residual);
            if (residual <= tolerance) return (candidate, residual, null);
        }
        return (null, best, $"{surface.Kind} pcurve refinement could not meet {tolerance:R} mm (best sampled lift residual {best:R} mm).");
    }

    internal static double UnwrapNear(double value, double reference, double period = 2d * double.Pi)
    {
        while (value - reference > period / 2d) value -= period;
        while (value - reference < -period / 2d) value += period;
        return value;
    }
    private static void UnwrapAngles(SurfaceParameterPoint[] points, bool unwrapV)
    {
        for (var index = 1; index < points.Length; index++)
        {
            var u = points[index].U;
            while (u - points[index - 1].U > double.Pi) u -= 2d * double.Pi;
            while (u - points[index - 1].U < -double.Pi) u += 2d * double.Pi;
            points[index] = points[index] with { U = u,
                V = unwrapV ? UnwrapNear(points[index].V, points[index - 1].V) : points[index].V };
        }
    }
    private static IReadOnlyList<SurfaceParameterPoint> Sample(ParameterInterval interval, int count, Func<double, SurfaceParameterPoint> evaluator)
        => Enumerable.Range(0, count).Select(index => evaluator(interval.Start + ((interval.End - interval.Start) * index / (count - 1d)))).ToArray();

    private static double MaximumResidual(SurfaceGeometry surface, CurveGeometry curve, PcurveGeometry pcurve,
        ParameterInterval interval, int count, bool sameSense = true)
    {
        var maximum = 0d;
        for (var index = 0; index < count; index++)
        {
            var parameter = interval.Start + ((interval.End - interval.Start) * index / (count - 1d));
            var uv = pcurve.Evaluate(sameSense ? parameter : interval.End - (parameter - interval.Start));
            // One evaluator for every support the pcurve check knows; an unknown one cannot be proved.
            if (BrepPcurveValidator.Evaluate(surface, uv) is not { } onSurface) return double.PositiveInfinity;
            maximum = double.Max(maximum, (onSurface - EvaluateCurve(curve, parameter)).Length);
        }
        return maximum;
    }
}

