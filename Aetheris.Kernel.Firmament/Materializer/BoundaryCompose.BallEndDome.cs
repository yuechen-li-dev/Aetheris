using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanBallEndDome(string name, string feature,
        double radius, double ball, int passes, double first, double last, int polarPasses, DomeSpotDrill? spotDrill)
    {
        if (!double.IsFinite(radius) || !double.IsFinite(ball) || radius <= ball || ball <= LinearTolerance
            || passes < 4 || passes > 360 || polarPasses < 1 || polarPasses > 90
            || !(first > 0d && last > first && last < double.Pi / 2d))
            return Fail("dome-parameters", "Provide positive radii, a ball smaller than the dome, ordered meridian latitudes above the equator, and positive pass counts.");
        var count = 2 * passes;
        var half = double.Tau / count;
        var polarStep = (double.Pi / 2d - last) / polarPasses;
        var orbit = radius + ball;
        var worstAngle = double.Acos(double.Cos(first) * double.Cos(half));
        if (orbit * double.Sin(double.Max(worstAngle, polarStep / 2d)) >= ball - LinearTolerance
            || double.Sin(last) <= double.Sin(half)
            || double.Atan((double.Sin(last) - double.Sin(half)) / double.Cos(last)) <= first)
            return Fail("dome-coverage", "The ball must reach the equator and cover all sectors and polar bands with positive overlap.");
        if (orbit * double.Cos(last) <= ball + LinearTolerance)
            return Fail("dome-polar-transition", "End the meridian passes where the first polar band has a regular ring torus.");

        var origin = new Point3D(0d, 0d, 0d);
        var lowerSupport = new Point3D(orbit * double.Cos(first), 0d, orbit * double.Sin(first));
        var lowCircleAxis = Direction3D.Create(new(-double.Sin(first), 0d, double.Cos(first)));
        var azimuths = Enumerable.Range(0, count).Select(i => i * half).ToArray();
        var basePoints = azimuths.Select((azimuth, i) => Point(0d, azimuth, i % 2 == 0 ? 0d : half, first)).ToArray();
        var lowPoints = azimuths.Select((azimuth, i) =>
        {
            var offset = i % 2 == 0 ? 0d : half;
            return Point(LowerLatitude(offset), azimuth, offset, first);
        }).ToArray();
        var highPoints = azimuths.Select((azimuth, i) =>
        {
            var offset = i % 2 == 0 ? 0d : half;
            var latitude = UpperLatitude(offset);
            return PolarPoint(latitude, azimuth, last - latitude);
        }).ToArray();
        var firstPolarRim = azimuths.Select(azimuth => PolarPoint(last + polarStep / 2d, azimuth, polarStep / 2d)).ToArray();
        var faces = new List<BoundaryComposeFace>();
        var bottom = new BoundaryEdge[count];
        var lowEdges = new BoundaryEdge[count];
        var highEdges = new BoundaryEdge[count];
        var polarEdges = new BoundaryEdge[count];
        var lowerRails = new BoundaryEdge[count];
        var upperRails = new BoundaryEdge[count];

        // Trace one pass and its midpoint plane. Rotate the same two half
        // profiles into position, sharing the rails between adjacent sectors.
        var middleRail = Arc(origin, lowPoints[0], highPoints[0]);
        var farRail = Fitted(LowerLatitude(half), UpperLatitude(half),
            t => Point(t, half, half, null), lowPoints[1], highPoints[1]);
        var firstHalf = Fitted(0d, half, t => PolarPoint(UpperLatitude(t), t, last - UpperLatitude(t)),
            highPoints[0], highPoints[1]);
        var secondHalf = Fitted(-half, 0d, t => PolarPoint(UpperLatitude(-t), t, last - UpperLatitude(-t)),
            highPoints[^1], highPoints[0]);
        if (farRail is null || firstHalf is null || secondHalf is null)
            return Fail("dome-trace", "The meridian and latitude trims exceed the bounded fitting tolerance.");

        for (var i = 0; i < count; i++)
        {
            var azimuth = azimuths[i];
            var own = i % 2 == 0;
            var meridian = Direction3D.Create(Radial(own ? azimuth : azimuth - half));
            var capCenter = origin + meridian.ToVector() * lowerSupport.X + Up.ToVector() * lowerSupport.Z;
            var j = (i + 1) % count;
            var nextAzimuth = azimuth + half;
            var lowPhi = own ? azimuth : nextAzimuth;
            var lowRadial = Radial(lowPhi);
            var center = origin + lowRadial * lowerSupport.X + Up.ToVector() * lowerSupport.Z;
            var planeAxis = Direction3D.Create(lowRadial * lowCircleAxis.ToVector().X + Up.ToVector() * lowCircleAxis.ToVector().Z);
            var baseCenter = new Point3D(center.X, center.Y, 0d);
            bottom[i] = Arc(baseCenter, basePoints[i], basePoints[j], Up);
            lowEdges[i] = Arc(center, lowPoints[i], lowPoints[j], planeAxis);
            highEdges[i] = Turn(own ? firstHalf : secondHalf, lowPhi, highPoints[i], highPoints[j]);
            polarEdges[i] = LatitudeArc(firstPolarRim[i], firstPolarRim[j], half);
            var radialRail = Radial(azimuth);
            var projectedCenter = origin + radialRail * (capCenter - origin).Dot(radialRail)
                + Up.ToVector() * capCenter.Z;
            lowerRails[i] = Arc(projectedCenter, basePoints[i], lowPoints[i]);
            upperRails[i] = own ? RotateCircle(middleRail, azimuth, lowPoints[i], highPoints[i])
                : Turn(farRail, azimuth - half, lowPoints[i], highPoints[i]);
        }

        var seats = spotDrill is null ? null : PlanDomeSeats(spotDrill, passes, radius, ball, first, last, upperRails,
            (latitude, azimuth) => Point(latitude, azimuth, double.Abs(System.Math.IEEERemainder(azimuth, 2d * half)), null));
        if (spotDrill is not null && seats is null)
            return Fail("dome-seat-trace", "The seat pattern must stay within each repeat and cross the meridian bands away from the approach and pole.");

        for (var i = 0; i < count; i++)
        {
            var j = (i + 1) % count;
            var azimuth = azimuths[i] + (i % 2 == 0 ? 0d : half);
            var radial = Direction3D.Create(Radial(azimuth));
            var horizontal = Direction3D.Create(radial.ToVector().Cross(Up.ToVector()));
            var center = origin + radial.ToVector() * lowerSupport.X + Up.ToVector() * lowerSupport.Z;
            // Each half has its own chart so pcurves on a shared support are
            // attributable to one face after STEP interchange.
            var sphereReference = i % 2 == 0 ? radial : horizontal;
            var torusReference = i % 2 == 0 ? radial : Direction3D.Create(radial.ToVector() - Up.ToVector());
            var sphere = SurfaceGeometry.FromSphere(new SphereSurface(center, Up, ball, sphereReference));
            var torus = SurfaceGeometry.FromTorus(new TorusSurface(origin, horizontal, orbit, ball, torusReference));
            faces.Add(new($"{feature}.Approach{i + 1}", feature, sphere, [],
                [bottom[i].Forward, lowerRails[j].Forward, lowEdges[i].Backward, lowerRails[i].Backward],
                ReverseSurface: true, AuthoredName: feature));
            BoundaryUse[] outline = seats is null ? [lowEdges[i].Forward, upperRails[j].Forward, highEdges[i].Backward, upperRails[i].Backward]
                : [lowEdges[i].Forward, .. seats.Rails[j].Select(edge => edge.Forward), highEdges[i].Backward,
                    .. Enumerable.Reverse(seats.Rails[i]).Select(edge => edge.Backward),
                    .. seats.Mouths[i].Select(edge => edge.Backward)];
            var loops = DomeLoops(outline);
            if (loops is null)
                return Fail("dome-seat-loops", $"The seat trims do not close on meridian sector {i + 1}.");
            for (var patch = 0; patch < loops.Count; patch++)
                faces.Add(new($"{feature}.Meridian{i + 1}.{patch + 1}", feature, torus, [], loops[patch],
                    ReverseSurface: true, AuthoredName: feature));
        }
        if (seats is not null) faces.AddRange(seats.Faces);

        var polarRails = azimuths.Select((azimuth, i) => Arc(PolarCenter(last, azimuth), highPoints[i], firstPolarRim[i])).ToArray();
        for (var i = 0; i < count; i++)
            faces.Add(new($"{feature}.PolarBase{i + 1}", feature, PolarSupport(last, azimuths[i] - double.Pi / 2d), [],
                [highEdges[i].Forward, polarRails[(i + 1) % count].Forward, polarEdges[i].Backward, polarRails[i].Backward],
                ReverseSurface: true, AuthoredName: feature));

        IReadOnlyList<BoundaryEdge> rim = polarEdges;
        for (var ring = 1; ring < polarPasses; ring++)
        {
            var latitude = last + ring * polarStep;
            var next = PolarRim(latitude + polarStep / 2d);
            faces.Add(new($"{feature}.Latitude{ring + 1}", feature, PolarSupport(latitude), [],
                rim.Select(edge => edge.Forward).ToArray(), ReverseSurface: true, AuthoredName: feature,
                SecondTrim: [next.Backward]));
            rim = [next];
        }
        var pole = SurfaceGeometry.FromSphere(new SphereSurface(new(0d, 0d, orbit),
            Direction3D.Create(-Up.ToVector()), ball, XAxis));
        faces.Add(new($"{feature}.Pole", feature, pole, [], rim.Select(edge => edge.Forward).ToArray(),
            ReverseSurface: true, AuthoredName: feature));
        faces.Add(new("Bottom", feature, SurfaceGeometry.FromPlane(new PlaneSurface(origin,
            Direction3D.Create(-Up.ToVector()), XAxis)), [], bottom.Reverse().Select(edge => edge.Backward).ToArray()));
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces)
        {
            PathFinishes = spotDrill is null ? [("Dome", feature)] : [("Dome", feature), ("SpotDrill", spotDrill.Name)]
        });

        double LowerLatitude(double offset) => double.Atan(double.Tan(first) * double.Cos(offset));
        double UpperLatitude(double offset) => double.Atan((double.Sin(last) - double.Sin(offset)) / double.Cos(last));

        Point3D Point(double latitude, double azimuth, double offset, double? fixedLatitude)
        {
            var axial = double.Sin(latitude);
            var planar = double.Cos(latitude) * double.Cos(offset);
            var dot = fixedLatitude is { } angle
                ? planar * double.Cos(angle) + axial * double.Sin(angle)
                : double.Hypot(planar, axial);
            return FromRay(latitude, azimuth, dot);
        }

        Point3D PolarPoint(double latitude, double azimuth, double offset) => FromRay(latitude, azimuth, double.Cos(offset));

        Point3D FromRay(double latitude, double azimuth, double dot)
        {
            dot = double.Min(dot, 1d);
            var r = orbit * dot - double.Sqrt(ball * ball - orbit * orbit * (1d - dot * dot));
            return origin + (Radial(azimuth) * double.Cos(latitude) + Up.ToVector() * double.Sin(latitude)) * r;
        }

        Point3D PolarCenter(double latitude, double azimuth) =>
            origin + Radial(azimuth) * (orbit * double.Cos(latitude)) + Up.ToVector() * (orbit * double.Sin(latitude));

        SurfaceGeometry PolarSupport(double latitude, double azimuth = 0d) => SurfaceGeometry.FromTorus(new TorusSurface(
            new(0d, 0d, orbit * double.Sin(latitude)), Up, orbit * double.Cos(latitude), ball, Direction3D.Create(Radial(azimuth))));

        BoundaryEdge PolarRim(double latitude)
        {
            var point = PolarPoint(latitude, 0d, polarStep / 2d);
            return BoundaryEdge.Circle(null, new(new(0d, 0d, point.Z), Up, point.X, XAxis));
        }

        BoundaryEdge LatitudeArc(Point3D start, Point3D end, double sweep) =>
            new(null, CurveGeometry.FromCircle(new Circle3Curve(new(0d, 0d, start.Z), Up, double.Hypot(start.X, start.Y),
                Direction3D.Create(new(start.X, start.Y, 0d)))), new(0d, sweep), start, end);
    }

    private static Vector3D Radial(double azimuth) => new(double.Cos(azimuth), double.Sin(azimuth), 0d);

    private static BoundaryEdge Arc(Point3D center, Point3D start, Point3D end, Direction3D? normal = null)
    {
        var first = start - center;
        var last = end - center;
        var axis = normal ?? Direction3D.Create(first.Cross(last));
        var circle = new Circle3Curve(center, axis, first.Length, Direction3D.Create(first));
        var angle = double.Atan2(last.Dot(circle.YAxis.ToVector()), last.Dot(circle.XAxis.ToVector()));
        if (angle < 0d)
        {
            circle = new(center, Direction3D.Create(-axis.ToVector()), first.Length, circle.XAxis);
            angle = -angle;
        }
        return new(null, CurveGeometry.FromCircle(circle), new(0d, angle), start, end);
    }

    private static BoundaryEdge? Fitted(double from, double to, Func<double, Point3D> evaluate, Point3D start, Point3D end)
    {
        const double delta = 1e-5d;
        return FitSharedTrim(new(from, to), start, end, t => (evaluate(t), (evaluate(t + delta) - evaluate(t - delta)) / (2d * delta)));
    }

    private static BoundaryEdge Turn(BoundaryEdge source, double angle, Point3D start, Point3D end)
    {
        var curve = source.Curve.BSpline3!.Value;
        var turned = new BSpline3Curve(curve.Degree, curve.ControlPoints.Select(point => Rotate(point, angle)).ToArray(),
            curve.KnotMultiplicities, curve.KnotValues, curve.CurveForm, curve.ClosedCurve, curve.SelfIntersect, curve.KnotSpec);
        return new(null, CurveGeometry.FromBSpline(turned), source.Interval, start, end);
    }

    private static BoundaryEdge RotateCircle(BoundaryEdge source, double angle, Point3D start, Point3D end)
    {
        var circle = source.Curve.Circle3!.Value;
        var normal = Rotate(new(circle.Normal.ToVector().X, circle.Normal.ToVector().Y, circle.Normal.ToVector().Z), angle);
        var reference = Rotate(new(circle.XAxis.ToVector().X, circle.XAxis.ToVector().Y, circle.XAxis.ToVector().Z), angle);
        return new(null, CurveGeometry.FromCircle(new Circle3Curve(Rotate(circle.Center, angle), Direction3D.Create(new(normal.X, normal.Y, normal.Z)),
            circle.Radius, Direction3D.Create(new(reference.X, reference.Y, reference.Z)))), source.Interval, start, end);
    }

    private static Point3D Rotate(Point3D point, double angle)
    {
        var (s, c) = double.SinCos(angle);
        return new(c * point.X - s * point.Y, s * point.X + c * point.Y, point.Z);
    }
}
