using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal sealed record BoundaryDimple(string Name, Point3D Center, double Radius);

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanSphereDimples(string name, BoundarySphere stock,
        IReadOnlyList<BoundaryDimple> dimples)
    {
        if (dimples.Count is < 4 or > 128)
            return Fail("dimple-layout-size", "A spherical pocket layout needs 4–128 sites.");

        var sites = new Direction3D[dimples.Count];
        var rims = new BoundaryEdge[dimples.Count];
        for (var i = 0; i < dimples.Count; i++)
        {
            var dimple = dimples[i];
            var delta = dimple.Center - stock.Center;
            var distance = delta.Length;
            if (!double.IsFinite(dimple.Radius) || dimple.Radius <= LinearTolerance
                || !(distance > stock.Radius) || !(distance - stock.Radius < dimple.Radius - LinearTolerance)
                || !(distance > dimple.Radius) || !Direction3D.TryCreate(delta, out sites[i]))
                return Fail("dimple-intersection", $"Pocket '{dimple.Name}' needs an exterior cutter center and a transverse intersection with the stock sphere.");
            var station = 0.5d * (distance + (stock.Radius - dimple.Radius) / distance * (stock.Radius + dimple.Radius));
            var radius = CircleRadius(stock.Radius, station);
            if (!(station > LinearTolerance) || !double.IsFinite(radius) || radius <= LinearTolerance)
                return Fail("dimple-intersection", $"Pocket '{dimple.Name}' must intersect the stock in a positive-radius outward rim.");
            for (var j = 0; j < i; j++)
            {
                var adjacent = sites[j].ToVector();
                var cosine = sites[i].ToVector().Dot(adjacent);
                var bisection = double.Sqrt(double.Clamp((1d + cosine) / 2d, 0d, 1d));
                var otherRim = rims[j].Curve.Circle3!.Value;
                var otherStation = (otherRim.Center - stock.Center).Dot(adjacent);
                if (double.Min(station, otherStation) <= stock.Radius * bisection + LinearTolerance)
                    return Fail("dimple-clearance", $"Pocket '{dimple.Name}' and '{dimples[j].Name}' need their rims clear of the bisecting plane.");
            }
            rims[i] = BoundaryEdge.Circle(dimple.Name + ".Rim", new(
                stock.Center + sites[i].ToVector() * station, sites[i], radius, TransverseReference(sites[i])));
        }

        // Outward normals of the sites' convex hull are vertices of the
        // spherical Voronoi cells. Each dual edge lies on a great circle.
        var hull = ConvexStockPrimitives.Hull(sites.Select(site => Point3D.Origin + site.ToVector()).ToArray(), 1e-10d);
        if (hull.Count < 4 || hull.Any(face => face.Offset <= 1e-8d))
            return Fail("dimple-layout-coverage", "Cutter directions must enclose the center of the stock sphere.");
        var corners = hull.Select(face => stock.Center + face.Normal * stock.Radius).ToArray();
        var shared = new Dictionary<(int From, int To), BoundaryEdge>();
        var sphere = SurfaceGeometry.FromSphere(new SphereSurface(stock.Center, Up, stock.Radius, XAxis));
        var faces = new List<BoundaryComposeFace>(2 * dimples.Count);
        for (var i = 0; i < sites.Length; i++)
        {
            var axis = sites[i].ToVector();
            var x = TransverseReference(sites[i]).ToVector();
            var y = axis.Cross(x);
            x = y.Cross(axis);
            var cell = Enumerable.Range(0, hull.Count).Where(index => hull[index].Vertices.Contains(i))
                .OrderBy(index => double.Atan2(hull[index].Normal.Dot(y), hull[index].Normal.Dot(x))).ToArray();
            if (cell.Length < 3)
                return Fail("dimple-cell-invalid", $"Pocket '{dimples[i].Name}' needs a bounded spherical cell.");
            var outline = new BoundaryUse[cell.Length];
            for (var j = 0; j < cell.Length; j++)
            {
                var first = cell[j];
                var second = cell[(j + 1) % cell.Length];
                if (shared.TryGetValue((second, first), out var reverse))
                {
                    outline[j] = reverse.Backward;
                    continue;
                }
                var a = hull[first].Normal;
                var b = hull[second].Normal;
                var cross = a.Cross(b);
                if (!Direction3D.TryCreate(cross, out var normal))
                    return Fail("dimple-cell-invalid", "Two chart corners coincide along a shared great circle.");
                var arc = new Circle3Curve(stock.Center, normal, stock.Radius, Direction3D.Create(a));
                var edge = new BoundaryEdge(null, CurveGeometry.FromCircle(arc),
                    new(0d, double.Atan2(cross.Length, a.Dot(b))), corners[first], corners[second]);
                if (!shared.TryAdd((first, second), edge))
                    return Fail("dimple-cell-invalid", "The spherical chart boundary has duplicate directed uses.");
                outline[j] = edge.Forward;
            }
            var dimple = dimples[i];
            var rim = rims[i];
            faces.Add(new(dimple.Name + ".Land", name, sphere, [], outline,
                SecondTrim: [rim.Backward], SecondTrimIsHole: true));
            faces.Add(new(dimple.Name, dimple.Name,
                SurfaceGeometry.FromSphere(new SphereSurface(dimple.Center, Up, dimple.Radius, XAxis)), [],
                [rim.Forward], ReverseSurface: true));
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces)
        {
            PathFinishes = dimples.Select(dimple => ("Pocket", dimple.Name)).ToArray(),
        });
    }
}
