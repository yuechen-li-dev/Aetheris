using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundaryScrewTube(Point3D Origin, Direction3D Axis, Direction3D Reference,
    double Radius, double SectionRadius, double Pitch, double Turns)
{
    public double End => Turns * double.Tau;
    private Vector3D Vertical => Axis.ToVector();
    private Vector3D Transverse => Vertical.Cross(Reference.ToVector());

    public Vector3D Radial(double angle) => Reference.ToVector() * double.Cos(angle) + Transverse * double.Sin(angle);
    public Vector3D Azimuth(double angle) => Vertical.Cross(Radial(angle));

    public (Point3D Point, Vector3D First, Vector3D Second) Turn(double angle, double radius, double height)
    {
        var radial = Radial(angle);
        var lead = Pitch / double.Tau;
        return (Origin + radial * radius + Vertical * (height + lead * angle),
            Vertical.Cross(radial) * radius + Vertical * lead, -radial * radius);
    }

    public (Point3D Point, Vector3D Winding, Vector3D Section) Evaluate(double winding, double section)
    {
        var (s, c) = double.SinCos(section);
        var spiral = Turn(winding, Radius + SectionRadius * c, SectionRadius * s);
        return (spiral.Point, spiral.First, (Vertical * c - Radial(winding) * s) * SectionRadius);
    }
}

internal static partial class BoundaryComposePlanner
{
    private sealed record ScrewContact(ScrewTracePoint[] Samples, Func<double, ScrewTracePoint?> At)
    {
        public double FirstWinding => Samples.Min(sample => sample.Winding);
        public double LastWinding => Samples.Max(sample => sample.Winding);
        public double FirstSection => Samples.Min(sample => sample.Section);
        public double LastSection => Samples.Max(sample => sample.Section);
    }

    private readonly record struct ScrewTracePoint(double Winding, double Section, double DWinding, double DSection,
        Point3D Point, Vector3D Tangent);

    // This lane admits transverse, closed rod intrusions whose intersections are single-valued
    // around a point in the screw chart. End-cap cuts and overlapping winding intervals are refused.
    private static ScrewContact[]? FindScrewContacts(BoundaryScrewTube screw, BoundaryCylinder rod)
    {
        var direction = rod.Axis.ToVector();
        if (RodAxisCutsCoilEnd(0d) || RodAxisCutsCoilEnd(screw.End)) return null;
        var windingSteps = (int)double.Ceiling(screw.End * 48d);
        const int sectionSteps = 144;
        var best = 0d;
        var center = (Winding: 0d, Section: 0d);
        var found = new List<ScrewContact>();
        for (var row = 0; row <= windingSteps; row++)
        {
            var winding = screw.End * row / windingSteps;
            var minimum = 0d;
            for (var column = 0; column < sectionSteps; column++)
            {
                var section = column * double.Tau / sectionSteps;
                var eval = Distance(winding, section);
                if (eval.Value <= 0d && (eval.Station <= rod.From + LinearTolerance || eval.Station >= rod.To - LinearTolerance)) return null;
                minimum = double.Min(minimum, eval.Value);
                if (eval.Value < best)
                {
                    best = eval.Value;
                    center = (winding, section);
                }
            }
            if (minimum < 0d)
            {
                if (row == 0 || row == windingSteps) return null;
                continue;
            }
            if (best < 0d)
            {
                if (found.Count == 2 || Trace(center.Winding, center.Section) is not { } contact) return null;
                found.Add(contact);
                best = 0d;
            }
        }
        return found.Count > 0 ? found.ToArray() : null;

        ScrewContact? Trace(double winding, double section)
        {
            // Scale the radial search to the screw chart's physical span in each direction.
            var scale = 2d * screw.SectionRadius / screw.Radius;
            var samples = new ScrewTracePoint[384];
            for (var i = 0; i < samples.Length; i++)
            {
                if (At(i * double.Tau / samples.Length) is not { } sample) return null;
                var s = (sample.Point - rod.Origin).Dot(direction);
                if (s <= rod.From + LinearTolerance || s >= rod.To - LinearTolerance) return null;
                samples[i] = sample;
            }
            return new(samples, At);

            ScrewTracePoint? At(double phase)
            {
                var (sin, cos) = double.SinCos(phase);
                var dw = scale * cos;
                var ds = sin;
                const double step = 1d / 32d;
                var high = step;
                while (high < 12d && Distance(winding + high * dw, section + high * ds).Value < 0d) high += step;
                if (high >= 12d) return null;
                var low = high - step;
                for (var i = 0; i < 46; i++)
                {
                    var middle = (high + low) / 2d;
                    if (Distance(winding + middle * dw, section + middle * ds).Value < 0d) low = middle;
                    else high = middle;
                }
                var radius = (high + low) / 2d;
                var w = winding + radius * dw;
                var s = section + radius * ds;
                var root = Distance(w, s);
                var slope = root.DWinding * dw + root.DSection * ds;
                if (slope < 1e-6d || w <= 0d || w >= screw.End) return null;
                var radiusDerivative = -radius * (-root.DWinding * scale * sin + root.DSection * cos) / slope;
                var tw = radiusDerivative * dw - radius * scale * sin;
                var ts = radiusDerivative * ds + radius * cos;
                var geometry = screw.Evaluate(w, s);
                return new(w, s, tw, ts, geometry.Point, geometry.Winding * tw + geometry.Section * ts);
            }
        }

        bool RodAxisCutsCoilEnd(double winding)
        {
            var center = screw.Turn(winding, screw.Radius, 0d).Point;
            var normal = screw.Azimuth(winding);
            var incidence = direction.Dot(normal);
            if (double.Abs(incidence) < 1e-12d) return false;
            var station = (center - rod.Origin).Dot(normal) / incidence;
            return station >= rod.From && station <= rod.To
                && (rod.Origin + direction * station - center).Length <= screw.SectionRadius + LinearTolerance;
        }

        (double Value, double DWinding, double DSection, double Station) Distance(double winding, double section)
        {
            var sample = screw.Evaluate(winding, section);
            var offset = sample.Point - rod.Origin;
            var station = offset.Dot(direction);
            var radial = offset - direction * station;
            return (radial.LengthSquared - rod.Radius * rod.Radius, 2d * radial.Dot(sample.Winding), 2d * radial.Dot(sample.Section), station);
        }
    }

    internal static BSpline3Curve FitQuinticBoundary(double[] knots, Func<double, (Point3D Point, Vector3D First, Vector3D Second)> sample)
    {
        var controls = new List<Point3D>(5 * (knots.Length - 1) + 1);
        var first = sample(knots[0]);
        controls.Add(first.Point);
        for (var i = 1; i < knots.Length; i++)
        {
            var second = sample(knots[i]);
            var delta = knots[i] - knots[i - 1];
            var h = delta / 5d;
            var hh = delta * delta / 20d;
            controls.Add(first.Point + first.First * h);
            controls.Add(first.Point + first.First * (2d * h) + first.Second * hh);
            controls.Add(second.Point - second.First * (2d * h) + second.Second * hh);
            controls.Add(second.Point - second.First * h);
            controls.Add(second.Point);
            first = second;
        }
        var multiplicities = Enumerable.Repeat(5, knots.Length).ToArray();
        multiplicities[0] = multiplicities[^1] = 6;
        return new(5, controls, multiplicities, knots, "UNSPECIFIED", false, false, "UNSPECIFIED");
    }
}
