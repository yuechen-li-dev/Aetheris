using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal enum VivianiOperation { Common, Union, Cut }

internal static partial class BoundaryComposePlanner
{
    internal static bool IsVivianiPair(BoundarySphere sphere, BoundaryCylinder cylinder)
    {
        var axis = cylinder.Axis.ToVector();
        var offset = cylinder.Origin - sphere.Center;
        var radial = offset - axis * offset.Dot(axis);
        var tolerance = 1e-12d * sphere.Radius;
        return double.Abs(2d * cylinder.Radius - sphere.Radius) <= tolerance
            && double.Abs(radial.Length - cylinder.Radius) <= tolerance;
    }

    internal static KernelResult<BoundaryComposePlan> PlanViviani(string name, string sphereName, BoundarySphere sphere,
        string cylinderName, BoundaryCylinder cylinder, VivianiOperation operation)
    {
        var axis = cylinder.Axis.ToVector();
        var offset = cylinder.Origin - sphere.Center;
        var axisStation = -offset.Dot(axis);
        if (!IsVivianiPair(sphere, cylinder) || !cylinder.IsFinite
            || cylinder.From >= axisStation - sphere.Radius - LinearTolerance || cylinder.To <= axisStation + sphere.Radius + LinearTolerance)
            return Fail("viviani-support-unsupported", "Use a cylinder of half the sphere radius, offset by its radius, with its ends beyond the sphere.");

        var radial = Direction3D.Create(offset + axis * axisStation);
        var x = radial.ToVector();
        var y = axis.Cross(x);
        var poleAxis = Direction3D.Create(y);
        var cylinderCenter = sphere.Center + x * cylinder.Radius;
        var crown = sphere.Center + x * sphere.Radius;
        var north = sphere.Center + axis * sphere.Radius;
        var south = sphere.Center - axis * sphere.Radius;
        var step = double.Pi / 2d;
        // Hermite remainder bound for r cos(phi), r sin(phi) and R sin(phi/2).
        var estimatedSpans = double.Ceiling(step * double.Sqrt(double.Sqrt((cylinder.Radius + sphere.Radius / 16d)
            / (384d * LinearTolerance * 0.1d))));
        if (!double.IsFinite(estimatedSpans) || estimatedSpans > 1024d)
            return Fail("viviani-trim-unsupported", "The Viviani trim exceeds the bounded spline span budget.");
        var spans = int.Max(1, (int)estimatedSpans);
        var upper = Lobe(1d, north, "Upper");
        var lower = Lobe(-1d, south, "Lower");
        var faces = new List<BoundaryComposeFace>();

        if (operation == VivianiOperation.Common)
        {
            faces.Add(new("SphereTop", sphereName, SphereSupport(axis), [], Forward(upper)));
            faces.Add(new("SphereBottom", sphereName, SphereSupport(-axis), [], Backward(lower)));
        }
        else
        {
            var bridge = new BoundaryEdge(null, CurveGeometry.FromCircle(new Circle3Curve(sphere.Center,
                poleAxis, sphere.Radius, Direction3D.Create(-x))),
                new(-double.Pi / 2d, double.Pi / 2d), south, north);
            faces.Add(new("SpherePositive", sphereName, SphereSupport(-x), [],
                [.. Backward(upper[..2]), .. Forward(lower[..2]), bridge.Forward]));
            faces.Add(new("SphereNegative", sphereName, SphereSupport(-x), [],
                [.. Backward(upper[2..]), bridge.Backward, .. Forward(lower[2..])]));
        }

        if (operation == VivianiOperation.Union)
        {
            CylinderEnd(cylinder.From, lower, south, atEnd: false);
            CylinderEnd(cylinder.To, upper, north, atEnd: true);
        }
        else
        {
            var seam = LineEdge(south, north);
            var reverse = operation == VivianiOperation.Cut;
            AddWall("WallPositive", y, [.. Forward(lower[..2]), seam.Forward, .. Backward(upper[..2])], reverse);
            AddWall("WallNegative", -y, [.. Forward(lower[2..]), .. Backward(upper[2..]), seam.Backward], reverse);
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces, Pinched: operation == VivianiOperation.Cut));

