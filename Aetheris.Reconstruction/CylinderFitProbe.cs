using Aetheris.Kernel.Core.Math;

namespace Aetheris.Reconstruction;

/// <summary>Source triangle indices are zero based. A radial fit never certifies coverage, caps or topology.</summary>
public sealed record CylinderFitReport(string Status, double Tolerance, Point3D? AxisPoint, Vector3D Axis,
    double? Radius, double? VertexRms, double? MaximumVertexResidual, double? MaximumFacetResidual,
    int[] UnresolvedTriangles)
{
    public bool Promoted => false;
}

/// <summary>Fit the side wall of a single cylinder with supplied axis direction, in source units.</summary>
public static class CylinderFitProbe
{
    public static CylinderFitReport Measure(TriangleSurfaceMesh mesh, Direction3D direction, double tolerance)
    {
        if (!(tolerance > 0 && double.IsFinite(tolerance))) throw new ArgumentOutOfRangeException(nameof(tolerance));
        var axis = direction.ToVector();
        var vertices = mesh.Vertices;
        var triangles = mesh.Triangles;
        CylinderFitReport Refuse(string code) => new(code, tolerance, null, axis, null, null, null, null,
            Enumerable.Range(0, triangles.Count).ToArray());
        if (vertices.Count < 3 || triangles.Count == 0 || !double.IsFinite(axis.Length) || axis.Length < .99 ||
            triangles.Any(t => (uint)t.A >= vertices.Count || (uint)t.B >= vertices.Count || (uint)t.C >= vertices.Count))
            return Refuse("InvalidInput");

        // Eliminate the constant coefficient of the circle by centering the
        // data. Solve the remaining two linear normal equations in the axis plane.
        var u = Direction3D.Create(axis.Cross(double.Abs(axis.Z) < .9 ? new(0,0,1) : new(0,1,0))).ToVector();
        var v = axis.Cross(u);
        var mean = vertices[0] + vertices.Aggregate(new Vector3D(), (sum, p) => sum + (p - vertices[0]) * (1d / vertices.Count));
        double xx = 0, xy = 0, yy = 0, xq = 0, yq = 0, height = 0;
        foreach (var vertex in vertices)
        {
            var delta = vertex - mean;
            var x = u.Dot(delta);
            var y = v.Dot(delta);
            var q = x*x + y*y;
            xx += x*x; xy += x*y; yy += y*y; xq += x*q; yq += y*q;
            height = double.Max(height, double.Abs(axis.Dot(delta)));
        }
        var determinant = xx*yy - xy*xy;
        if (!(determinant > 1e-12 * (xx+yy) * (xx+yy)) || !(height > 0)) return Refuse("Underdetermined");
        var cx = (yy*xq - xy*yq) / (2*determinant);
        var cy = (xx*yq - xy*xq) / (2*determinant);
        var center = mean + u*cx + v*cy;
        var radius = double.Sqrt((xx+yy) / vertices.Count + cx*cx + cy*cy);
        if (!(radius > 0 && double.IsFinite(radius))) return Refuse("IllConditioned");
        var radial = vertices.Select(p => (p - center) - axis * axis.Dot(p - center)).ToArray();
        var errors = radial.Select(p => double.Abs(p.Length - radius)).ToArray();
        var bad = new List<int>();
        double maximum = 0;
        for (var i = 0; i < triangles.Count; ++i)
        {
            var (a, b, c) = triangles[i];
            var x = radial[a]; var y = radial[b]; var z = radial[c];
            // Maximum distance to the axis occurs at a vertex. Minimum occurs
            // on an edge unless the projected triangle covers the axis.
            var ab = axis.Dot(x.Cross(y)); var bc = axis.Dot(y.Cross(z)); var ca = axis.Dot(z.Cross(x));
            var inside = (ab > 0 && bc > 0 && ca > 0) || (ab < 0 && bc < 0 && ca < 0);
            var nearest = inside ? 0 : double.Min(Edge(x,y), double.Min(Edge(y,z), Edge(z,x)));
            var worst = double.Max(radius - nearest, double.Max(errors[a], double.Max(errors[b], errors[c])));
            if (!double.IsFinite(worst)) return Refuse("IllConditioned");
            if (worst > tolerance || (vertices[b]-vertices[a]).Cross(vertices[c]-vertices[a]).Length == 0) bad.Add(i);
            maximum = double.Max(maximum, worst);
        }
        return new(bad.Count == 0 ? "WithinRadialTolerance" : "Unresolved", tolerance, center, axis, radius,
            double.Sqrt(errors.Average(e => e*e)), errors.Max(), maximum, bad.ToArray());

        static double Edge(Vector3D a, Vector3D b)
        {
            var d = b - a;
            return d.LengthSquared == 0 ? a.Length : (a + d * double.Clamp(-a.Dot(d) / d.LengthSquared, 0, 1)).Length;
        }
    }
}
