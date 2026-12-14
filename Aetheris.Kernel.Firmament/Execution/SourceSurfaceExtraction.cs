using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Execution;

internal enum TrimCapabilityClassification
{
    ExactSupported,
    SpecialCaseOnly,
    Deferred,
    Unsupported
}

internal sealed record TrimCapabilityResult(
    SurfacePatchFamily FamilyA,
    SurfacePatchFamily FamilyB,
    TrimCapabilityClassification Classification,
    IReadOnlyList<TrimCurveFamily> CurveFamilies,
    bool HasOrientationOrPlacementRestrictions,
    string Reason);

internal static class TrimCapabilityMatrix
{
    internal static TrimCapabilityResult Evaluate(SurfacePatchFamily a, SurfacePatchFamily b)
    {
        var key = Normalize(a, b);
        return key switch
        {
            var k when k == Normalize(SurfacePatchFamily.Planar, SurfacePatchFamily.Planar)
                => new(a, b, TrimCapabilityClassification.ExactSupported, [TrimCurveFamily.Line], false, "Planar/planar trims are exact line intersections."),
            var k when k == Normalize(SurfacePatchFamily.Planar, SurfacePatchFamily.Cylindrical)
                => new(a, b, TrimCapabilityClassification.SpecialCaseOnly, [TrimCurveFamily.Line, TrimCurveFamily.Circle, TrimCurveFamily.Ellipse], true, "Planar/cylindrical intersections vary by orientation and offset."),
            var k when k == Normalize(SurfacePatchFamily.Planar, SurfacePatchFamily.Spherical)
                => new(a, b, TrimCapabilityClassification.ExactSupported, [TrimCurveFamily.Circle], true, "Planar/spherical trims are circles when intersecting."),
            var k when k == Normalize(SurfacePatchFamily.Planar, SurfacePatchFamily.Prismatic)
                => new(a, b, TrimCapabilityClassification.ExactSupported, [TrimCurveFamily.Line, TrimCurveFamily.Polyline], false, "Planar/prismatic seams are linear/polyline exact trims."),
            var k when k == Normalize(SurfacePatchFamily.Planar, SurfacePatchFamily.Conical)
                => new(a, b, TrimCapabilityClassification.Deferred, [TrimCurveFamily.Ellipse, TrimCurveFamily.AlgebraicImplicit], true, "General planar/conical intersections require broader conic policy."),
            var k when k == Normalize(SurfacePatchFamily.Planar, SurfacePatchFamily.Toroidal)
                => new(a, b, TrimCapabilityClassification.Deferred, [TrimCurveFamily.AlgebraicImplicit], true, "General planar/toroidal intersections are quartic/algebraic."),
            var k when k == Normalize(SurfacePatchFamily.Cylindrical, SurfacePatchFamily.Cylindrical)
                => new(a, b, TrimCapabilityClassification.Deferred, [TrimCurveFamily.AlgebraicImplicit], true, "Regular perpendicular cylinders use the bounded cross-drill strategy. General cylinder trims remain deferred."),
            var k when k == Normalize(SurfacePatchFamily.Spherical, SurfacePatchFamily.Cylindrical)
                => new(a, b, TrimCapabilityClassification.Deferred, [TrimCurveFamily.AlgebraicImplicit], true, "Spherical/cylindrical support is deferred to broader analytic curve policy."),
            var k when k.Item1 == SurfacePatchFamily.Toroidal || k.Item2 == SurfacePatchFamily.Toroidal
                => new(a, b, TrimCapabilityClassification.Deferred, [TrimCurveFamily.AlgebraicImplicit], true, "Regular cylinder/torus traces are diagnostic only. Toroidal topology remains deferred."),
            _ => new(a, b, TrimCapabilityClassification.Unsupported, [TrimCurveFamily.Unsupported], true, "No trim capability entry for the requested source surface family pair.")
        };
    }

    private static (SurfacePatchFamily, SurfacePatchFamily) Normalize(SurfacePatchFamily a, SurfacePatchFamily b)
        => a <= b ? (a, b) : (b, a);
}

internal sealed record SourceSurfaceExtractionDiagnostic(string Code, string Message);

