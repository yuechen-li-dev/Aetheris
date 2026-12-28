using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Brep.Queries;

/// <summary>Measurements on two placed bodies. A positive common volume takes precedence over proximity.</summary>
public sealed record SolidPairMeasurement(double DistanceMm, double CommonVolumeMm3,
    Point3D? FirstWitness, Point3D? SecondWitness, string HostVersion, string KernelVersion,
    string FirstStepSha256, string SecondStepSha256);

/// <summary>An independent reader of a pair of solids in the same coordinate system.</summary>
public interface ISolidPairQuery : IDisposable
{
    SolidPairMeasurement Measure(BrepBody first, BrepBody second);
}
