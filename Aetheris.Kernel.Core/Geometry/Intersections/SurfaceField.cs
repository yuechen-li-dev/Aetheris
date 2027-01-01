using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Geometry.Intersections;

/// <summary>
/// A surface as the signed distance to it and the direction that distance grows in. One question serves every surface
/// family, so an intersection is solved the same way whatever it lies between. Not for use from two threads at once: a
/// spline remembers its last foot point as the next start.
/// </summary>
internal sealed class SurfaceField(SurfaceGeometry surface)
{
    private SurfaceParameterPoint? foot;

    public SurfaceGeometry Surface { get; } = surface;

    /// <summary>False on an axis, apex or ring centre, where the nearest point is not unique, and for families without a field.</summary>
    public bool TryAt(Point3D p, out double distance, out Vector3D normal)
    {
        distance = double.NaN; normal = default;
        if (Surface.Plane is { } plane)
        {
            normal = plane.Normal.ToVector(); distance = (p - plane.Origin).Dot(normal);
            return true;
        }
        if (Surface.Cylinder is { } cylinder)
        {
            if (!Radial(p, cylinder.Origin, cylinder.Axis.ToVector(), out _, out var reach, out normal)) return false;
            distance = reach - cylinder.Radius;
            return true;
        }
        if (Surface.Cone is { } cone)
        {
            if (!Radial(p, cone.Apex, cone.Axis.ToVector(), out var axial, out var reach, out var outward)) return false;
            var (sin, cos) = double.SinCos(cone.SemiAngleRadians);
            normal = outward * cos - cone.Axis.ToVector() * (double.CopySign(1, axial) * sin);
            distance = reach * cos - double.Abs(axial) * sin;
            return true;
        }
        if (Surface.Sphere is { } sphere)
        {
            var radial = p - sphere.Center; var length = radial.Length;
            if (length < 1e-12) return false;
            normal = radial * (1 / length); distance = length - sphere.Radius;
            return true;
        }
        if (Surface.Torus is { } torus)
        {
            if (!Radial(p, torus.Center, torus.Axis.ToVector(), out var axial, out var reach, out var outward)) return false;
            var section = outward * (reach - torus.MajorRadius) + torus.Axis.ToVector() * axial; var length = section.Length;
            if (length < 1e-12) return false;
            normal = section * (1 / length); distance = length - torus.MinorRadius;
            return true;
        }
        if (Surface.BSplineSurfaceWithKnots is { } spline)
        {
            var (_, uv, _) = BrepPcurveRecovery.ProjectSplinePoint(spline, p, foot, double.PositiveInfinity);
            foot = uv;
            var (hu, hv) = ((spline.DomainEndU - spline.DomainStartU) * 1e-5, (spline.DomainEndV - spline.DomainStartV) * 1e-5);
            Vector3D Along(double du, double dv) =>
                spline.Evaluate(double.Min(uv.U + du, spline.DomainEndU), double.Min(uv.V + dv, spline.DomainEndV))
                - spline.Evaluate(double.Max(uv.U - du, spline.DomainStartU), double.Max(uv.V - dv, spline.DomainStartV));
            if (!Along(hu, 0).Cross(Along(0, hv)).TryNormalizeNonzero(out normal)) return false;
            // Past the patch's edge the nearest point is on the edge and the gap is not along the normal.
            // The full gap is reported, so that nothing is accepted on a surface that does not reach it.
            var gap = p - spline.Evaluate(uv.U, uv.V); distance = gap.Dot(normal);
            if (gap.Length - double.Abs(distance) > 1e-7) distance = double.CopySign(gap.Length, distance);
            return true;
        }
        return false;
    }

    public double DistanceAt(Point3D p) => TryAt(p, out var distance, out _) ? double.Abs(distance) : double.PositiveInfinity;

    /// <summary>The axis of a surface of revolution; a sphere has one through any point.</summary>
    public static (Point3D Point, Vector3D Direction)? Axis(SurfaceGeometry s) =>
        s.Cylinder is { } c ? (c.Origin, c.Axis.ToVector()) : s.Cone is { } k ? (k.Apex, k.Axis.ToVector()) : s.Torus is { } t ? (t.Center, t.Axis.ToVector()) : null;

    private static bool Radial(Point3D p, Point3D origin, Vector3D axis, out double axial, out double reach, out Vector3D outward)
    {
        var from = p - origin; axial = from.Dot(axis);
        var radial = from - axis * axial; reach = radial.Length;
        outward = reach < 1e-12 ? default : radial * (1 / reach);
        return reach >= 1e-12;
    }
}
