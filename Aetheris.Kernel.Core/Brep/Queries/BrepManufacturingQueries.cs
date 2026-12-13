using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Queries;

/// <summary>
/// Bounded schema-free geometric query layer for manufacturability-oriented facts.
///
/// Supported v1 subset:
/// - First-hit ray query on bodies supported by <see cref="BrepSpatialQueries.Raycast"/> (primitive bodies only).
/// - Local thickness probe for planar faces, measuring along inward face normal only.
/// - Sharp vertical internal edges of simple orthogonal prisms, from their boundary faces.
///
/// Unsupported requests return explicit diagnostics instead of approximate results.
/// </summary>
public static class BrepManufacturingQueries
{
    public static KernelResult<RayHit?> FirstHit(
        BrepBody body,
        Ray3D ray,
        RayQueryOptions? options = null,
        ToleranceContext? tolerance = null)
    {
        var cast = BrepSpatialQueries.Raycast(body, ray, options, tolerance);
        if (!cast.IsSuccess)
        {
            return KernelResult<RayHit?>.Failure(cast.Diagnostics);
        }

        return KernelResult<RayHit?>.Success(cast.Value.FirstOrDefault(), cast.Diagnostics);
    }

    public static KernelResult<LocalThicknessMeasurement> ProbeLocalThickness(
        BrepBody body,
        LocalThicknessProbe probe,
        ToleranceContext? tolerance = null)
    {
        var context = tolerance ?? ToleranceContext.Default;

        if (!body.Topology.TryGetFace(probe.FaceId, out var face) || face is null)
        {
            return KernelResult<LocalThicknessMeasurement>.Failure([
                NotImplemented($"Local thickness probe face '{probe.FaceId}' was not found on the body.")
            ]);
        }

        if (!body.TryGetFaceSurfaceGeometry(probe.FaceId, out var surface) || surface is null || surface.Kind != SurfaceGeometryKind.Plane || surface.Plane is null)
        {
            return KernelResult<LocalThicknessMeasurement>.Failure([
                NotImplemented("Local thickness v1 supports planar faces only.")
            ]);
        }

        if (probe.DirectionMode != LocalThicknessDirectionMode.FaceNormalInward)
        {
            return KernelResult<LocalThicknessMeasurement>.Failure([
                NotImplemented("Local thickness v1 supports FaceNormalInward direction mode only.")
            ]);
        }

        var plane = surface.Plane.Value;
        var inward = Direction3D.Create(-plane.Normal.ToVector());
        var epsilon = context.Linear * 10d;
        var launch = probe.SamplePoint + (inward.ToVector() * epsilon);
        var ray = new Ray3D(launch, inward);
        var hits = BrepSpatialQueries.Raycast(body, ray, RayQueryOptions.Default with { IncludeBackfaces = true }, context);
        if (!hits.IsSuccess)
        {
            return KernelResult<LocalThicknessMeasurement>.Failure(hits.Diagnostics);
        }

        var oppositeHit = hits.Value.FirstOrDefault(hit => hit.FaceId != probe.FaceId && hit.T > context.Linear);
        if (oppositeHit.FaceId is null)
        {
            return KernelResult<LocalThicknessMeasurement>.Failure([
                NotImplemented("Local thickness v1 could not find an opposite boundary hit for this planar-face inward probe.")
            ]);
        }

        var thickness = oppositeHit.T + epsilon;
        return KernelResult<LocalThicknessMeasurement>.Success(new LocalThicknessMeasurement(
            probe.FaceId,
            oppositeHit.FaceId.Value,
            probe.SamplePoint,
            inward,
            thickness,
            oppositeHit.Point));
    }

