using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Tests.Brep;

internal static class HardeningRegressionFixtures
{
    internal static PolylineProfile2D CanonicalExtrudeProfile() => PolylineProfile2D.Rectangle(2d, 2d);

    internal static IReadOnlyList<ProfilePoint2D> CanonicalRevolveSupportedProfile =>
    [
        new ProfilePoint2D(2d, 0d),
        new ProfilePoint2D(2d, 5d),
    ];

    internal static IReadOnlyList<ProfilePoint2D> CanonicalRevolveUnsupportedProfile =>
    [
        new ProfilePoint2D(1d, 0d),
        new ProfilePoint2D(1d, 2d),
    ];
    internal static ExtrudeFrame3D CanonicalFrame() =>
        new(
            Point3D.Origin,
            Direction3D.Create(new Vector3D(0d, 0d, 1d)),
            Direction3D.Create(new Vector3D(1d, 0d, 0d)));

    internal static Ray3D TopDownCenterRay() => new(new Point3D(0d, 0d, 5d), Direction3D.Create(new Vector3D(0d, 0d, -1d)));

    internal static Ray3D TopDownEdgeTieRay() => new(new Point3D(1d, 1d, 3d), Direction3D.Create(new Vector3D(0d, 0d, -1d)));
}
