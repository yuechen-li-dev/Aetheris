using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Brep;

// Box extents and analytic surface records: plain geometry values shared by DFM, draft, lattice fill, void facts and
// STEP normalization. They are not boolean machinery.

public readonly record struct AxisAlignedBoxExtents(double MinX, double MaxX, double MinY, double MaxY, double MinZ, double MaxZ)
{
    public bool HasPositiveVolume(ToleranceContext tolerance)
        => (MaxX - MinX) > tolerance.Linear && (MaxY - MinY) > tolerance.Linear && (MaxZ - MinZ) > tolerance.Linear;

    public bool ApproximatelyEquals(AxisAlignedBoxExtents other, ToleranceContext tolerance)
        => ToleranceMath.AlmostEqual(MinX, other.MinX, tolerance)
           && ToleranceMath.AlmostEqual(MaxX, other.MaxX, tolerance)
           && ToleranceMath.AlmostEqual(MinY, other.MinY, tolerance)
           && ToleranceMath.AlmostEqual(MaxY, other.MaxY, tolerance)
           && ToleranceMath.AlmostEqual(MinZ, other.MinZ, tolerance)
           && ToleranceMath.AlmostEqual(MaxZ, other.MaxZ, tolerance);

    public bool Contains(AxisAlignedBoxExtents other, ToleranceContext tolerance)
        => ToleranceMath.LessThanOrAlmostEqual(MinX, other.MinX, tolerance)
           && ToleranceMath.GreaterThanOrAlmostEqual(MaxX, other.MaxX, tolerance)
           && ToleranceMath.LessThanOrAlmostEqual(MinY, other.MinY, tolerance)
           && ToleranceMath.GreaterThanOrAlmostEqual(MaxY, other.MaxY, tolerance)
           && ToleranceMath.LessThanOrAlmostEqual(MinZ, other.MinZ, tolerance)
           && ToleranceMath.GreaterThanOrAlmostEqual(MaxZ, other.MaxZ, tolerance);

    public bool OverlapsWithPositiveVolume(AxisAlignedBoxExtents other, ToleranceContext tolerance)
        => Intersection(this, other) is { } intersection && intersection.HasPositiveVolume(tolerance);

    public static AxisAlignedBoxExtents? Intersection(AxisAlignedBoxExtents a, AxisAlignedBoxExtents b)
    {
        var minX = System.Math.Max(a.MinX, b.MinX);
        var maxX = System.Math.Min(a.MaxX, b.MaxX);
        var minY = System.Math.Max(a.MinY, b.MinY);
        var maxY = System.Math.Min(a.MaxY, b.MaxY);
        var minZ = System.Math.Max(a.MinZ, b.MinZ);
        var maxZ = System.Math.Min(a.MaxZ, b.MaxZ);

        return minX <= maxX && minY <= maxY && minZ <= maxZ
            ? new AxisAlignedBoxExtents(minX, maxX, minY, maxY, minZ, maxZ)
            : null;
    }

    public static AxisAlignedBoxExtents Bounding(AxisAlignedBoxExtents a, AxisAlignedBoxExtents b)
        => new(System.Math.Min(a.MinX, b.MinX), System.Math.Max(a.MaxX, b.MaxX), System.Math.Min(a.MinY, b.MinY), System.Math.Max(a.MaxY, b.MaxY), System.Math.Min(a.MinZ, b.MinZ), System.Math.Max(a.MaxZ, b.MaxZ));

    public static bool UnionIsSingleBox(AxisAlignedBoxExtents a, AxisAlignedBoxExtents b, AxisAlignedBoxExtents bounds, ToleranceContext tolerance)
    {
        var xAligned = ToleranceMath.AlmostEqual(a.MinX, bounds.MinX, tolerance)
            && ToleranceMath.AlmostEqual(a.MaxX, bounds.MaxX, tolerance)
            && ToleranceMath.AlmostEqual(b.MinX, bounds.MinX, tolerance)
            && ToleranceMath.AlmostEqual(b.MaxX, bounds.MaxX, tolerance);
        var yAligned = ToleranceMath.AlmostEqual(a.MinY, bounds.MinY, tolerance)
            && ToleranceMath.AlmostEqual(a.MaxY, bounds.MaxY, tolerance)
            && ToleranceMath.AlmostEqual(b.MinY, bounds.MinY, tolerance)
            && ToleranceMath.AlmostEqual(b.MaxY, bounds.MaxY, tolerance);
        var zAligned = ToleranceMath.AlmostEqual(a.MinZ, bounds.MinZ, tolerance)
            && ToleranceMath.AlmostEqual(a.MaxZ, bounds.MaxZ, tolerance)
            && ToleranceMath.AlmostEqual(b.MinZ, bounds.MinZ, tolerance)
            && ToleranceMath.AlmostEqual(b.MaxZ, bounds.MaxZ, tolerance);

        var alignedAxisCount = (xAligned ? 1 : 0) + (yAligned ? 1 : 0) + (zAligned ? 1 : 0);
        if (alignedAxisCount < 2)
        {
            return false;
        }

        var xTouchOrOverlap = System.Math.Min(a.MaxX, b.MaxX) >= System.Math.Max(a.MinX, b.MinX) - tolerance.Linear;
        var yTouchOrOverlap = System.Math.Min(a.MaxY, b.MaxY) >= System.Math.Max(a.MinY, b.MinY) - tolerance.Linear;
        var zTouchOrOverlap = System.Math.Min(a.MaxZ, b.MaxZ) >= System.Math.Max(a.MinZ, b.MinZ) - tolerance.Linear;

        if (!xAligned && !xTouchOrOverlap)
        {
            return false;
        }

        if (!yAligned && !yTouchOrOverlap)
        {
            return false;
        }

        if (!zAligned && !zTouchOrOverlap)
        {
            return false;
        }

        return true;
    }
}

