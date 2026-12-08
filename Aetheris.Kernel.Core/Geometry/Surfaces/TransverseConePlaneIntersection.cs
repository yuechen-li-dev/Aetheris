using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Geometry.Surfaces;

/// <summary>
/// Exact intersection for a plane parallel to the cone axis.
/// </summary>
public static class TransverseConePlaneIntersection
{
    private const double DirectionTolerance = 1e-10d;
    private const double DegeneracyTolerance = 1e-10d;

    public static KernelResult<Hyperbola3Curve> IntersectWorldZ(ConeSurface cone, double worldZ)
    {
        if (!double.IsFinite(worldZ))
        {
            return Failure("World-Z plane coordinate must be finite.", "Geometry.TransverseConePlane.NonFinitePlane");
        }

        var axis = cone.Axis.ToVector();
        var isSignedX = double.Abs(double.Abs(axis.X) - 1d) <= DirectionTolerance
            && double.Abs(axis.Y) <= DirectionTolerance && double.Abs(axis.Z) <= DirectionTolerance;
        var isSignedY = double.Abs(double.Abs(axis.Y) - 1d) <= DirectionTolerance
            && double.Abs(axis.X) <= DirectionTolerance && double.Abs(axis.Z) <= DirectionTolerance;
        if (!isSignedX && !isSignedY)
        {
            return Failure("Only signed-permutation transverse cone axes (+/-X, +/-Y) are admitted.", "Geometry.TransverseConePlane.UnsupportedAxis");
        }

        return IntersectParallel(cone, new(0d, 0d, worldZ), Direction3D.Create(new Vector3D(0d, 0d, 1d)));
    }

    internal static KernelResult<Hyperbola3Curve> IntersectParallel(ConeSurface cone, Point3D planeOrigin, Direction3D planeNormal)
    {
        var normal = planeNormal.ToVector();
        if (double.Abs(cone.Axis.ToVector().Dot(normal)) > DirectionTolerance)
            return Failure("The plane must be parallel to the cone axis.", "Geometry.TransverseConePlane.UnsupportedAxis");

        var offset = (planeOrigin - cone.Apex).Dot(normal);
        if (!double.IsFinite(offset) || double.Abs(offset) <= DegeneracyTolerance)
        {
            return Failure("A plane through the cone apex does not produce a bounded hyperbola trim.", "Geometry.TransverseConePlane.ApexDegeneracy");
        }

        var tangent = double.Tan(cone.SemiAngleRadians);
        if (!double.IsFinite(tangent) || tangent <= DegeneracyTolerance)
        {
            return Failure("Cone semi-angle does not produce a finite transverse hyperbola.", "Geometry.TransverseConePlane.InvalidSemiAngle");
        }

        var center = cone.Apex + normal * offset;
        var semiAxisB = double.Abs(offset);
        var semiAxisA = semiAxisB / tangent;
        try
        {
            // The forward cone sheet v >= 0 is the positive axial branch.
            return KernelResult<Hyperbola3Curve>.Success(new Hyperbola3Curve(
                center,
                planeNormal,
                cone.Axis,
                semiAxisA,
                semiAxisB,
                HyperbolaBranch.PositiveAxisU));
        }
        catch (ArgumentException exception)
        {
            return Failure($"Unable to construct transverse cone hyperbola: {exception.Message}", "Geometry.TransverseConePlane.FrameInvalid");
        }
    }

    private static KernelResult<Hyperbola3Curve> Failure(string message, string source)
        => KernelResult<Hyperbola3Curve>.Failure([
            new KernelDiagnostic(KernelDiagnosticCode.InvalidArgument, KernelDiagnosticSeverity.Error, message, source)]);
}
