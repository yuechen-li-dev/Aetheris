using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep;

public enum BrepExportPreflightSeverity { Warning, Error }

/// <summary>Why an export-facing preflight finding exists.  Coverage gaps are deliberately non-fatal.</summary>
public enum BrepExportPreflightFindingClassification
{
    InvalidGeometry,
    InvalidTopology,
    UnsupportedCheck,
    ValidLegacyRepresentation,
    SuspiciousNeedsReview,
}

/// <summary>Structured, export-facing evidence for a B-rep contradiction.</summary>
public sealed record BrepExportPreflightDiagnostic(
    string Code,
    BrepExportPreflightSeverity Severity,
    string Stage,
    string Message,
    int? BodyId = null,
    int? FaceId = null,
    int? LoopId = null,
    int? CoedgeIndex = null,
    int? EdgeId = null,
    string? SurfaceFamily = null,
    double? MeasuredDeviation = null,
    double? AllowedTolerance = null,
    BrepExportPreflightFindingClassification Classification = BrepExportPreflightFindingClassification.SuspiciousNeedsReview)
{
    public string Context => $"BrepExportPreflight{(BodyId is null ? string.Empty : $".Body:{BodyId}")}{(FaceId is null ? string.Empty : $".Face:{FaceId}")}{(LoopId is null ? string.Empty : $".Loop:{LoopId}")}{(EdgeId is null ? string.Empty : $".Edge:{EdgeId}")}";
}

public sealed record BrepExportPreflightResult(
    bool IsValid,
    IReadOnlyList<BrepExportPreflightDiagnostic> Diagnostics,
    int CheckedBodies,
    int CheckedFaces,
    int CheckedLoops,
    int CheckedEdges)
{
    public int ErrorCount => Diagnostics.Count(d => d.Severity == BrepExportPreflightSeverity.Error);
    public int WarningCount => Diagnostics.Count(d => d.Severity == BrepExportPreflightSeverity.Warning);
}

/// <summary>
/// Final common safety gate for analytic B-reps immediately before STEP serialization.
/// It deliberately validates only topology and analytic geometry that the current model
/// can prove; unsupported surface containment is reported as a non-blocking warning.
/// </summary>
public static class BrepExportPreflight
{
    private static readonly ToleranceContext Tolerances = ToleranceContext.Default;

    public static BrepExportPreflightResult Validate(BrepBody body, double? importedRecoveryToleranceMillimetres = null,
        IReadOnlyDictionary<VertexId, double>? importedSourceVertexTolerancesMillimetres = null,
        bool allowMeasuredSourceGaps = false)
        => Validate(body, importedRecoveryToleranceMillimetres, importedSourceVertexTolerancesMillimetres, allowMeasuredSourceGaps, null);

    /// <param name="admittedTrims">Trims a caller has already admitted at their own measured gap.</param>
    internal static BrepExportPreflightResult Validate(BrepBody body, double? importedRecoveryToleranceMillimetres,
        IReadOnlyDictionary<VertexId, double>? importedSourceVertexTolerancesMillimetres,
        bool allowMeasuredSourceGaps, IReadOnlyDictionary<CoedgeId, double>? admittedTrims)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (importedRecoveryToleranceMillimetres is double importedTolerance &&
            (!double.IsFinite(importedTolerance) || importedTolerance <= 0d || importedTolerance > 1d))
            throw new ArgumentOutOfRangeException(nameof(importedRecoveryToleranceMillimetres));
        var geometricTolerance = importedRecoveryToleranceMillimetres ?? Tolerances.Linear;
        var diagnostics = new List<BrepExportPreflightDiagnostic>();
        var model = body.Topology;
        int? bodyId = model.Bodies.Count() == 1 ? model.Bodies.Single().Id.Value : null;
        var checkedEdges = new HashSet<EdgeId>();
        var checkedFaces = 0;
        var checkedLoops = 0;
        foreach (var shell in body.ImportQualification?.Shells ?? [])
            if (!shell.Enclosed)
                AddError("brep-preflight-imported-shell-not-enclosed", "shell", $"Imported shell {shell.ShellId} has not proved a connected closed manifold: components={shell.ConnectedComponents}, boundaryEdges={shell.BoundaryEdges}, nonManifoldEdges={shell.NonManifoldEdges}.");

