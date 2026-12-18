using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanSphericalVoid(string name,
        string outerName, BoundarySphere outer, string innerName, BoundarySphere inner)
    {
        if ((inner.Center - outer.Center).Length + inner.Radius >= outer.Radius - LinearTolerance)
            return Fail("spherical-void-containment", "The void sphere must be strictly inside the stock sphere.");

        return KernelResult<BoundaryComposePlan>.Success(new(name,
            [Whole(outerName, outer, false), Whole(innerName, inner, true)]) { VoidFaceCount = 1 });

        static BoundaryComposeFace Whole(string guide, BoundarySphere sphere, bool reverse) => new(guide, guide,
            SurfaceGeometry.FromSphere(new SphereSurface(sphere.Center, Up, sphere.Radius, XAxis)), [], ReverseSurface: reverse);
    }

    internal static KernelResult<BoundaryComposePlan> PlanClippedSphericalVoid(string name,
        string outerName, BoundarySphere outer, string innerName, BoundarySphere inner,
        string planeName, BoundaryPlane plane)
    {
        var hollow = PlanSphericalVoid(name, outerName, outer, innerName, inner);
        if (!hollow.IsSuccess) return hollow;

        // The plane normal points into the retained half-space for both Above and Below.
        var normal = plane.Normal.ToVector();
        var outerOffset = (plane.Origin - outer.Center).Dot(normal);
        var innerOffset = (plane.Origin - inner.Center).Dot(normal);
        if (double.Abs(outerOffset) >= outer.Radius - LinearTolerance)
            return Fail("intersection-invalid", "The clipping plane must cut the outer sphere in a circle.");
        if (double.Abs(double.Abs(innerOffset) - inner.Radius) <= LinearTolerance)
            return Fail("spherical-void-tangent", "The clipping plane must clear the inner pole or cut a positive-radius opening.");

        var reference = TransverseReference(plane.Normal);
        BoundaryEdge Rim(string guide, BoundarySphere sphere, double offset) =>
            BoundaryEdge.Circle(guide + ".Rim", new(sphere.Center + normal * offset,
                plane.Normal, CircleRadius(sphere.Radius, offset), reference));
        BoundaryComposeFace Wall(string guide, BoundarySphere sphere, BoundaryEdge rim, bool reverse) =>
            SphericalFace(new(guide, guide, rim.Name, BoundaryKeep.Above, planeName, reverse), sphere, rim, true);

        var outerRim = Rim(outerName, outer, outerOffset);
        var wall = Wall(outerName, outer, outerRim, false);
        var lid = new BoundaryComposeFace(planeName, planeName,
            SurfaceGeometry.FromPlane(new PlaneSurface(plane.Origin, plane.Normal, reference)),
            [], [outerRim.Backward], ReverseSurface: true);
        if (innerOffset < -inner.Radius)
            return KernelResult<BoundaryComposePlan>.Success(new(name, [wall, lid, hollow.Value.Faces[1]]) { VoidFaceCount = 1 });
        if (innerOffset > inner.Radius)
            return KernelResult<BoundaryComposePlan>.Success(new(name, [wall, lid]));

        var innerRim = Rim(innerName, inner, innerOffset);
        return KernelResult<BoundaryComposePlan>.Success(new(name,
            [wall, lid with { SecondTrim = [innerRim.Forward] }, Wall(innerName, inner, innerRim, true)]));
    }

    internal static KernelResult<BoundaryComposePlan> PlanSphereCluster(string name,
        IReadOnlyList<(string Name, BoundarySphere Sphere)> guides, BoundaryPlane? section)
    {
        if (guides.Count is < 3 or > 64)
            return Fail("sphere-cluster-count", "Use 3–64 spheres in a coplanar cluster.");

        var balls = guides.Select(guide => guide.Sphere).ToArray();
        var origin = balls[0].Center;
        var baseline = balls[1].Center - origin;
        if (!Direction3D.TryCreate(baseline, out var baselineAxis))
            return Fail("sphere-cluster-coincident", "The sphere centers must be distinct.");
        var normal = balls.Select(ball => baseline.Cross(ball.Center - origin)).MaxBy(vector => vector.Length);
        var axis = section?.Normal ?? (normal.Length > LinearTolerance * baseline.Length
            ? Direction3D.Create(normal)
            : Direction3D.Create(baseline.Cross(TransverseReference(baselineAxis).ToVector())));
        var n = axis.ToVector();
        if (balls.Any(ball => double.Abs((ball.Center - (section?.Origin ?? origin)).Dot(n)) > LinearTolerance))
            return Fail("sphere-cluster-nonplanar", "All sphere centers must lie in the same plane, or on the supplied section plane.");

        var upper = balls.Select(_ => new List<BoundaryUse>()).ToArray();
        var lower = balls.Select(_ => new List<BoundaryUse>()).ToArray();
        var caps = balls.Select(_ => new List<(Vector3D Direction, double Angle)>()).ToArray();
        var neighbors = balls.Select(_ => new List<int>()).ToArray();
        for (var i = 0; i < balls.Length; i++)
        for (var j = i + 1; j < balls.Length; j++)
        {
            var difference = balls[j].Center - balls[i].Center;
            var distance = difference.Length;
            var sum = balls[i].Radius + balls[j].Radius;
            if (distance > sum + LinearTolerance) continue;
            if (distance >= sum - LinearTolerance || distance <= double.Abs(balls[i].Radius - balls[j].Radius) + LinearTolerance)
                return Fail("sphere-cluster-intersection", "Each neighboring pair must overlap transversely without containment or tangency.");

            var direction = difference / distance;
            var offset = 0.5d * (distance + (balls[i].Radius - balls[j].Radius) / distance * sum);
            var radius = CircleRadius(balls[i].Radius, offset);
            if (!(radius > LinearTolerance) || !AdmitCap(i, direction, offset) || !AdmitCap(j, -direction, distance - offset))
                return Fail("sphere-cluster-overlap", "Neighboring overlap caps on each sphere must be smaller than a hemisphere and clear one another.");

            var basis = Direction3D.Create(n.Cross(direction));
            var circle = new Circle3Curve(balls[i].Center + direction * offset, Direction3D.Create(direction), radius, basis);
            var start = circle.Center + basis.ToVector() * radius;
            var end = circle.Center - basis.ToVector() * radius;
            var label = guides[i].Name + "_" + guides[j].Name;
            var top = new BoundaryEdge(label + ".UpperRim", CurveGeometry.FromCircle(circle), new(0d, double.Pi), start, end);
            upper[i].Add(top.Backward);
            upper[j].Add(top.Forward);
            if (section is null)
            {
                var bottom = new BoundaryEdge(label + ".LowerRim", CurveGeometry.FromCircle(circle), new(double.Pi, double.Tau), end, start);
                lower[i].Add(bottom.Backward);
                lower[j].Add(bottom.Forward);
            }
            neighbors[i].Add(j);
            neighbors[j].Add(i);
        }

        var pending = new Queue<int>();
        var reached = new HashSet<int> { 0 };
        pending.Enqueue(0);
        while (pending.TryDequeue(out var index))
            foreach (var neighbor in neighbors[index])
                if (reached.Add(neighbor)) pending.Enqueue(neighbor);
        if (reached.Count != balls.Length)
            return Fail("sphere-cluster-disconnected", "The spheres must form a connected cluster through their circular junctions.");

        var faces = new List<BoundaryComposeFace>();
        var floor = new List<BoundaryUse>();
        var reference = TransverseReference(axis);
        var x = Direction3D.Create(reference.ToVector() - n * reference.ToVector().Dot(n));
        var y = n.Cross(x.ToVector());
        for (var i = 0; i < balls.Length; i++)
        {
            var ball = balls[i];
            var equator = new Circle3Curve(ball.Center, axis, ball.Radius, x);
            var ends = upper[i].SelectMany(use => new[] { use.Edge.Start, use.Edge.End }).Select(point =>
            {
                var vector = point - ball.Center;
                return (Point: point, Angle: double.Atan2(vector.Dot(y), vector.Dot(x.ToVector())));
            }).OrderBy(end => end.Angle).ToArray();
            for (var k = 0; k < ends.Length; k++)
            {
                var (start, from) = ends[k];
                var (end, to) = k + 1 < ends.Length ? ends[k + 1] : (ends[0].Point, ends[0].Angle + double.Tau);
                var middle = equator.Evaluate((from + to) / 2d);
                if (neighbors[i].Any(j => (middle - balls[j].Center).Length < balls[j].Radius)) continue;
                var arc = new BoundaryEdge(null, CurveGeometry.FromCircle(equator), new(from, to), start, end);
                upper[i].Add(arc.Forward);
                if (section is null) lower[i].Add(arc.Backward);
                else floor.Add(arc.Backward);
            }
            var support = SurfaceGeometry.FromSphere(new SphereSurface(ball.Center, axis, ball.Radius, x));
            if (OrderSphereLoop(upper[i]) is not { } top)
                return Fail("sphere-cluster-trim", $"Sphere '{guides[i].Name}' has no single upper trim loop.");
            faces.Add(new(guides[i].Name + ".Upper", guides[i].Name, support, [], top));
            if (section is null)
            {
                if (OrderSphereLoop(lower[i]) is not { } bottom)
                    return Fail("sphere-cluster-trim", $"Sphere '{guides[i].Name}' has no single lower trim loop.");
                faces.Add(new(guides[i].Name + ".Lower", guides[i].Name, support, [], bottom));
            }
        }
        if (section is { } plane)
        {
            if (OrderSphereLoop(floor) is not { } outline)
                return Fail("sphere-cluster-section", "A section through the sphere centers must have one exposed perimeter without holes.");
            var support = SurfaceGeometry.FromPlane(new PlaneSurface(plane.Origin, Direction3D.Create(-n), x));
            faces.Add(new("Section", "Section", support, [], outline));
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));

        bool AdmitCap(int index, Vector3D direction, double offset)
        {
            if (!(offset > LinearTolerance)) return false;
            var angle = double.Acos(double.Clamp(offset / balls[index].Radius, -1d, 1d));
            if (caps[index].Any(cap => double.Acos(double.Clamp(direction.Dot(cap.Direction), -1d, 1d))
                <= angle + cap.Angle + LinearTolerance / balls[index].Radius)) return false;
            caps[index].Add((direction, angle));
            return true;
        }
    }

    internal static KernelResult<BoundaryComposePlan> PlanReuleauxTetrahedron(string name,
        IReadOnlyList<(string Name, BoundarySphere Sphere)> guides)
    {
        var centers = guides.Select(guide => guide.Sphere.Center).ToArray();
        var side = guides[0].Sphere.Radius;
        if (guides.Any(guide => double.Abs(guide.Sphere.Radius - side) > LinearTolerance))
            return Fail("reuleaux-tetrahedron-radii", "The four radii must equal the side length of the tetrahedron.");
        var uses = centers.Select(_ => new List<BoundaryUse>()).ToArray();
        for (var i = 0; i < centers.Length; i++)
        for (var j = i + 1; j < centers.Length; j++)
        {
            var delta = centers[j] - centers[i];
            if (double.Abs(delta.Length - side) > LinearTolerance)
                return Fail("reuleaux-tetrahedron-centers", "The four centers must form a regular tetrahedron of side length equal to the sphere radii.");
            var middle = centers[i] + delta / 2d;
            var endpoints = centers.Where((_, k) => k != i && k != j).ToArray();
            var a = endpoints[0] - middle;
            var b = endpoints[1] - middle;
            var sweep = a.Cross(b);
            if (!Direction3D.TryCreate(sweep, out var axis))
                return Fail("reuleaux-tetrahedron-centers", "The four centers must form a nondegenerate regular tetrahedron.");
            var circle = new Circle3Curve(middle, axis, side * double.Sqrt(3d) / 2d, Direction3D.Create(a));
            var edge = new BoundaryEdge(guides[i].Name + "_" + guides[j].Name + ".Rim", CurveGeometry.FromCircle(circle),
                new(0d, double.Atan2(sweep.Length, a.Dot(b))), endpoints[0], endpoints[1]);
            var positive = axis.ToVector().Dot(delta) > 0d;
            uses[i].Add(positive ? edge.Forward : edge.Backward);
            uses[j].Add(positive ? edge.Backward : edge.Forward);
        }

        var centroid = centers[0] + centers.Aggregate(Vector3D.Zero, (sum, center) => sum + (center - centers[0])) / centers.Length;
        var faces = new List<BoundaryComposeFace>();
        for (var i = 0; i < centers.Length; i++)
        {
            var axis = Direction3D.Create(centroid - centers[i]);
            var support = SurfaceGeometry.FromSphere(new SphereSurface(centers[i], axis, guides[i].Sphere.Radius, TransverseReference(axis)));
            if (OrderSphereLoop(uses[i]) is not { } outline)
                return Fail("reuleaux-tetrahedron-trim", "The three circular edges of each sphere must close.");
            faces.Add(new(guides[i].Name, guides[i].Name, support, [], outline));
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));
    }

    private static BoundaryUse[]? OrderSphereLoop(IReadOnlyList<BoundaryUse> uses)
    {
        if (uses.Count < 2) return null;
        var outgoing = new Dictionary<Point3D, BoundaryUse>();
        foreach (var use in uses)
            if (!outgoing.TryAdd(use.Reversed ? use.Edge.End : use.Edge.Start, use)) return null;
        var start = outgoing.Keys.First();
        var next = start;
        var ordered = new List<BoundaryUse>(uses.Count);
        while (outgoing.Remove(next, out var edge))
        {
            ordered.Add(edge);
            next = edge.Reversed ? edge.Edge.Start : edge.Edge.End;
        }
        return next == start && outgoing.Count == 0 ? ordered.ToArray() : null;
    }
}