internal sealed record SourceSurfaceExtractionResult(
    bool IsSuccess,
    IReadOnlyList<SourceSurfaceDescriptor> Descriptors,
    IReadOnlyList<SourceSurfaceExtractionDiagnostic> Diagnostics,
    IReadOnlyList<string> UnsupportedNodeReasons);

internal static class SourceSurfaceExtractor
{
    internal static SourceSurfaceExtractionResult Extract(SdfNode root, NativeGeometryReplayLog? replayLog = null)
    {
        var descriptors = new List<SourceSurfaceDescriptor>();
        var diagnostics = new List<SourceSurfaceExtractionDiagnostic>();
        var unsupported = new List<string>();
        Visit(root, Transform3D.Identity, descriptors, diagnostics, unsupported, replayLog);
        if (root is SdfSubtractNode or SdfUnionNode or SdfIntersectNode)
        {
            diagnostics.Add(new("retention-deferred", "Boolean source-surface extraction inventories primitive surfaces only; retained/discarded classification is deferred."));
        }

        return new(unsupported.Count == 0, descriptors, diagnostics, unsupported);
    }

    private static void Visit(SdfNode node, Transform3D accumulated, List<SourceSurfaceDescriptor> descriptors, List<SourceSurfaceExtractionDiagnostic> diagnostics, List<string> unsupported, NativeGeometryReplayLog? replayLog)
    {
        switch (node)
        {
            case SdfTransformNode transformNode:
                // Row-vector convention: apply the inner transform before its parents.
                Visit(transformNode.Child, Transform3D.Compose(transformNode.Transform, accumulated), descriptors, diagnostics, unsupported, replayLog);
                return;
            case SdfBoxNode box:
                AddBoxDescriptors(box, accumulated, descriptors, replayLog, nameof(SdfBoxNode));
                return;
            case SdfCylinderNode cylinder:
                AddCylinderDescriptors(cylinder, accumulated, descriptors, replayLog, diagnostics, nameof(SdfCylinderNode));
                return;
            case SdfSphereNode:
                descriptors.Add(CreateDescriptor(SurfacePatchFamily.Spherical, "sphere", null, null, accumulated, node, replayLog, FacePatchOrientationRole.Forward));
                return;
            case SdfTorusNode:
                descriptors.Add(CreateDescriptor(SurfacePatchFamily.Toroidal, "torus", null, null, accumulated, node, replayLog, FacePatchOrientationRole.Forward));
                diagnostics.Add(new("torus-materialization-deferred", "Toroidal source surface extracted; downstream materialization remains deferred."));
                return;
            case SdfSubtractNode subtract:
                Visit(subtract.Left, accumulated, descriptors, diagnostics, unsupported, replayLog);
                Visit(subtract.Right, accumulated, descriptors, diagnostics, unsupported, replayLog);
                return;
            case SdfUnionNode union:
                Visit(union.Left, accumulated, descriptors, diagnostics, unsupported, replayLog);
                Visit(union.Right, accumulated, descriptors, diagnostics, unsupported, replayLog);
                return;
            case SdfIntersectNode intersect:
                Visit(intersect.Left, accumulated, descriptors, diagnostics, unsupported, replayLog);
                Visit(intersect.Right, accumulated, descriptors, diagnostics, unsupported, replayLog);
                return;
            default:
                unsupported.Add($"Unsupported CIR node kind for source-surface extraction: {node.Kind}.");
                return;
        }
    }

