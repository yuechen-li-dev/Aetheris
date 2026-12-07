using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

internal sealed record DomeSpotDrill(string Name, int Count, double Latitude, double Phase, double SeatRadius,
    double SeatStation, double DrillRadius, double TipStation, double PointHalfAngle);

internal static partial class BoundaryComposePlanner
{
    private sealed record DomeSeatTrims(BoundaryEdge[][] Rails, List<BoundaryEdge>[] Mouths, IReadOnlyList<BoundaryComposeFace> Faces);
    private readonly record struct SeatCrossing(double Latitude, double Angle, Point3D Point);

    private static DomeSeatTrims? PlanDomeSeats(DomeSpotDrill seat, int passes, double radius, double ball,
        double first, double last, BoundaryEdge[] rails, Func<double, double, Point3D> meridianPoint)
    {
        if (seat.Count < 1 || passes % seat.Count != 0 || !(seat.DrillRadius > 0d && seat.SeatRadius > seat.DrillRadius)
            || !(seat.PointHalfAngle > 0d && seat.PointHalfAngle < double.Pi / 2d) || seat.TipStation <= 0d
            || !(seat.Latitude > first && seat.Latitude < last) || !(seat.SeatStation > 0d)
            || double.Hypot(seat.SeatStation, seat.SeatRadius) >= radius - LinearTolerance)
            return null;
        var coneHeight = seat.DrillRadius / double.Tan(seat.PointHalfAngle);
        var drillStation = seat.TipStation + coneHeight;
        if (drillStation >= seat.SeatStation - LinearTolerance) return null;

        var tiles = 2 * passes / seat.Count;
        var half = double.Tau / (2 * passes);
        var period = tiles * half;
        if (!(seat.Phase > 0d && seat.Phase < period && period <= double.Pi / 2d)) return null;
        var cosLat = double.Cos(seat.Latitude);
        var sinLat = double.Sin(seat.Latitude);
        // The whole seat stays inside its repeat. The uncut dome is everywhere
        // at least radius from the origin, so this is a lower bound on clearance.
        if (radius * cosLat * double.Sin(double.Min(seat.Phase, period - seat.Phase)) <= seat.SeatRadius + LinearTolerance)
            return null;

        var origin = new Point3D(0d, 0d, 0d);
        var outward = Radial(seat.Phase) * cosLat + Up.ToVector() * sinLat;
        var across = Radial(seat.Phase + double.Pi / 2d);
        var uphill = outward.Cross(across);
        var orbit = radius + ball;
        var prototype = new Dictionary<int, (SeatCrossing Low, SeatCrossing High)>();
        for (var i = 1; i < tiles; i++)
        {
            var phi = i * half;
            var delta = phi - seat.Phase;
            if (radius * cosLat * double.Abs(double.Sin(delta)) > seat.SeatRadius + LinearTolerance) continue;
            var center = double.Atan2(sinLat, cosLat * double.Cos(delta));
            var offset = i % 2 == 0 ? 0d : half;
            var low = double.Atan(double.Tan(first) * double.Cos(offset));
            var high = double.Atan((double.Sin(last) - double.Sin(offset)) / double.Cos(last));
            if (!(center > low && center < high)
                || RadialDifference(low, phi) <= 0d || RadialDifference(high, phi) <= 0d
                || RadialDifference(center, phi) >= -LinearTolerance) return null;
            var lo = Solve(low, center, latitude => -RadialDifference(latitude, phi));
            var hi = Solve(center, high, latitude => RadialDifference(latitude, phi));
            prototype.Add(i, (Crossing(lo, phi), Crossing(hi, phi)));
        }
        if (prototype.Count < 2) return null;

        var crossings = prototype.Values.SelectMany(pair => new[] { pair.Low, pair.High }).OrderBy(item => item.Angle).ToArray();
        var mouth = new (BoundaryEdge Edge, int Tile)[crossings.Length];
        var floorArcs = new BoundaryEdge[crossings.Length];
        var boreRails = new BoundaryEdge[crossings.Length];
        for (var i = 0; i < crossings.Length; i++)
        {
            var a = crossings[i];
            var b = crossings[(i + 1) % crossings.Length];
            var to = i == crossings.Length - 1 ? b.Angle + double.Tau : b.Angle;
            var mid = (a.Angle + to) / 2d;
            var probe = CutterPoint(mid, radius);
            var phi = double.Atan2(probe.Y, probe.X);
            var sector = (int)double.Floor(phi / half);
            if (sector < 0 || sector >= tiles) return null;
            var meridian = Radial((sector + sector % 2) * half);
            var horizontal = meridian.Cross(Up.ToVector());
            var edge = Fitted(a.Angle, to, angle => ToolRim(angle, horizontal), a.Point, b.Point);
            if (edge is null) return null;
            mouth[i] = (edge, sector);
            var floorCenter = origin + outward * seat.SeatStation;
            var floorStart = CutterPoint(a.Angle, seat.SeatStation);
            var floorEnd = CutterPoint(b.Angle, seat.SeatStation);
            if ((a.Point - origin).Dot(outward) <= seat.SeatStation + LinearTolerance) return null;
            floorArcs[i] = new(null, CurveGeometry.FromCircle(new Circle3Curve(floorCenter, Direction3D.Create(outward),
                seat.SeatRadius, Direction3D.Create(across))), new(a.Angle, to), floorStart, floorEnd);
            boreRails[i] = LineEdge(floorStart, a.Point);
        }

        var trimmedRails = rails.Select(rail => new[] { rail }).ToArray();
        var mouths = rails.Select(_ => new List<BoundaryEdge>()).ToArray();
        var faces = new List<BoundaryComposeFace>();
        for (var repeat = 0; repeat < seat.Count; repeat++)
        {
            var start = repeat * tiles;
            var turn = repeat * period;
            var name = $"{seat.Name}.{repeat + 1}";
            var n = TurnVector(outward, turn);
            var reference = TurnVector(across, turn);
            var axis = Direction3D.Create(n);
            var seatCenter = origin + n * seat.SeatStation;
            var drillCenter = origin + n * drillStation;
            var tip = origin + n * seat.TipStation;
            foreach (var (index, (low, high)) in prototype)
            {
                var rail = rails[start + index];
                var firstParameter = index % 2 == 0 ? low.Latitude - first : low.Latitude;
                var lastParameter = index % 2 == 0 ? high.Latitude - first : high.Latitude;
                trimmedRails[start + index] =
                [
                    rail with { Interval = new(rail.Interval.Start, firstParameter), End = Rotate(low.Point, turn) },
                    rail with { Interval = new(lastParameter, rail.Interval.End), Start = Rotate(high.Point, turn) }
                ];
            }

            var walls = boreRails.Select(rail => LineEdge(Rotate(rail.Start, turn), Rotate(rail.End, turn))).ToArray();
            var floor = new BoundaryEdge[mouth.Length];
            for (var i = 0; i < mouth.Length; i++)
            {
                var j = (i + 1) % mouth.Length;
                var (source, tile) = mouth[i];
                var edge = Turn(source, turn, walls[i].End, walls[j].End);
                mouths[start + tile].Add(edge);
                floor[i] = RotateCircle(floorArcs[i], turn, walls[i].Start, walls[j].Start);
                var mid = (source.Interval.Start + source.Interval.End) / 2d - double.Pi / 2d;
                var clocking = Direction3D.Create(TurnVector(across * double.Cos(mid) + uphill * double.Sin(mid), turn));
                faces.Add(new($"{name}.Wall{i + 1}", seat.Name,
                    SurfaceGeometry.FromCylinder(new CylinderSurface(seatCenter, axis, seat.SeatRadius, clocking)), [],
                    [edge.Forward, walls[j].Backward, floor[i].Backward, walls[i].Forward],
                    ReverseSurface: true, AuthoredName: seat.Name));
            }

            var x = Direction3D.Create(reference);
            var drillMouth = BoundaryEdge.Circle(null, new(seatCenter, axis, seat.DrillRadius, x));
            var drillEnd = BoundaryEdge.Circle(null, new(drillCenter, axis, seat.DrillRadius, x));
            faces.Add(new($"{name}.Floor", seat.Name, SurfaceGeometry.FromPlane(new PlaneSurface(seatCenter, axis, x)), [],
                floor.Select(edge => edge.Forward).ToArray(), AuthoredName: seat.Name, SecondTrim: [drillMouth.Backward], SecondTrimIsHole: true));
            faces.Add(new($"{name}.Drill", seat.Name, SurfaceGeometry.FromCylinder(new CylinderSurface(drillCenter, axis, seat.DrillRadius, x)), [],
                [drillMouth.Forward], ReverseSurface: true, AuthoredName: seat.Name, SecondTrim: [drillEnd.Backward]));
            faces.Add(new($"{name}.Point", seat.Name, SurfaceGeometry.FromCone(new ConeSurface(tip, axis, seat.PointHalfAngle, x)), [],
                [drillEnd.Forward], ReverseSurface: true, AuthoredName: seat.Name));
        }
        return new(trimmedRails, mouths, faces);

        double RadialDifference(double latitude, double phi)
        {
            var offset = meridianPoint(latitude, phi) - origin;
            return offset.Cross(outward).LengthSquared - seat.SeatRadius * seat.SeatRadius;
        }

        SeatCrossing Crossing(double latitude, double phi)
        {
            var point = meridianPoint(latitude, phi);
            var p = point - origin;
            var angle = double.Atan2(p.Dot(uphill), p.Dot(across));
            return new(latitude, angle < 0d ? angle + double.Tau : angle, point);
        }

        Point3D CutterPoint(double angle, double station) => origin + outward * station
            + (across * double.Cos(angle) + uphill * double.Sin(angle)) * seat.SeatRadius;

        Point3D ToolRim(double angle, Vector3D horizontal)
        {
            var station = Solve(seat.SeatStation, orbit, t =>
            {
                var p = CutterPoint(angle, t) - origin;
                var normal = p.Dot(horizontal);
                var planar = (p - horizontal * normal).Length - orbit;
                return ball * ball - planar * planar - normal * normal;
            });
            return CutterPoint(angle, station);
        }
    }

    private static IReadOnlyList<IReadOnlyList<BoundaryUse>>? DomeLoops(IReadOnlyList<BoundaryUse> edges)
    {
        var remaining = new Dictionary<Point3D, BoundaryUse>();
        foreach (var edge in edges)
            if (!remaining.TryAdd(Start(edge), edge)) return null;
        var loops = new List<IReadOnlyList<BoundaryUse>>();
        foreach (var seed in edges)
        {
            var start = Start(seed);
            if (!remaining.ContainsKey(start)) continue;
            var loop = new List<BoundaryUse>();
            var point = start;
            do
            {
                if (!remaining.Remove(point, out var use)) return null;
                loop.Add(use);
                point = use.Reversed ? use.Edge.Start : use.Edge.End;
            } while (point != start);
            loops.Add(loop);
        }
        return loops;

        static Point3D Start(BoundaryUse use) => use.Reversed ? use.Edge.End : use.Edge.Start;
    }

    private static Vector3D TurnVector(Vector3D direction, double turn)
    {
        var (s, c) = double.SinCos(turn);
        return new(c * direction.X - s * direction.Y, s * direction.X + c * direction.Y, direction.Z);
    }
}