        BoundaryEdge[] Lobe(double sign, Point3D far, string label)
        {
            // Factoring the square root makes the half-angle evaluate smoothly
            // all the way to each one-sided tangent at the crossing.
            (Point3D Point, Vector3D Tangent) Evaluate(double phi)
            {
                var (sin, cos) = double.SinCos(phi);
                var z = sign * sphere.Radius * double.Sin(phi / 2d);
                return (cylinderCenter + (x * cos + y * sin) * cylinder.Radius + axis * z,
                    (y * cos - x * sin) * cylinder.Radius + axis * (sign * sphere.Radius * double.Cos(phi / 2d) / 2d));
            }
            Point3D[] points = [crown, Evaluate(step).Point, far, Evaluate(3d * step).Point, crown];
            return Enumerable.Range(0, 4).Select(i =>
            {
                var domain = new ParameterInterval(i * step, (i + 1) * step);
                return new BoundaryEdge(name + "." + label + "." + (i + 1),
                    CurveGeometry.FromBSpline(FitBoundaryTrim(domain, points[i], points[i + 1], spans, Evaluate)), domain, points[i], points[i + 1]);
            }).ToArray();
        }

        SurfaceGeometry SphereSupport(Vector3D reference) => SurfaceGeometry.FromSphere(new SphereSurface(
            sphere.Center, poleAxis, sphere.Radius, Direction3D.Create(reference)));

        void AddWall(string label, Vector3D reference, BoundaryUse[] trim, bool reverse = false)
        {
            var surface = SurfaceGeometry.FromCylinder(new CylinderSurface(cylinderCenter, cylinder.Axis,
                cylinder.Radius, Direction3D.Create(reference)));
            faces.Add(new(label, cylinderName + ".Wall", surface, [], reverse
                ? trim.Reverse().Select(use => use with { Reversed = !use.Reversed }).ToArray() : trim, ReverseSurface: reverse));
        }

        void CylinderEnd(double station, BoundaryEdge[] lobe, Point3D far, bool atEnd)
        {
            var center = cylinder.Origin + axis * station;
            var side = atEnd ? "End" : "Start";
            var nearCap = center + x * cylinder.Radius;
            var farCap = center - x * cylinder.Radius;
            var nearSeam = LineEdge(crown, nearCap);
            var farSeam = LineEdge(far, farCap);
            var circle = CurveGeometry.FromCircle(new Circle3Curve(center, cylinder.Axis, cylinder.Radius, radial));
            var first = new BoundaryEdge(null, circle, new(0d, double.Pi), nearCap, farCap);
            var second = new BoundaryEdge(null, circle, new(double.Pi, double.Tau), farCap, nearCap);
            AddWall(side + "Positive", y, atEnd
                ? [.. Forward(lobe[..2]), farSeam.Forward, first.Backward, nearSeam.Backward]
                : [first.Forward, farSeam.Backward, .. Backward(lobe[..2]), nearSeam.Forward]);
            AddWall(side + "Negative", -y, atEnd
                ? [.. Forward(lobe[2..]), nearSeam.Forward, second.Backward, farSeam.Backward]
                : [second.Forward, nearSeam.Backward, .. Backward(lobe[2..]), farSeam.Forward]);
            var cap = SurfaceGeometry.FromPlane(new PlaneSurface(center, atEnd ? cylinder.Axis : Direction3D.Create(-axis), radial));
            faces.Add(new(side, cylinderName + "." + side, cap, [], atEnd ? [first.Forward, second.Forward] : [second.Backward, first.Backward]));
        }

        static BoundaryUse[] Forward(BoundaryEdge[] edges) => edges.Select(edge => edge.Forward).ToArray();
        static BoundaryUse[] Backward(BoundaryEdge[] edges) => edges.Reverse().Select(edge => edge.Backward).ToArray();
    }
}
