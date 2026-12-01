using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Core.Brep.Features;

internal readonly record struct CoaxialChamferSection(double DiskRadius, double ContactRadius, double ContactStation);

internal static class CoaxialChamfer
{
    /// <summary>Solve both ends of the bevel in the axial section of a sphere and a disk.</summary>
    internal static KernelResult<CoaxialChamferSection> OnSphericalCap(double radius, double planeStation,
        double distance, double? sideDistance, double? angle, double tolerance)
    {
        var offset = double.Abs(planeStation);
        if (!double.IsFinite(radius) || !(radius > offset))
            return Failure("The disk must cut the sphere in a positive-radius circle.");
        var low = radius - offset;
        var high = radius + offset;
        var squaredRimRadius = low * high;
        var rimRadius = double.IsFinite(squaredRimRadius) ? double.Sqrt(squaredRimRadius) : double.Sqrt(low) * double.Sqrt(high);
        if (!double.IsFinite(rimRadius) || rimRadius <= tolerance || !double.IsFinite(distance)
            || distance <= tolerance || distance > rimRadius)
            return Failure("The setback on the disk must be positive and cannot pass its center.");

        var startRadius = rimRadius - distance;
        if (startRadius is > 0 && startRadius <= tolerance)
            return Failure("The remaining positive disk radius is below construction tolerance.");

        double endRadius;
        double endStation;
        if (sideDistance is { } chord && angle is null)
        {
            if (!double.IsFinite(chord) || chord <= tolerance || chord >= 2d * radius)
                return Failure("The spherical setback must be a positive chord on the retained cap.");
            var latitude = double.Atan2(planeStation, rimRadius) + 2d * double.Asin(chord / (2d * radius));
            if (latitude >= double.Pi / 2d)
                return Failure("The spherical setback must leave a spherical cap beyond the bevel.");
            endRadius = radius * double.Cos(latitude);
            endStation = radius * double.Sin(latitude);
        }
        else if (angle is { } inclination && sideDistance is null)
        {
            if (!double.IsFinite(inclination) || inclination <= 0d || inclination >= double.Pi / 2d)
                return Failure("The angle from the disk must be between 0deg and 90deg.");
            var (up, outward) = double.SinCos(inclination);
            var projection = startRadius * outward + planeStation * up;
            var power = distance * (rimRadius + startRadius);
            var root = double.Hypot(projection, double.Sqrt(power));
            var travel = projection >= 0d ? power / (root + projection) : root - projection;
            endRadius = startRadius + travel * outward;
            endStation = planeStation + travel * up;
        }
        else return Failure("Supply either a spherical setback or an angle from the disk.");

        if (!double.IsFinite(endRadius) || !double.IsFinite(endStation) || endRadius <= tolerance
            || endStation - planeStation <= tolerance || radius - endStation <= tolerance)
            return Failure("The chamfer must leave a distinct positive-radius junction and a spherical cap.");
        return KernelResult<CoaxialChamferSection>.Success(new(startRadius, endRadius, endStation));
    }

    private static KernelResult<CoaxialChamferSection> Failure(string detail) =>
        KernelResult<CoaxialChamferSection>.Failure([
            new(KernelDiagnosticCode.InvalidArgument, KernelDiagnosticSeverity.Error, detail, "chamfer-rim-invalid")]);
}
