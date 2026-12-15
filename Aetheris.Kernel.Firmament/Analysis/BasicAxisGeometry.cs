using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Analysis;

// Model and imported STEP face numbers belong to different maps. Require an explicit
// mapping and a unique datum binding before giving either consumer basic coordinates.
internal sealed record BasicAxisGeometry(string Primary, string XDatum, string YDatum,
    double X0, double Y0, double X, double Y, double Diameter)
{
    internal static BasicAxisGeometry[] Resolve(BrepBody body, IReadOnlyList<string> references,
        IReadOnlyList<int> walls, int? quantity, Func<string, IReadOnlyList<int>?> datumFaces, Func<int, FaceId?> map)
    {
        if (references is not [var primary, var second, var third]
            || Plane(primary) is not (2, _) || Plane(second) is not { } b || Plane(third) is not { } c
            || (b.Axis, c.Axis) is not ((0, 1) or (1, 0))) return [];

        var (xDatum, yDatum, x0, y0) = b.Axis == 0 ? (second, third, b.Offset, c.Offset)
            : (third, second, c.Offset, b.Offset);
        // A through bore can have several axial wall patches. Never turn these into a pattern.
        var axes = new HashSet<(double X, double Y, double Diameter)>();
        foreach (var entity in walls)
        {
            if (map(entity) is not { } id || !body.TryGetFaceSurface(id, out var surface)
                || surface?.Cylinder is not { } cylinder
                || Math.Abs(cylinder.Axis.ToVector().X) > 1e-10 || Math.Abs(cylinder.Axis.ToVector().Y) > 1e-10)
                return [];
            axes.Add((cylinder.Origin.X, cylinder.Origin.Y, 2 * cylinder.Radius));
        }
        if ((quantity is { } count && axes.Count != count)
            || axes.DistinctBy(a => (a.X, a.Y)).Count() != axes.Count) return [];
        return axes.OrderBy(a => a.Y).ThenBy(a => a.X)
            .Select(a => new BasicAxisGeometry(primary, xDatum, yDatum, x0, y0, a.X, a.Y, a.Diameter)).ToArray();

        (int Axis, double Offset)? Plane(string label)
        {
            if (datumFaces(label) is not { } faces) return null;
            (int Axis, double Offset)? support = null;
            foreach (var entity in faces)
            {
                if (map(entity) is not { } id || !body.TryGetFaceSurface(id, out var surface)
                    || surface?.Plane is not { } plane) return null;
                var n = plane.Normal.ToVector();
                double[] normal = [n.X, n.Y, n.Z];
                double[] origin = [plane.Origin.X, plane.Origin.Y, plane.Origin.Z];
                var axis = Array.FindIndex(normal, v => Math.Abs(v) > 1e-10);
                if (axis < 0 || normal.Count(v => Math.Abs(v) > 1e-10) != 1
                    || support is { } other && (axis != other.Axis || Math.Abs(origin[axis] - other.Offset) > 1e-9)) return null;
                support = (axis, origin[axis]);
            }
            return support;
        }
    }
}
