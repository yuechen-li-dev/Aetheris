using Aetheris.FreeCad;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Interop;

/// <summary>An operand in millimetres. STEP files are read anew at query time.</summary>
public sealed class CadShape
{
    private CadShape(object spec) => Spec = spec;
    internal object Spec { get; }
    internal static double[] XYZ(Point3D p) => [p.X, p.Y, p.Z];
    private static double[] Axis(Vector3D? axis) => axis is { } a ? [a.X, a.Y, a.Z] : [0, 0, 1];

    public static CadShape Step(string path, string? sha256 = null) =>
        new(new { kind = "step", path = Path.GetFullPath(path), sha256 });
    public static CadShape Step(QualifiedPart part) => Step(part.Path, part.Ap242Sha256);
    public static CadShape Point(Point3D position) => new(new { kind = "point", position = XYZ(position) });
    public static CadShape Box(double x, double y, double z, Point3D corner = default, Vector3D? axis = null) =>
        new(new { kind = "box", size = new[] { x, y, z }, @base = XYZ(corner), axis = Axis(axis) });
    public static CadShape Cylinder(double radius, double height, Point3D origin = default, Vector3D? axis = null) =>
        new(new { kind = "cylinder", radius, height, @base = XYZ(origin), axis = Axis(axis) });
    public static CadShape Sphere(double radius, Point3D center = default) =>
        new(new { kind = "sphere", radius, @base = XYZ(center) });
    public static CadShape Torus(double major, double minor, Point3D center = default, Vector3D? axis = null) =>
        new(new { kind = "torus", major, minor, @base = XYZ(center), axis = Axis(axis) });
    public static CadShape Spline(BSpline3Curve curve) => new(FreeCadClient.Spline(curve));
}