    private static void AddBoxDescriptors(SdfBoxNode box, Transform3D transform, List<SourceSurfaceDescriptor> descriptors, NativeGeometryReplayLog? replayLog, string owningKind)
    {
        var hx = box.Width * 0.5d;
        var hy = box.Height * 0.5d;
        var hz = box.Depth * 0.5d;
        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Planar, "top", CreateBoundedPatch(transform, new(-hx, -hy, hz), new(hx, -hy, hz), new(hx, hy, hz), new(-hx, hy, hz)), null, transform, SdfNodeKind.Box, replayLog, FacePatchOrientationRole.Forward, owningKind));
        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Planar, "bottom", CreateBoundedPatch(transform, new(-hx, hy, -hz), new(hx, hy, -hz), new(hx, -hy, -hz), new(-hx, -hy, -hz)), null, transform, SdfNodeKind.Box, replayLog, FacePatchOrientationRole.Forward, owningKind));
        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Planar, "left", CreateBoundedPatch(transform, new(-hx, -hy, -hz), new(-hx, hy, -hz), new(-hx, hy, hz), new(-hx, -hy, hz)), null, transform, SdfNodeKind.Box, replayLog, FacePatchOrientationRole.Forward, owningKind));
        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Planar, "right", CreateBoundedPatch(transform, new(hx, -hy, hz), new(hx, hy, hz), new(hx, hy, -hz), new(hx, -hy, -hz)), null, transform, SdfNodeKind.Box, replayLog, FacePatchOrientationRole.Forward, owningKind));
        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Planar, "front", CreateBoundedPatch(transform, new(-hx, hy, -hz), new(hx, hy, -hz), new(hx, hy, hz), new(-hx, hy, hz)), null, transform, SdfNodeKind.Box, replayLog, FacePatchOrientationRole.Forward, owningKind));
        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Planar, "back", CreateBoundedPatch(transform, new(-hx, -hy, hz), new(hx, -hy, hz), new(hx, -hy, -hz), new(-hx, -hy, -hz)), null, transform, SdfNodeKind.Box, replayLog, FacePatchOrientationRole.Forward, owningKind));
    }

    private static void AddCylinderDescriptors(SdfCylinderNode cylinder, Transform3D transform, List<SourceSurfaceDescriptor> descriptors, NativeGeometryReplayLog? replayLog, List<SourceSurfaceExtractionDiagnostic> diagnostics, string owningKind)
    {
        var sideEvidence = TryCreateCylindricalSideGeometryEvidence(cylinder, transform, out var sideDiagnostic);
        if (sideDiagnostic is not null)
        {
            diagnostics.Add(sideDiagnostic);
        }

        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Cylindrical, "side", null, sideEvidence, transform, SdfNodeKind.Cylinder, replayLog, FacePatchOrientationRole.Forward, owningKind));
        var topCap = TryCreateCircularCapGeometry(cylinder, transform, isTopCap: true, out var topDiagnostic);
        var bottomCap = TryCreateCircularCapGeometry(cylinder, transform, isTopCap: false, out var bottomDiagnostic);
        if (topDiagnostic is not null)
        {
            diagnostics.Add(topDiagnostic);
        }

        if (bottomDiagnostic is not null)
        {
            diagnostics.Add(bottomDiagnostic);
        }

        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Planar, "cap-top", topCap, null, transform, SdfNodeKind.Cylinder, replayLog, FacePatchOrientationRole.Forward, owningKind));
        descriptors.Add(CreateDescriptor(SurfacePatchFamily.Planar, "cap-bottom", bottomCap, null, transform, SdfNodeKind.Cylinder, replayLog, FacePatchOrientationRole.Reversed, owningKind));
    }

    
    private static BoundedPlanarPatchGeometry CreateBoundedPatch(Transform3D transform, Point3D c00, Point3D c10, Point3D c11, Point3D c01)
    {
        var w00 = transform.Apply(c00);
        var w10 = transform.Apply(c10);
        var w11 = transform.Apply(c11);
        var w01 = transform.Apply(c01);
        return BoundedPlanarPatchGeometry.CreateRectangle(w00, w10, w11, w01, (w10 - w00).Cross(w01 - w00));
    }

    private static BoundedPlanarPatchGeometry? TryCreateCircularCapGeometry(SdfCylinderNode cylinder, Transform3D transform, bool isTopCap, out SourceSurfaceExtractionDiagnostic? diagnostic)
    {
        diagnostic = null;
        var z = (isTopCap ? 1d : -1d) * cylinder.Height * 0.5d;
        var localCenter = new Point3D(0d, 0d, z);
        var localNormal = new Vector3D(0d, 0d, isTopCap ? 1d : -1d);
        var localRadialX = new Vector3D(cylinder.Radius, 0d, 0d);
        var localRadialY = new Vector3D(0d, cylinder.Radius, 0d);

        var worldCenter = transform.Apply(localCenter);
        var worldNormal = transform.Apply(localNormal);
        var worldRadialX = transform.Apply(localRadialX);
        var worldRadialY = transform.Apply(localRadialY);
        var radiusX = worldRadialX.Length;
        var radiusY = worldRadialY.Length;
        var tolerance = 1e-9;
        if (double.Abs(radiusX - radiusY) > tolerance)
        {
            diagnostic = new SourceSurfaceExtractionDiagnostic(
                "cylinder-cap-circular-geometry-deferred",
                "Cylinder cap transformed with non-uniform radial scaling/shear; circular bounded planar geometry omitted under current model.");
            return null;
        }

        return BoundedPlanarPatchGeometry.CreateCircle(worldCenter, worldNormal, radiusX);
    }

    private static CylindricalSurfaceGeometryEvidence? TryCreateCylindricalSideGeometryEvidence(SdfCylinderNode cylinder, Transform3D transform, out SourceSurfaceExtractionDiagnostic? diagnostic)
    {
        diagnostic = null;
        var localBottom = new Point3D(0d, 0d, -cylinder.Height * 0.5d);
        var localTop = new Point3D(0d, 0d, cylinder.Height * 0.5d);
        var worldBottom = transform.Apply(localBottom);
        var worldTop = transform.Apply(localTop);
        var axis = worldTop - worldBottom;
        var height = axis.Length;
        if (height <= 1e-12d)
        {
            diagnostic = new("cylinder-side-geometry-deferred", "Cylinder side transformed to degenerate axis span; cylindrical geometry evidence omitted.");
            return null;
        }

        var worldRadialX = transform.Apply(new Vector3D(cylinder.Radius, 0d, 0d));
        var worldRadialY = transform.Apply(new Vector3D(0d, cylinder.Radius, 0d));
        var radiusX = worldRadialX.Length;
        var radiusY = worldRadialY.Length;
        if (double.Abs(radiusX - radiusY) > 1e-9d)
        {
            diagnostic = new("cylinder-side-geometry-deferred", "Cylinder side transformed with non-uniform radial scaling/shear; canonical circular cylindrical evidence omitted.");
            return null;
        }

        return new CylindricalSurfaceGeometryEvidence(worldBottom, axis, radiusX, height, worldBottom, worldTop);
    }

    private static SourceSurfaceDescriptor CreateDescriptor(SurfacePatchFamily family, string provenanceRole, BoundedPlanarPatchGeometry? boundedPlanarGeometry, CylindricalSurfaceGeometryEvidence? cylindricalGeometryEvidence, Transform3D transform, SdfNodeKind nodeKind, NativeGeometryReplayLog? replayLog, FacePatchOrientationRole orientation, string owningKind)
    {
        var op = replayLog?.Operations.LastOrDefault();
        var placementSuffix = op is null ? "" : $"|placement:{op.ResolvedPlacement.Kind}";
        return new SourceSurfaceDescriptor(family, provenanceRole, boundedPlanarGeometry, cylindricalGeometryEvidence, transform, $"cir:{nodeKind.ToString().ToLowerInvariant()}:{provenanceRole}{placementSuffix}", owningKind, op?.OpIndex, orientation);
    }

    private static SourceSurfaceDescriptor CreateDescriptor(SurfacePatchFamily family, string provenanceRole, BoundedPlanarPatchGeometry? boundedPlanarGeometry, CylindricalSurfaceGeometryEvidence? cylindricalGeometryEvidence, Transform3D transform, SdfNode node, NativeGeometryReplayLog? replayLog, FacePatchOrientationRole orientation, string? owningKind = null)
    {
        var op = replayLog?.Operations.LastOrDefault();
        var placementSuffix = op is null ? "" : $"|placement:{op.ResolvedPlacement.Kind}";
        return new SourceSurfaceDescriptor(family, provenanceRole, boundedPlanarGeometry, cylindricalGeometryEvidence, transform, $"cir:{node.Kind.ToString().ToLowerInvariant()}:{provenanceRole}{placementSuffix}", owningKind ?? node.GetType().Name, op?.OpIndex, orientation);
    }
}
