using Aetheris.Kernel.Core.Brep.Tessellation;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>
/// The mesh for tests that ask whether a body closes, faces outward and holds its volume to 0.1%. The STL export
/// setting (0.002 mm, 2 degrees) makes up to ten times the triangles to say the same thing; use it only where the
/// export setting itself is the subject.
/// </summary>
internal static class ClosureMesh
{
    public static DisplayTessellationOptions Options => DisplayTessellationOptions.Default with
        { ChordTolerance = 0.01d, AngularToleranceRadians = double.Pi / 60d, MaximumSegments = 1024 };

    public static SurfaceMeshPolicy Policy => SurfaceMeshPolicy.FromDisplayOptions(Options);
}