public readonly record struct RecognizedCylinder(
    Point3D AxisOrigin,
    Direction3D Axis,
    double Radius,
    double MinAxisParameter,
    double MaxAxisParameter)
{
    public double Height => MaxAxisParameter - MinAxisParameter;

    public Point3D MinCenter => AxisOrigin + (Axis.ToVector() * MinAxisParameter);

    public Point3D MaxCenter => AxisOrigin + (Axis.ToVector() * MaxAxisParameter);
}

public enum AnalyticSurfaceKind
{
    Cylinder,
    Cone,
    Sphere,
    Torus,
}

public readonly record struct RecognizedCone(
    Point3D AxisOrigin,
    Direction3D Axis,
    double MinAxisParameter,
    double MaxAxisParameter,
    double SemiAngleRadians,
    double RadiusAtMinAxisParameter,
    double RadiusAtMaxAxisParameter)
{
    public Point3D MinCenter => AxisOrigin + (Axis.ToVector() * MinAxisParameter);

    public Point3D MaxCenter => AxisOrigin + (Axis.ToVector() * MaxAxisParameter);

    public double MaxRadius => System.Math.Max(RadiusAtMinAxisParameter, RadiusAtMaxAxisParameter);

    public double RadiusScale => double.Tan(SemiAngleRadians);

    public Point3D PointAtAxisParameter(double axisParameter) => AxisOrigin + (Axis.ToVector() * axisParameter);

    public double RadiusAtAxisParameter(double axisParameter) => axisParameter * RadiusScale;
}

public readonly record struct RecognizedSphere(Point3D Center, double Radius);

public readonly record struct RecognizedTorus(Point3D Center, Direction3D Axis, double MajorRadius, double MinorRadius);

public readonly record struct AnalyticSurface(
    AnalyticSurfaceKind Kind,
    RecognizedCylinder? Cylinder = null,
    RecognizedCone? Cone = null,
    RecognizedSphere? Sphere = null,
    RecognizedTorus? Torus = null);
