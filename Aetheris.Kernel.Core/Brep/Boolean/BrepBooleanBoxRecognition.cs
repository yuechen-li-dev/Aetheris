using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Brep.Boolean;

public static class BrepBooleanBoxRecognition
{
    public static bool TryRecognizeAxisAlignedBox(BrepBody body, ToleranceContext tolerance, out AxisAlignedBoxExtents extents, out string reason)
    {
        extents = default;
        reason = string.Empty;

        if (body.Topology.Vertices.Count() != 8 || body.Topology.Edges.Count() != 12 || body.Topology.Faces.Count() != 6)
        {
            reason = "topology does not match M08 box counts.";
            return false;
        }

        var profile = BrepRecognitionProfile.Scan(body, tolerance);
        if (profile.FaceCount != 6)
        {
            reason = "box recognition requires exactly six face bindings.";
            return false;
        }
        
        if (!profile.IsSingleSurface || profile.PrimarySurfaceKind != SurfaceGeometryKind.Plane)
        {
            reason = "box recognition requires planar surfaces for all faces.";
            return false;
        }

        if (body.Bindings.EdgeBindings.Count() != 12)
        {
            reason = "box recognition requires exactly twelve edge bindings.";
            return false;
        }

        foreach (var edgeBinding in body.Bindings.EdgeBindings)
        {
            var edgeCurve = body.Geometry.GetCurve(edgeBinding.CurveGeometryId);
            if (edgeCurve.Kind != CurveGeometryKind.Line3)
            {
                reason = "box recognition requires line curves on all edges.";
                return false;
            }
        }

        var hasXMin = false;
        var hasXMax = false;
        var hasYMin = false;
        var hasYMax = false;
        var hasZMin = false;
        var hasZMax = false;

        var minX = 0d;
        var maxX = 0d;
        var minY = 0d;
        var maxY = 0d;
        var minZ = 0d;
        var maxZ = 0d;

        foreach (var binding in body.Bindings.FaceBindings)
        {
            var surface = body.Geometry.GetSurface(binding.SurfaceGeometryId);
            if (surface.Plane is null)
            {
                reason = "box recognition requires planar surfaces for all faces.";
                return false;
            }

            var normal = surface.Plane.Value.Normal;
            if (ToleranceMath.AlmostEqual(normal.X, -1d, tolerance) && ToleranceMath.AlmostZero(normal.Y, tolerance) && ToleranceMath.AlmostZero(normal.Z, tolerance))
            {
                minX = surface.Plane.Value.Origin.X;
                hasXMin = true;
            }
            else if (ToleranceMath.AlmostEqual(normal.X, 1d, tolerance) && ToleranceMath.AlmostZero(normal.Y, tolerance) && ToleranceMath.AlmostZero(normal.Z, tolerance))
            {
                maxX = surface.Plane.Value.Origin.X;
                hasXMax = true;
            }
            else if (ToleranceMath.AlmostEqual(normal.Y, -1d, tolerance) && ToleranceMath.AlmostZero(normal.X, tolerance) && ToleranceMath.AlmostZero(normal.Z, tolerance))
            {
                minY = surface.Plane.Value.Origin.Y;
                hasYMin = true;
            }
            else if (ToleranceMath.AlmostEqual(normal.Y, 1d, tolerance) && ToleranceMath.AlmostZero(normal.X, tolerance) && ToleranceMath.AlmostZero(normal.Z, tolerance))
            {
                maxY = surface.Plane.Value.Origin.Y;
                hasYMax = true;
            }
            else if (ToleranceMath.AlmostEqual(normal.Z, -1d, tolerance) && ToleranceMath.AlmostZero(normal.X, tolerance) && ToleranceMath.AlmostZero(normal.Y, tolerance))
            {
                minZ = surface.Plane.Value.Origin.Z;
                hasZMin = true;
            }
            else if (ToleranceMath.AlmostEqual(normal.Z, 1d, tolerance) && ToleranceMath.AlmostZero(normal.X, tolerance) && ToleranceMath.AlmostZero(normal.Y, tolerance))
            {
                maxZ = surface.Plane.Value.Origin.Z;
                hasZMax = true;
            }
            else
            {
                reason = "face normals are not axis-aligned as required for bounded boolean family boxes.";
                return false;
            }
        }

        if (!(hasXMin && hasXMax && hasYMin && hasYMax && hasZMin && hasZMax))
        {
            reason = "box recognition requires ±X/±Y/±Z face normals.";
            return false;
        }

        extents = new AxisAlignedBoxExtents(minX, maxX, minY, maxY, minZ, maxZ);
        if (!extents.HasPositiveVolume(tolerance))
        {
            reason = "recognized extents do not have positive volume.";
            return false;
        }

        return true;
    }

    public static KernelResult<BrepBody> CreateBoxFromExtents(AxisAlignedBoxExtents extents)
    {
        var width = extents.MaxX - extents.MinX;
        var height = extents.MaxY - extents.MinY;
        var depth = extents.MaxZ - extents.MinZ;
        var create = BrepPrimitives.CreateBox(width, height, depth);
        if (!create.IsSuccess)
        {
            return create;
        }

        var center = new Vector3D((extents.MinX + extents.MaxX) * 0.5d, (extents.MinY + extents.MaxY) * 0.5d, (extents.MinZ + extents.MaxZ) * 0.5d);
        var translatedGeometry = new BrepGeometryStore();

        foreach (var curve in create.Value.Geometry.Curves)
        {
            translatedGeometry.AddCurve(curve.Key, curve.Value.Kind == CurveGeometryKind.Line3 && curve.Value.Line3 is Line3Curve line
                ? CurveGeometry.FromLine(new Line3Curve(line.Origin + center, line.Direction))
                : curve.Value);
        }

        foreach (var surface in create.Value.Geometry.Surfaces)
        {
            translatedGeometry.AddSurface(surface.Key, surface.Value.Kind == SurfaceGeometryKind.Plane && surface.Value.Plane is PlaneSurface plane
                ? SurfaceGeometry.FromPlane(new PlaneSurface(plane.Origin + center, plane.Normal, plane.UAxis))
                : surface.Value);
        }

        return KernelResult<BrepBody>.Success(new BrepBody(create.Value.Topology, translatedGeometry, create.Value.Bindings), create.Diagnostics);
    }
}
