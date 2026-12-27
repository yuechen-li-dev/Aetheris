using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>
/// Where two bodies meet: convex polygons in the parameters of one plane or cylinder, in metres. A parameter area times
/// <paramref name="Stretch"/> is an area of the surface. The normal points out of the first body.
/// </summary>
/// <param name="Radius">Null for a plane.</param>
public sealed record ContactPatch(double? Radius, IReadOnlyList<IReadOnlyList<(double U, double V)>> Polygons,
    Func<double, double, (Point3D Point, Vector3D Normal)> At, double Stretch = 1);

/// <summary>A contact that joins two bodies, or holds the first one when there is no second.</summary>
/// <param name="Axis">The axis of a round contact, which its force and moment are resolved along.</param>
public sealed record ContactCoupling(string Name, string Kind, int A, int? B, IReadOnlyList<ContactPatch> Patches, Vector3D? Axis = null)
{
    public string Idealization { get; init; } = "Bonded";

    /// <summary>
    /// The directions, at a point with a given normal, along which the bodies move together and pass force. They are
    /// orthogonal and of unit length. Null passes all three.
    /// </summary>
    public Func<Vector3D, Vector3D[]>? Passes { get; init; }

    /// <summary>Only the normal passes: the bodies slide on each other, and turn if the contact is round.</summary>
    /// <param name="drive">A direction in which the slide is held as well.</param>
    public static Func<Vector3D, Vector3D[]> Sliding(Vector3D? drive = null) => normal =>
    {
        if (drive is not { } along) return [normal];
        var across = along - normal * along.Dot(normal);
        return across.Length < 1e-6 ? [normal] : [normal, across / across.Length];
    };

    /// <summary>All but the turn about the axis passes.</summary>
    public static Func<Vector3D, Vector3D[]> Pin(Vector3D axis) => normal => [normal, axis / axis.Length];

    /// <summary>Round: all but the slide along the axis passes.</summary>
    public static Func<Vector3D, Vector3D[]> Keyed(Vector3D axis) => normal => [normal, (axis / axis.Length).Cross(normal)];
}

/// <summary>What one contact carries. Force and moment are those the second body puts on the first.</summary>
/// <param name="AlongNewton">Flat: along the first body's outward normal, positive in tension. Round: along the axis.</param>
/// <param name="AcrossNewton">Flat: shear. Round: across the axis.</param>
/// <param name="AboutNewtonMeters">The moment about that normal or axis, through the centre.</param>
/// <param name="LargestSlipMeters">The largest difference between the two bodies' displacements on the contact, in the directions that pass force. Zero is perfect.</param>
/// <param name="PullNewton">The part of the normal force that pulls. A real contact without a fastener would open there.</param>
/// <param name="PushNewton">The part of the normal force that presses.</param>
public sealed record ContactResult(string Name, string Kind, string Idealization, Vector3D ForceNewton, Vector3D MomentNewtonMeters, Point3D CentreMeters,
    double AreaSquareMeters, double AlongNewton, double AcrossNewton, double AboutNewtonMeters, double LargestSlipMeters, double PullNewton = 0, double PushNewton = 0);
