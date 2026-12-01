using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private static KernelResult<BoundaryComposePlan> PlanSphericalCap(string name, IReadOnlyList<BoundaryFaceRequest> faces,
        string trim, string planeName, BoundaryPlane plane, string sphereName, BoundarySphere sphere, BoundaryRimChamfer? chamfer = null)
    {
        var normal = plane.Normal.ToVector();
        var offset = (plane.Origin - sphere.Center).Dot(normal);
        var radius = CircleRadius(sphere.Radius, offset);
        if (!double.IsFinite(radius) || double.Abs(offset) >= sphere.Radius - LinearTolerance || radius <= LinearTolerance)
            return Fail("intersection-invalid", "The plane must cut the sphere in a positive-radius circle.");

        var cap = faces.FirstOrDefault(face => face.Trace == sphereName && face.Operand == planeName
            && face.Keep is BoundaryKeep.Above or BoundaryKeep.Below && face.Trim == trim && !face.Reverse);
        var disk = faces.FirstOrDefault(face => face.Trace == planeName && face.Operand == sphereName
            && face.Keep == BoundaryKeep.Inside && face.Trim == trim);
        if (faces.Count != 2 || cap is null || disk is null || disk.Reverse != (cap.Keep == BoundaryKeep.Above))
            return Fail("cap-faces-invalid", "Trace the spherical cap and the disk inside the sphere. Orient the disk away from the cap.");
        if (chamfer is not null)
            return PlanSphericalCapChamfer(name, plane, sphere, cap, disk, chamfer);

        var reference = TransverseReference(plane.Normal);
        var rim = BoundaryEdge.Circle(trim, new(sphere.Center + normal * offset, plane.Normal, radius, reference));
        var support = SurfaceGeometry.FromPlane(new PlaneSurface(plane.Origin, plane.Normal, reference));
        return KernelResult<BoundaryComposePlan>.Success(new(name,
            [SphericalFace(cap, sphere, rim, cap.Keep == BoundaryKeep.Above),
                new(disk.Name, disk.Trace, support, [], [new(rim, disk.Reverse)], disk.Reverse)]));
    }

    private static KernelResult<BoundaryComposePlan> PlanCurveSet(string name, IReadOnlyList<BoundaryFaceRequest> faces,
        string trim, string first, string second, IReadOnlyDictionary<string, BoundarySphere> spheres,
        IReadOnlyDictionary<string, BoundaryCylinder> cylinders)
    {
        if (TryWall(first, cylinders, out var a))
        {
            if (TryWall(second, cylinders, out var b))
                return PlanCrossedCylinders(name, faces, trim, first[..^5], a, second[..^5], b);
            if (spheres.TryGetValue(second, out var sphere))
                return PlanSphereBore(name, faces, trim, second, sphere, first[..^5], a);
        }
        if (TryWall(second, cylinders, out var cylinder) && spheres.TryGetValue(first, out var ball))
            return PlanSphereBore(name, faces, trim, first, ball, second[..^5], cylinder);
        return Fail("intersection-invalid", "CurveSet3 requires a sphere and cylinder wall, or two cylinder walls.");
    }

    private static bool TryWall(string trace, IReadOnlyDictionary<string, BoundaryCylinder> cylinders, out BoundaryCylinder cylinder)
    {
        cylinder = default;
        return trace.EndsWith(".Wall", StringComparison.Ordinal) && cylinders.TryGetValue(trace[..^5], out cylinder);
    }

    private static KernelResult<BoundaryComposePlan> PlanSphereBore(string name, IReadOnlyList<BoundaryFaceRequest> faces,
        string trim, string sphereName, BoundarySphere sphere, string boreName, BoundaryCylinder bore)
    {
        var shell = faces.FirstOrDefault(face => face.Trace == sphereName && face.Keep == BoundaryKeep.Outside
            && face.Operand == boreName && !face.Reverse && face.Trim == trim);
        var wall = faces.FirstOrDefault(face => face.Trace == boreName + ".Wall" && face.Keep == BoundaryKeep.Inside
            && face.Operand == sphereName && face.Reverse && face.Trim == trim);
        if (faces.Count != 2 || shell is null || wall is null)
            return Fail("bore-faces-invalid", "Trace the sphere outside the bore and the reversed cylinder wall inside the sphere.");

        var axis = bore.Axis.ToVector();
        var displacement = bore.Origin - sphere.Center;
        var station = -displacement.Dot(axis);
        var radialOffset = axis.Cross(displacement).Cross(axis);
        var offset = radialOffset.Length;
        if (!double.IsFinite(offset) || offset >= bore.Radius - LinearTolerance || offset + bore.Radius >= sphere.Radius - LinearTolerance)
            return Fail("bore-support-unsupported", "The bore must cover the sphere axis and clear the sphere silhouette.");
        if (bore.IsFinite && (bore.From >= station - sphere.Radius - LinearTolerance || bore.To <= station + sphere.Radius + LinearTolerance))
            return Fail("bore-support-unsupported", "The cylinder ends must extend past both sphere openings.");

        var x = offset > 0d ? Direction3D.Create(radialOffset / offset) : TransverseReference(bore.Axis);
        var y = Direction3D.Create(axis.Cross(x.ToVector()));
        var boreOrigin = sphere.Center + radialOffset;
        var intersection = new SphereBoreIntersection(sphere, bore, radialOffset, x, y);
        var sectionCount = offset == 0d ? 2 : 4;
        var sectionAngle = double.Tau / sectionCount;
        var stations = Enumerable.Range(0, sectionCount).Select(i => intersection.Sample(i * sectionAngle)).ToArray();
        var upper = new BoundaryEdge[sectionCount];
        var lower = new BoundaryEdge[sectionCount];
        var sphereSeams = new BoundaryEdge[sectionCount];
        var cylinderSeams = new BoundaryEdge[sectionCount];
        var spans = intersection.SplineSpanCount(sectionAngle);
        if (spans > 1024)
            return Fail("bore-trim-unsupported", "The offset bore requires more than the bounded number of STEP trim spans.");
        for (var i = 0; i < sectionCount; i++)
        {
            var start = stations[i];
            var end = stations[(i + 1) % sectionCount];
            var domain = new ParameterInterval(i * sectionAngle, (i + 1) * sectionAngle);
            upper[i] = BoreRim(trim + ".Upper." + (i + 1), 1d, start, end, domain);
            lower[i] = BoreRim(trim + ".Lower." + (i + 1), -1d, start, end, domain);
            var radial = Direction3D.Create(start.Equator - sphere.Center);
            var meridian = new Circle3Curve(sphere.Center, Direction3D.Create(radial.ToVector().Cross(axis)), sphere.Radius, radial);
            var latitude = double.Atan2(start.Height, (start.Equator - sphere.Center).Length);
            sphereSeams[i] = new(null, CurveGeometry.FromCircle(meridian), new(-latitude, latitude), start.Bottom(axis), start.Top(axis));
            cylinderSeams[i] = LineEdge(start.Bottom(axis), start.Top(axis));
        }

        // Open the two periodic surfaces along corresponding meridians. Each
        // patch uses a local UV chart whose seam is outside its angular interval.
        var patches = new List<BoundaryComposeFace>();
        for (var i = 0; i < sectionCount; i++)
        {
            var next = (i + 1) % sectionCount;
            var mid = intersection.Sample((i + 0.5d) * sectionAngle).Equator;
            var sphereReference = Direction3D.Create(mid - sphere.Center);
            var boreReference = Direction3D.Create(mid - boreOrigin);
            var ball = SurfaceGeometry.FromSphere(new SphereSurface(sphere.Center, bore.Axis, sphere.Radius, sphereReference));
            var tube = SurfaceGeometry.FromCylinder(new CylinderSurface(boreOrigin, bore.Axis, bore.Radius, boreReference));
            patches.Add(new(shell.Name + "." + (i + 1), shell.Trace, ball, [],
                [lower[i].Forward, sphereSeams[next].Forward, upper[i].Backward, sphereSeams[i].Backward], AuthoredName: shell.Name));
            patches.Add(new(wall.Name + "." + (i + 1), wall.Trace, tube, [],
                [upper[i].Forward, cylinderSeams[next].Backward, lower[i].Backward, cylinderSeams[i].Forward],
                ReverseSurface: true, AuthoredName: wall.Name));
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, patches));

        BoundaryEdge BoreRim(string edgeName, double sign, BoreSample start, BoreSample end, ParameterInterval domain)
        {
            var p0 = start.Equator + axis * (sign * start.Height);
            var p1 = end.Equator + axis * (sign * end.Height);
            var curve = offset == 0d
                ? CurveGeometry.FromCircle(new(boreOrigin + axis * (sign * start.Height), bore.Axis, bore.Radius, x))
                : CurveGeometry.FromBSpline(intersection.Fit(sign, domain, p0, p1, spans));
            return new(edgeName, curve, domain, p0, p1);
        }
    }

    private readonly record struct BoreSample(Point3D Equator, double Height)
    {
        public Point3D Top(Vector3D axis) => Equator + axis * Height;
        public Point3D Bottom(Vector3D axis) => Equator - axis * Height;
    }

    private sealed class SphereBoreIntersection(BoundarySphere sphere, BoundaryCylinder bore, Vector3D offset,
        Direction3D x, Direction3D y)
    {
        private const double FitError = LinearTolerance * 0.1d;

        private Vector3D Radial(double angle) =>
            offset + (x.ToVector() * double.Cos(angle) + y.ToVector() * double.Sin(angle)) * bore.Radius;

        public BoreSample Sample(double angle)
        {
            var radial = Radial(angle);
            return new(sphere.Center + radial, CircleRadius(sphere.Radius, radial.Length));
        }

        public int SplineSpanCount(double angle)
        {
            if (offset.Length == 0d) return 0;
            // The height is sqrt(q), where q = R² - d² - r² - 2dr cos(t).
            // Bound its fourth derivative by the chain rule, then use the
            // cubic Hermite remainder h^4 max(|P''''|) / 384.
            var h = CircleRadius(sphere.Radius, offset.Length + bore.Radius);
            var m = 2d * offset.Length * bore.Radius;
            var ratio = m / (h * h);
            var fourth = bore.Radius + (m / h) * (0.5d + ratio * (1.75d + ratio * (2.25d + ratio * 0.9375d)));
            var spans = double.Ceiling(angle * double.Sqrt(double.Sqrt(fourth / (384d * FitError))));
            return spans <= 1024 ? System.Math.Max(1, (int)spans) : 1025;
        }

        public BSpline3Curve Fit(double sign, ParameterInterval domain, Point3D start, Point3D end, int spans)
        {
            var axis = bore.Axis.ToVector();
            return FitBoundaryTrim(domain, start, end, spans, SampleTrim);

            (Point3D Point, Vector3D Tangent) SampleTrim(double angle)
            {
                var radial = Radial(angle);
                var derivative = (y.ToVector() * double.Cos(angle) - x.ToVector() * double.Sin(angle)) * bore.Radius;
                var height = CircleRadius(sphere.Radius, radial.Length);
                return (sphere.Center + radial + axis * (sign * height),
                    derivative - axis * (sign * radial.Dot(derivative) / height));
            }
        }
    }

    private static BSpline3Curve FitBoundaryTrim(ParameterInterval interval, Point3D start, Point3D end, int spans,
        Func<double, (Point3D Point, Vector3D Tangent)> sample)
    {
        var width = (interval.End - interval.Start) / spans;
        var knots = Enumerable.Range(0, spans + 1).Select(i => i == spans ? interval.End : interval.Start + i * width).ToArray();
        return FitBoundaryTrim(knots, start, end, sample);
    }

    private static BSpline3Curve FitBoundaryTrim(IReadOnlyList<double> knots, Point3D start, Point3D end,
        Func<double, (Point3D Point, Vector3D Tangent)> sample)
    {
        var spans = knots.Count - 1;
        var points = new List<Point3D>(3 * spans + 1) { start };
        var multiplicities = new List<int>(spans + 1) { 4 };
        var previous = start;
        var previousTangent = sample(knots[0]).Tangent;
        for (var i = 1; i <= spans; i++)
        {
            var parameter = knots[i];
            var (point, tangent) = sample(parameter);
            if (i == spans) point = end;
            var third = (parameter - knots[i - 1]) / 3d;
            points.Add(previous + previousTangent * third);
            points.Add(point - tangent * third);
            points.Add(point);
            multiplicities.Add(i == spans ? 4 : 3);
            previous = point;
            previousTangent = tangent;
        }
        return new(3, points, multiplicities, knots, "UNSPECIFIED", false, false, "UNSPECIFIED");
    }

    private static Direction3D TransverseReference(Direction3D axis) =>
        double.Abs(axis.ToVector().Dot(XAxis.ToVector())) > 0.8d ? YAxis : XAxis;

    private static BoundaryEdge LineEdge(Point3D start, Point3D end)
    {
        var delta = end - start;
        return new(null, CurveGeometry.FromLine(new(start, Direction3D.FromNonzeroDisplacement(delta))), new(0d, delta.Length), start, end);
    }
}
