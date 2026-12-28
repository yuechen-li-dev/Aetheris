namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>The section of a hole through a Box: its shaft and the recess at its mouth.</summary>
internal sealed record BoxThroughHole(
    string FeatureId,
    double CenterX,
    double CenterY,
    double Radius,
    double? CounterboreRadius = null,
    double? CounterboreDepth = null,
    double? CountersinkRadius = null,
    double? CountersinkAngleDegrees = null)
{
    public bool IsCounterbore => CounterboreRadius is not null;
    public bool IsCountersink => CountersinkRadius is not null;
    public double EntryRadius => CountersinkRadius ?? CounterboreRadius ?? Radius;
    public double? ReliefDepth => CounterboreDepth ?? (CountersinkRadius is { } radius && CountersinkAngleDegrees is { } angle
        ? (radius - Radius) / System.Math.Tan(angle * System.Math.PI / 360d) : null);
    public double RemovedVolume(double height) => System.Math.PI * Radius * Radius * height
        + (IsCounterbore ? System.Math.PI * (EntryRadius * EntryRadius - Radius * Radius) * ReliefDepth!.Value : 0d)
        + (IsCountersink ? System.Math.PI / 3d * (EntryRadius - Radius) * (EntryRadius + 2d * Radius) * ReliefDepth!.Value : 0d);
}
