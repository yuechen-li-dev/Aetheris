using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Core.Geometry.Surfaces;

public readonly record struct SurfaceOfRevolutionSurface
{
    public SurfaceOfRevolutionSurface(CurveGeometry directrix, Point3D axisOrigin, Direction3D axisDirection)
        : this(directrix, axisOrigin, axisDirection, null)
    {
    }

    public SurfaceOfRevolutionSurface(CurveGeometry directrix, Point3D axisOrigin, Direction3D axisDirection, ParameterInterval? directrixTrim)
    {
        Directrix = directrix ?? throw new ArgumentNullException(nameof(directrix));
        AxisOrigin = axisOrigin;
        AxisDirection = axisDirection;
        DirectrixTrim = directrixTrim;
    }

    public CurveGeometry Directrix { get; }
    public ParameterInterval? DirectrixTrim { get; }

    public Point3D AxisOrigin { get; }

    public Direction3D AxisDirection { get; }

    internal Vector3D Rotate(Vector3D vector, double angle)
    {
        var axis = AxisDirection.ToVector();
        var axial = axis * vector.Dot(axis);
        var radial = vector - axial;
        var (sin, cos) = double.SinCos(angle);
        return axial + radial * cos + axis.Cross(radial) * sin;
    }
}