    public static KernelResult<IReadOnlyList<ConcaveManufacturingEdgeFact>> EnumerateInternalConcaveEdges(
        BrepBody body,
        ToleranceContext? tolerance = null)
    {
        var context = tolerance ?? ToleranceContext.Default;
        var sides = new Dictionary<EdgeId, List<(FaceId Face, Vector3D Normal, Vector3D Away)>>();
        var caps = 0;
        foreach (var face in body.Topology.Faces)
        {
            if (face.LoopIds.Count != 1 || body.GetFaceSurface(face.Id).Plane is not { } plane)
                return Unsupported();

            var binding = body.Bindings.GetFaceBinding(face.Id);
            var normal = plane.Normal.ToVector() * (binding.Orientation.IsAlignedWithSurface ? 1 : -1);
            var uses = body.Topology.GetLoop(face.LoopIds[0]).CoedgeIds;
            if (IsUnit(normal.Z))
            {
                caps++;
                continue;
            }
            if (uses.Count != 4 || !(IsUnit(normal.X) || IsUnit(normal.Y)))
                return Unsupported();

            var vertical = 0;
            foreach (var use in uses.Select(body.Topology.GetCoedge))
            {
                if (!body.TryGetEdgeCurve(use.EdgeId, out var curve) || curve?.Line3 is not { } line)
                    return Unsupported();
                if (!IsUnit(line.Direction.Z)) continue;
                vertical++;

                // Follow the next horizontal edge away from this corner. At a
                // reentrant edge both adjacent faces extend outside the other
                // face's support plane. Reversing either loop leaves this unchanged.
                var next = body.Topology.GetCoedge(use.NextCoedgeId);
                if (!body.TryGetEdgeCurve(next.EdgeId, out var adjacent) || adjacent?.Line3 is not { } rail ||
                    !ToleranceMath.AlmostZero(rail.Direction.Z, context))
                    return Unsupported();
                var away = rail.Direction.ToVector() * (next.IsReversed ? -1 : 1);
                if (!sides.TryGetValue(use.EdgeId, out var pair))
                    sides[use.EdgeId] = pair = [];
                pair.Add((face.Id, normal, away));
            }
            if (vertical != 2) return Unsupported();
        }

        if (caps != 2 || sides.Count < 4) return Unsupported();
        var facts = new List<ConcaveManufacturingEdgeFact>();
        foreach (var (edge, pair) in sides.OrderBy(entry => entry.Key.Value))
        {
            if (pair.Count != 2) return Unsupported();
            var a = pair[0];
            var b = pair[1];
            var first = a.Away.Dot(b.Normal);
            var second = b.Away.Dot(a.Normal);
            if (!IsUnit(first) || !IsUnit(second) || first * second < 0) return Unsupported();
            if (first > 0)
                facts.Add(new(edge, a.Face, b.Face, ConcaveManufacturingEdgeGeometryClass.PlanarPlanarLinearSharp,
                    RequiresFiniteToolRadius: true, MinimumToolRadiusLowerBound: 0));
        }
        return KernelResult<IReadOnlyList<ConcaveManufacturingEdgeFact>>.Success(facts);

        bool IsUnit(double component) => ToleranceMath.AlmostEqual(double.Abs(component), 1, context);
        static KernelResult<IReadOnlyList<ConcaveManufacturingEdgeFact>> Unsupported() =>
            KernelResult<IReadOnlyList<ConcaveManufacturingEdgeFact>>.Failure([
                NotImplemented("Internal corner inspection requires a simple axis-aligned prism with rectangular side faces.")
            ]);
    }

    private static KernelDiagnostic NotImplemented(string message)
        => new(
            KernelDiagnosticCode.NotImplemented,
            KernelDiagnosticSeverity.Error,
            message,
            Source: nameof(BrepManufacturingQueries));

}

public enum LocalThicknessDirectionMode
{
    FaceNormalInward,
}

public readonly record struct LocalThicknessProbe(
    FaceId FaceId,
    Point3D SamplePoint,
    LocalThicknessDirectionMode DirectionMode = LocalThicknessDirectionMode.FaceNormalInward);

public readonly record struct LocalThicknessMeasurement(
    FaceId SourceFaceId,
    FaceId OppositeFaceId,
    Point3D ProbePoint,
    Direction3D ProbeDirection,
    double Thickness,
    Point3D OppositePoint);

public enum ConcaveManufacturingEdgeGeometryClass
{
    PlanarPlanarLinearSharp,
}

public readonly record struct ConcaveManufacturingEdgeFact(
    EdgeId EdgeId,
    FaceId FirstFaceId,
    FaceId SecondFaceId,
    ConcaveManufacturingEdgeGeometryClass GeometryClass,
    bool RequiresFiniteToolRadius,
    double MinimumToolRadiusLowerBound);