        foreach (var face in model.Faces.OrderBy(face => face.Id.Value))
        {
            checkedFaces++;
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var surface) || surface is null)
            {
                AddError("brep-preflight-missing-support-surface", "face-support", "Face is missing its support surface.", faceId: face.Id.Value);
                continue;
            }

            foreach (var loopId in face.LoopIds)
            {
                if (!model.TryGetLoop(loopId, out var loop) || loop is null)
                {
                    AddError("brep-preflight-missing-loop", "loop", "Face references a missing loop.", faceId: face.Id.Value, loopId: loopId.Value);
                    continue;
                }

                checkedLoops++;
                ValidateLoop(face.Id, loop, surface);
            }
        }

        foreach (var edge in model.Edges.OrderBy(edge => edge.Id.Value))
        {
            if (!checkedEdges.Add(edge.Id)) continue;
            ValidateEdge(edge);
        }

        // A shared edge is independently checked against every support surface which uses it.
        // This catches e.g. a circle lying on its cylinder but not its conical neighbour.
        foreach (var face in model.Faces)
        {
            if (!body.TryGetFaceSurfaceGeometry(face.Id, out var surface) || surface is null) continue;
            foreach (var loopId in face.LoopIds)
            {
                if (!model.TryGetLoop(loopId, out var loop) || loop is null) continue;
                foreach (var coedgeId in loop.CoedgeIds)
                {
                    if (!model.TryGetCoedge(coedgeId, out var coedge) || coedge is null) continue;
                    if (!model.TryGetEdge(coedge.EdgeId, out var edge) || edge is null) continue;
                    // A supplier's recovered trim can carry a measured allowance. Keep it local
                    // to this use of the edge. Opposite faces and endpoints have separate checks.
                    var allowed = geometricTolerance;
                    if (allowMeasuredSourceGaps && body.Bindings.TryGetPcurveBinding(coedgeId, out var trim) && trim.FaceId == face.Id)
                        allowed = double.Max(allowed, BrepPcurveRecovery.MeasuredAllowance(trim));
                    if (admittedTrims is not null && admittedTrims.TryGetValue(coedgeId, out var admitted))
                        allowed = double.Max(allowed, admitted);
                    ValidateTrimOnSurface(face.Id, loop.Id, coedge.EdgeId, edge, surface, allowed);
                }
            }
        }

        return new BrepExportPreflightResult(!diagnostics.Any(d => d.Severity == BrepExportPreflightSeverity.Error), diagnostics, model.Bodies.Count(), checkedFaces, checkedLoops, checkedEdges.Count);

        void ValidateLoop(FaceId faceId, Loop loop, SurfaceGeometry surface)
        {
            if (loop.Kind == LoopKind.Vertex)
            {
                if (loop.VertexLoopVertexId is not VertexId vertexId
                    || !model.TryGetVertex(vertexId, out _)
                    || !body.TryGetVertexPoint(vertexId, out var point))
                {
                    AddError("brep-preflight-vertex-loop-missing-vertex", "loop", "Vertex loop is missing its bound topology vertex or point.", faceId.Value, loop.Id.Value);
                    return;
                }

                var deviation = SurfaceDeviation(surface, point, out var supported);
                if (supported && deviation > Tolerances.Linear)
                    AddError("brep-preflight-vertex-loop-off-surface", "loop", "Vertex-loop point is not on the owning support surface.", faceId.Value, loop.Id.Value, surface: surface.Kind.ToString(), deviation: deviation);
                return;
            }

            if (loop.CoedgeIds.Count == 0)
            {
                AddError("brep-preflight-loop-not-closed", "loop", "Loop has no coedges.", faceId.Value, loop.Id.Value);
                return;
            }

            var seen = new HashSet<CoedgeId>();
            for (var i = 0; i < loop.CoedgeIds.Count; i++)
            {
                var coedgeId = loop.CoedgeIds[i];
                if (!seen.Add(coedgeId))
                    AddError("brep-preflight-duplicate-coedge", "loop", "Loop reuses a coedge.", faceId.Value, loop.Id.Value, i);
                if (!model.TryGetCoedge(coedgeId, out var coedge) || coedge is null)
                {
                    AddError("brep-preflight-missing-coedge", "loop", "Loop references a missing coedge.", faceId.Value, loop.Id.Value, i);
                    continue;
                }
                if (coedge.LoopId != loop.Id)
                    AddError("brep-preflight-coedge-loop-mismatch", "loop", "Coedge belongs to another loop.", faceId.Value, loop.Id.Value, i, coedge.EdgeId.Value);
                if (!model.TryGetEdge(coedge.EdgeId, out var edge) || edge is null)
                {
                    AddError("brep-preflight-missing-edge", "loop", "Coedge references a missing edge.", faceId.Value, loop.Id.Value, i, coedge.EdgeId.Value);
                    continue;
                }

                var nextId = loop.CoedgeIds[(i + 1) % loop.CoedgeIds.Count];
                if (!model.TryGetCoedge(nextId, out var next) || next is null || !model.TryGetEdge(next.EdgeId, out var nextEdge) || nextEdge is null) continue;
                var directedUse = DirectedEdgeUse.Resolve(edge, coedge);
                var nextDirectedUse = DirectedEdgeUse.Resolve(nextEdge, next);
                if (!VerticesMatch(directedUse.EndVertexId, nextDirectedUse.StartVertexId))
                    AddError(i == loop.CoedgeIds.Count - 1 ? "brep-preflight-loop-not-closed" : "brep-preflight-coedge-disconnected", "loop", $"Coedge chain is disconnected: expected vertex {directedUse.EndVertexId.Value}, actual vertex {nextDirectedUse.StartVertexId.Value}.", faceId.Value, loop.Id.Value, i, coedge.EdgeId.Value);

                if (coedge.NextCoedgeId != nextId)
                    AddError("brep-preflight-coedge-link-mismatch", "loop", "Coedge NextCoedgeId does not match declared loop order.", faceId.Value, loop.Id.Value, i, coedge.EdgeId.Value);
            }
        }

        bool VerticesMatch(VertexId left, VertexId right)
        {
            if (left == right) return true;
            return body.TryGetVertexPoint(left, out var a)
                && body.TryGetVertexPoint(right, out var b)
                && Distance(a, b) <= Tolerances.Linear;
        }

        void ValidateEdge(Edge edge)
        {
            if (!model.TryGetVertex(edge.StartVertexId, out _) || !model.TryGetVertex(edge.EndVertexId, out _))
            {
                AddError("brep-preflight-missing-vertex", "edge", "Edge references a missing endpoint vertex.", edgeId: edge.Id.Value);
                return;
            }
            if (!body.Bindings.TryGetEdgeBinding(edge.Id, out var binding) || !body.Geometry.TryGetCurve(binding.CurveGeometryId, out var curve) || curve is null || binding.TrimInterval is null)
            {
                AddError("brep-preflight-missing-curve", "edge", "Edge is missing a bound curve or trim interval.", edgeId: edge.Id.Value);
                return;
            }
            var isClosedSpline = curve.BSpline3 is { } closedSpline && closedSpline.ClosedCurve &&
                (closedSpline.Evaluate(binding.TrimInterval.Value.Start) -
                 closedSpline.Evaluate(binding.TrimInterval.Value.End)).Length <= Tolerances.Linear;
            if (curve.BSpline3 is { } bounded && (binding.TrimInterval.Value.Start < bounded.DomainStart - 1e-12
                || binding.TrimInterval.Value.End > bounded.DomainEnd + 1e-12))
                AddError("brep-preflight-edge-trim-outside-domain", "edge", "Spline edge trim lies outside its basis domain.", edgeId: edge.Id.Value);
            if (edge.StartVertexId == edge.EndVertexId &&
                curve.Kind is not CurveGeometryKind.Circle3 and not CurveGeometryKind.Ellipse3 && !isClosedSpline)
                AddError("brep-preflight-edge-degenerate", "edge", "Non-periodic edge uses the same topology vertex at both endpoints.", edgeId: edge.Id.Value);
            var a = Evaluate(curve, binding.TrimInterval.Value.Start);
            var b = Evaluate(curve, binding.TrimInterval.Value.End);
            if (a is null || b is null || !Finite(a.Value) || !Finite(b.Value))
                AddError("brep-preflight-edge-degenerate", "edge", "Edge curve endpoint is non-finite or unsupported.", edgeId: edge.Id.Value);
            if (a is not null && b is not null
                && body.TryGetVertexPoint(edge.StartVertexId, out var startPoint)
                && body.TryGetVertexPoint(edge.EndVertexId, out var endPoint))
            {
                var expectedStart = binding.OrientedEdgeSense ? startPoint : endPoint;
                var expectedEnd = binding.OrientedEdgeSense ? endPoint : startPoint;
                var startDeviation = Distance(a.Value, expectedStart);
                var endDeviation = Distance(b.Value, expectedEnd);
                var startAllowed = EndpointTolerance(binding.OrientedEdgeSense ? edge.StartVertexId : edge.EndVertexId);
                var endAllowed = EndpointTolerance(binding.OrientedEdgeSense ? edge.EndVertexId : edge.StartVertexId);
                if (allowMeasuredSourceGaps && body.BoundaryEvidence is { } evidence)
                {
                    startAllowed = double.Max(startAllowed, evidence.Allowance(binding.CurveGeometryId,
                        binding.OrientedEdgeSense ? edge.StartVertexId : edge.EndVertexId, binding.TrimInterval.Value.Start));
                    endAllowed = double.Max(endAllowed, evidence.Allowance(binding.CurveGeometryId,
                        binding.OrientedEdgeSense ? edge.EndVertexId : edge.StartVertexId, binding.TrimInterval.Value.End));
                }
                if (startDeviation > startAllowed || endDeviation > endAllowed)
                    AddError("brep-preflight-edge-curve-endpoint-mismatch", "edge", "Edge curve trim endpoints do not match the topology edge endpoints.", edgeId: edge.Id.Value,
                        deviation: double.Max(startDeviation, endDeviation), allowedTolerance: double.Max(startAllowed, endAllowed));
            }
            if (a is not null && b is not null && curve.Kind is CurveGeometryKind.Line3 && Distance(a.Value, b.Value) <= Tolerances.Linear)
                AddError("brep-preflight-edge-degenerate", "edge", "Line edge has zero geometric length.", edgeId: edge.Id.Value, deviation: Distance(a.Value, b.Value));
        }

        double EndpointTolerance(VertexId vertexId)
        {
            if (importedSourceVertexTolerancesMillimetres is null ||
                !importedSourceVertexTolerancesMillimetres.TryGetValue(vertexId, out var sourceTolerance))
                return geometricTolerance;
            if (!double.IsFinite(sourceTolerance) || sourceTolerance < 0d || sourceTolerance > 1d)
                throw new ArgumentOutOfRangeException(nameof(importedSourceVertexTolerancesMillimetres));
            return double.Max(geometricTolerance, sourceTolerance);
        }

        void ValidateTrimOnSurface(FaceId faceId, LoopId loopId, EdgeId edgeId, Edge edge, SurfaceGeometry surface, double allowed)
        {
            if (!body.Bindings.TryGetEdgeBinding(edgeId, out var binding) || !body.Geometry.TryGetCurve(binding.CurveGeometryId, out var curve) || curve is null || binding.TrimInterval is null) return;
            var parameters = new[] { binding.TrimInterval.Value.Start, binding.TrimInterval.Value.End, (binding.TrimInterval.Value.Start + binding.TrimInterval.Value.End) / 2d };
            foreach (var parameter in parameters.Distinct())
            {
                var point = Evaluate(curve, parameter);
                if (point is null) continue;
                var deviation = SurfaceDeviation(surface, point.Value, out var supported);
                if (!supported)
                {
                    AddWarning("brep-preflight-check-unsupported", "trim-surface", $"Containment check is not implemented for {surface.Kind}.", faceId.Value, loopId.Value, edgeId: edgeId.Value, surface: surface.Kind.ToString());
                    return;
                }
                if (deviation > allowed)
                    AddError("brep-preflight-trim-off-surface", "trim-surface", $"Trim point does not lie on {surface.Kind}; deviation {deviation:G6} exceeds tolerance {allowed:G6}.", faceId.Value, loopId.Value, edgeId: edgeId.Value, surface: surface.Kind.ToString(), deviation: deviation, allowedTolerance: allowed);
            }
        }

        void AddError(string code, string stage, string message, int? faceId = null, int? loopId = null, int? coedgeIndex = null, int? edgeId = null, string? surface = null, double? deviation = null, double? allowedTolerance = null) =>
            diagnostics.Add(new(code, BrepExportPreflightSeverity.Error, stage, message, bodyId, faceId, loopId, coedgeIndex, edgeId, surface, deviation, deviation is null ? null : allowedTolerance ?? Tolerances.Linear, ClassificationFor(code, stage)));
        void AddWarning(string code, string stage, string message, int? faceId = null, int? loopId = null, int? coedgeIndex = null, int? edgeId = null, string? surface = null, double? deviation = null) =>
            diagnostics.Add(new(code, BrepExportPreflightSeverity.Warning, stage, message, bodyId, faceId, loopId, coedgeIndex, edgeId, surface, deviation, deviation is null ? null : Tolerances.Linear, ClassificationFor(code, stage)));
    }

    private static BrepExportPreflightFindingClassification ClassificationFor(string code, string stage) => code switch
    {
        "brep-preflight-check-unsupported" => BrepExportPreflightFindingClassification.UnsupportedCheck,
        "brep-preflight-trim-off-surface" or "brep-preflight-missing-support-surface" => BrepExportPreflightFindingClassification.InvalidGeometry,
        _ when stage is "loop" or "edge" => BrepExportPreflightFindingClassification.InvalidTopology,
        _ => BrepExportPreflightFindingClassification.SuspiciousNeedsReview,
    };

    internal static Point3D? Evaluate(CurveGeometry curve, double t) => curve.Kind switch
    {
        CurveGeometryKind.Line3 when curve.Line3 is Line3Curve line => line.Evaluate(t),
        CurveGeometryKind.Circle3 when curve.Circle3 is Circle3Curve circle => circle.Evaluate(t),
        CurveGeometryKind.Ellipse3 when curve.Ellipse3 is Ellipse3Curve ellipse => ellipse.Evaluate(t),
        CurveGeometryKind.Hyperbola3 when curve.Hyperbola3 is Hyperbola3Curve hyperbola => hyperbola.Evaluate(t),
        CurveGeometryKind.BSpline3 when curve.BSpline3 is BSpline3Curve spline => spline.Evaluate(t),
        _ => null,
    };

    internal static double SurfaceDeviation(SurfaceGeometry surface, Point3D point, out bool supported)
    {
        supported = true;
        return surface.Kind switch
        {
            SurfaceGeometryKind.Plane when surface.Plane is PlaneSurface plane => double.Abs((point - plane.Origin).Dot(plane.Normal.ToVector())),
            SurfaceGeometryKind.Cylinder when surface.Cylinder is CylinderSurface cylinder => double.Abs(RadialDistance(point, cylinder.Origin, cylinder.Axis) - cylinder.Radius),
            SurfaceGeometryKind.Cone when surface.Cone is ConeSurface cone => double.Abs(RadialDistance(point, cone.Apex, cone.Axis) - double.Abs((point - cone.Apex).Dot(cone.Axis.ToVector())) * double.Tan(cone.SemiAngleRadians)),
            SurfaceGeometryKind.Sphere when surface.Sphere is SphereSurface sphere => double.Abs(Distance(point, sphere.Center) - sphere.Radius),
            SurfaceGeometryKind.Ellipsoid when surface.Ellipsoid is { } ellipsoid => EllipsoidResidual(ellipsoid, point),
            SurfaceGeometryKind.Torus when surface.Torus is TorusSurface torus => torus.DistanceToSurface(point),
            _ => Unsupported(out supported),
        };
    }

    private static double EllipsoidResidual(EllipsoidSurface e, Point3D point)
    {
        var q = e.UnitCoordinates(point);
        return (point - e.Evaluate(double.Atan2(q.Y, q.X), double.Atan2(q.Z, double.Sqrt(q.X * q.X + q.Y * q.Y)))).Length;
    }
    private static double Unsupported(out bool supported) { supported = false; return 0d; }
    private static double RadialDistance(Point3D point, Point3D origin, Direction3D axis) { var v = point - origin; var axial = v.Dot(axis.ToVector()); return (v - axis.ToVector() * axial).Length; }
    private static double Distance(Point3D a, Point3D b) => (a - b).Length;
    private static bool Finite(Point3D point) => double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);
}
