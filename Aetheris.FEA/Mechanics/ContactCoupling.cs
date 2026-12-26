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
public sealed record ContactCoupling(string Name, string Kind, int A, int? B, IReadOnlyList<ContactPatch> Patches, Vector3D? Axis = null);

/// <summary>What one contact carries. Force and moment are those the second body puts on the first.</summary>
/// <param name="AlongNewton">Flat: along the first body's outward normal, positive in tension. Round: along the axis.</param>
/// <param name="AcrossNewton">Flat: shear. Round: across the axis.</param>
/// <param name="AboutNewtonMeters">The moment about that normal or axis, through the centre.</param>
/// <param name="LargestSlipMeters">The largest difference between the two bodies' displacements on the contact. Zero is a perfect bond.</param>
public sealed record ContactResult(string Name, string Kind, string Idealization, Vector3D ForceNewton, Vector3D MomentNewtonMeters, Point3D CentreMeters,
    double AreaSquareMeters, double AlongNewton, double AcrossNewton, double AboutNewtonMeters, double LargestSlipMeters);
