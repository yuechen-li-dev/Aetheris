using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private readonly record struct RasterHeight(double Z, double Dx, double Dy);

    private sealed record RasterSupport(SurfaceGeometry Surface, Point3D Center, double? Slope, double Radius)
    {
        public RasterHeight At(double x, double y)
        {
            var dy = y - Center.Y;
            var dx = x - Center.X;
            if (Slope is { } slope)
            {
                var rho = CircleRadius(Radius, dy);
                var scale = double.Hypot(1d, slope);
                return new(Center.Z + dx * slope - rho * scale, slope, scale * dy / rho);
            }
            var height = CircleRadius(Radius, double.Hypot(dx, dy));
            return new(Center.Z - height, dx / height, dy / height);
        }
    }

    private readonly record struct RasterRail(Point3D Center, Vector3D Offset, double Radius)
    {
        public Point3D At(double y)
        {
            var p = Center + Offset * CircleRadius(Radius, y - Center.Y);
            return new(p.X, y, p.Z);
        }

        public BoundaryEdge Edge(Point3D start, Point3D end)
        {
            var normal = Direction3D.Create(Offset.Cross(YAxis.ToVector()));
            var reference = Direction3D.Create(Offset);
            var scale = Offset.Length;
            var curve = scale > 1d + 1e-12d
                ? CurveGeometry.FromEllipse(new Ellipse3Curve(Center, normal, Radius * scale, Radius, reference))
                : CurveGeometry.FromCircle(new Circle3Curve(Center, normal, Radius, reference));
            return new(null, curve,
                new(double.Asin((start.Y - Center.Y) / Radius), double.Asin((end.Y - Center.Y) / Radius)), start, end);
        }
    }

    private sealed record RasterStrip(double Y, IReadOnlyList<RasterSupport> Supports, IReadOnlyList<RasterRail> Rails)
    {
        public int Span(double x, double y)
        {
            var low = 0;
            var high = Supports.Count;
            while (high - low > 1)
            {
                var middle = (low + high) / 2;
                if (x < Rails[middle].At(y).X) high = middle;
                else low = middle;
            }
            return low;
        }

        public RasterHeight At(double x, double y) => Supports[Span(x, y)].At(x, y);
    }

    private sealed record RasterRim(Point3D[] RailEnds, List<BoundaryEdge>[] Edges);

    internal static KernelResult<BoundaryComposePlan> PlanRasterEnvelope(string name, string feature, string stockName,
        BoundaryBox stock, double radius, double[] passes, double[] stations, double[][] heights)
    {
        var min = stock.Min;
        var max = stock.Max;
        if (!double.IsFinite(radius) || radius <= LinearTolerance || passes.Length < 2 || stations.Length < 2
            || passes[0] != min.Y || passes[^1] != max.Y || stations[0] > min.X - radius || stations[^1] < max.X + radius
            || passes.Any(y => !double.IsFinite(y)) || stations.Any(x => !double.IsFinite(x)))
            return Fail("raster-grid", "Use a positive radius, ordered passes including both stock sides, and X stations extending a radius past both stock ends.");

        var slope = 0d;
        for (var row = 0; row < heights.Length; row++)
        for (var i = 1; i < stations.Length; i++)
        {
            var dx = stations[i] - stations[i - 1];
            if (dx <= LinearTolerance) return Fail("raster-path-order", "Use strictly increasing X stations.");
            slope = double.Max(slope, double.Abs((heights[row][i] - heights[row][i - 1]) / dx));
        }
        // At a fixed Y the minimizing tool center has |dx| <= rho * maxSlope:
        // outside this interval the height derivative along every move points
        // toward it. Separate those corner neighborhoods instead of full disks.
        var reach = radius * slope + LinearTolerance;
        if (!double.IsFinite(reach) || stations.Zip(stations.Skip(1)).Any(pair => pair.Second - pair.First <= 2d * reach))
            return Fail("raster-corner-clearance", "Separate the slope-bounded cutter corner neighborhoods in X.");

        var widest = 0d;
        for (var row = 1; row < passes.Length; row++)
        {
            var dy = passes[row] - passes[row - 1];
            if (dy <= LinearTolerance || dy >= radius - LinearTolerance)
                return Fail("raster-coverage", "Adjacent passes must be ordered and less than one ball radius apart.");
            widest = double.Max(widest, dy);
            var gain = dy * dy / (radius + CircleRadius(radius, dy));
            // For two passes on the same side, moving the corresponding disk to
            // the nearer pass saves at least gain in height. Its higher tool
            // stations cannot use up that advantage, so non-neighbors are hidden.
            if (heights[row].Zip(heights[row - 1]).Any(pair => double.Abs(pair.First - pair.Second) >= gain - LinearTolerance))
                return Fail("raster-row-dominance", "The tip-height difference exceeds the ball's cutting advantage at neighboring passes.");
        }
        // Along an analytic rail, |dx/dy| <= slope * widest / rho.
        // The height difference across the ridge changes by at least dy/r per
        // unit Y. This bound keeps rail-vs-ridge roots unique as X varies too.
        if (2d * slope * slope * radius >= CircleRadius(radius, widest))
            return Fail("raster-ridge-transversality", "The path slopes do not ensure unique crossings of the shared ridge and patch edges.");
        var levels = heights.SelectMany(row => row).ToArray();
        if (levels.Min() <= min.Z + LinearTolerance
            || levels.Max() + radius - CircleRadius(radius, widest / 2d) >= max.Z - LinearTolerance)
            return Fail("raster-depth", "The cutter must leave a positive floor and cover the stock top.");

        var strips = passes.Select((y, i) => BuildStrip(y, heights[i])).ToArray();
        if (strips.Any(strip => strip is null))
            return Fail("raster-end-corner", "At a stock end, the active cutter support must be a straight move clear of a path corner.");

        var first = strips[0]!;
        var last = strips[^1]!;
        var south = OutsideRim(first);
        var north = OutsideRim(last);
        var faces = new List<BoundaryComposeFace>();
        var west = new List<BoundaryEdge>();
        var east = new List<BoundaryEdge>();
        var lower = south;
        for (var i = 0; i < strips.Length; i++)
        {
            var strip = strips[i]!;
            var upper = north;
            RasterRim? following = null;
            if (i + 1 < strips.Length)
            {
                var pair = SharedRidge(strip, strips[i + 1]!);
                if (pair is null) return Fail("raster-ridge-trace", $"Could not form a bounded ridge between passes {i + 1} and {i + 2}.");
                (upper, following) = pair.Value;
            }
            var rails = strip.Rails.Select((rail, j) => rail.Edge(lower.RailEnds[j], upper.RailEnds[j])).ToArray();
            for (var j = 0; j < strip.Supports.Count; j++)
            {
                if (lower.Edges[j].Count == 0 || upper.Edges[j].Count == 0)
                    return Fail("raster-ridge-topology", $"The ridge does not meet both boundaries of patch {j + 1} on pass {i + 1}.");
                faces.Add(new($"{feature}.Pass{i + 1}.Patch{j + 1}", feature, strip.Supports[j].Surface, [],
                    [.. lower.Edges[j].Select(edge => edge.Forward), rails[j + 1].Forward,
                        .. Enumerable.Reverse(upper.Edges[j]).Select(edge => edge.Backward), rails[j].Backward],
                    ReverseSurface: true, AuthoredName: feature));
            }
            west.Add(rails[0]);
            east.Add(rails[^1]);
            if (following is not null) lower = following;
        }

        return CloseRasterStock(name, feature, stockName, stock, faces,
        [
            south.Edges.SelectMany(edges => edges).Select(edge => edge.Forward).ToArray(),
            east.Select(edge => edge.Forward).ToArray(),
            north.Edges.SelectMany(edges => edges).Reverse().Select(edge => edge.Backward).ToArray(),
            Enumerable.Reverse(west).Select(edge => edge.Backward).ToArray()
        ]);

        RasterStrip? BuildStrip(double y, double[] z)
        {
            var slopes = new List<double>();
            var tips = new List<RasterTip> { new(stations[0], z[0]) };
            for (var i = 1; i < stations.Length; i++)
            {
                var grade = (z[i] - z[i - 1]) / (stations[i] - stations[i - 1]);
                if (slopes.Count > 0 && double.Abs(grade - slopes[^1]) <= 1e-12d)
                    tips[^1] = new(stations[i], z[i]);
                else
                {
                    slopes.Add(grade);
                    tips.Add(new(stations[i], z[i]));
                }
            }
            if (tips.Skip(1).SkipLast(1).Any(tip => double.Abs(tip.X - min.X) <= reach || double.Abs(tip.X - max.X) <= reach))
                return null;

            var supports = new List<RasterSupport>();
            var rails = new List<RasterRail>();
            for (var i = 0; i < slopes.Count; i++)
            {
                if (tips[i + 1].X < min.X - reach || tips[i].X > max.X + reach) continue;
                var center = Center(tips[i]);
                var direction = Direction3D.Create(new(1d, 0d, slopes[i]));
                var normal = Normal(slopes[i]);
                if (rails.Count == 0) rails.Add(End(min.X, center, slopes[i]));
                supports.Add(new(SurfaceGeometry.FromCylinder(new CylinderSurface(center, direction, radius,
                    Direction3D.Create(-normal))), center, slopes[i], radius));
                if (tips[i + 1].X >= max.X)
                {
                    rails.Add(End(max.X, center, slopes[i]));
                    break;
                }
                var joint = Center(tips[i + 1]);
                var after = Normal(slopes[i + 1]);
                if (slopes[i + 1] > slopes[i])
                {
                    rails.Add(new(joint, normal, radius));
                    supports.Add(new(SurfaceGeometry.FromSphere(new SphereSurface(joint, YAxis, radius, Up)), joint, null, radius));
                    rails.Add(new(joint, after, radius));
                }
                else rails.Add(new(joint, (normal + after) / (1d + normal.Dot(after)), radius));
            }
            return new(y, supports, rails);

            Point3D Center(RasterTip tip) => new(tip.X, y, tip.Z + radius);
            RasterRail End(double x, Point3D center, double grade) =>
                new(new(x, y, center.Z + (x - center.X) * grade), new(0, 0, -double.Hypot(1d, grade)), radius);
        }

        RasterRim OutsideRim(RasterStrip strip)
        {
            var ends = strip.Rails.Select(rail => rail.At(strip.Y)).ToArray();
            var rim = EmptyRim(strip);
            ends.CopyTo(rim.RailEnds, 0);
            for (var i = 0; i < strip.Supports.Count; i++)
            {
                var a = ends[i];
                var b = ends[i + 1];
                var support = strip.Supports[i];
                if (support.Slope is not null) rim.Edges[i].Add(LineEdge(a, b));
                else
                {
                    var arc = new Circle3Curve(support.Center, Direction3D.Create(-YAxis.ToVector()), radius,
                        Direction3D.Create(a - support.Center));
                    var angle = (b - support.Center);
                    var end = double.Atan2(angle.Dot(arc.YAxis.ToVector()), angle.Dot(arc.XAxis.ToVector()));
                    rim.Edges[i].Add(new(null, CurveGeometry.FromCircle(arc), new(0, end), a, b));
                }
            }
            return rim;
        }

        (RasterRim A, RasterRim B)? SharedRidge(RasterStrip a, RasterStrip b)
        {
            var firstRim = EmptyRim(a);
            var secondRim = EmptyRim(b);
            var crossings = new List<(Point3D Point, RasterRim Rim, int Rail)>();
            AddCrossings(a, firstRim);
            AddCrossings(b, secondRim);
            var sorted = crossings.OrderBy(item => item.Point.X).ToArray();
            var vertices = new List<Point3D>();
            foreach (var item in sorted)
            {
                if (vertices.Count == 0 || (item.Point - vertices[^1]).Length > 1e-9d)
                    vertices.Add(item.Point);
                item.Rim.RailEnds[item.Rail] = vertices[^1];
            }
            for (var i = 1; i < vertices.Count; i++)
            {
                var start = vertices[i - 1];
                var end = vertices[i];
                if (end.X - start.X <= 1e-9d) return null;
                var x = (start.X + end.X) / 2d;
                var y = Solve(a.Y, b.Y, lane => a.At(x, lane).Z - b.At(x, lane).Z);
                var ai = a.Span(x, y);
                var bi = b.Span(x, y);
                var left = a.Supports[ai];
                var right = b.Supports[bi];
                var interval = new ParameterInterval(start.X, end.X);
                var edge = FitSharedTrim(interval, start, end, Sample);
                if (edge is null) return null;
                firstRim.Edges[ai].Add(edge);
                secondRim.Edges[bi].Add(edge);

                (Point3D Point, Vector3D Tangent) Sample(double parameter)
                {
                    var lane = parameter == start.X ? start.Y : parameter == end.X ? end.Y
                        : Solve(a.Y, b.Y, t => a.At(parameter, t).Z - b.At(parameter, t).Z);
                    var p = left.At(parameter, lane);
                    var q = right.At(parameter, lane);
                    var dy = (q.Dx - p.Dx) / (p.Dy - q.Dy);
                    return (new(parameter, lane, p.Z), new(1d, dy, p.Dx + p.Dy * dy));
                }
            }
            return (firstRim, secondRim);

            void AddCrossings(RasterStrip strip, RasterRim rim)
            {
                for (var i = 0; i < strip.Rails.Count; i++)
                {
                    var rail = strip.Rails[i];
                    var lane = Solve(a.Y, b.Y, y =>
                    {
                        var x = rail.At(y).X;
                        return a.At(x, y).Z - b.At(x, y).Z;
                    });
                    crossings.Add((rail.At(lane), rim, i));
                }
            }
        }

        static Vector3D Normal(double grade) => new Vector3D(grade, 0, -1d) / double.Hypot(1d, grade);
        static RasterRim EmptyRim(RasterStrip strip) =>
            new(new Point3D[strip.Rails.Count], strip.Supports.Select(_ => new List<BoundaryEdge>()).ToArray());
    }

    private static double Solve(double low, double high, Func<double, double> value)
    {
        for (var i = 0; i < 43; i++)
        {
            var middle = (low + high) / 2d;
            if (value(middle) > 0d) high = middle;
            else low = middle;
        }
        return (low + high) / 2d;
    }

    private static BoundaryEdge? FitSharedTrim(ParameterInterval interval, Point3D start, Point3D end,
        Func<double, (Point3D Point, Vector3D Tangent)> sample)
    {
        const double fitTolerance = 2e-8d;
        var knots = new List<double> { interval.Start };
        if (!Refine(interval.Start, interval.End, sample(interval.Start), sample(interval.End), 0)) return null;
        var spline = FitBoundaryTrim(knots, start, end, sample);
        return new(null, CurveGeometry.FromBSpline(spline), interval, start, end);

        bool Refine(double a, double b, (Point3D Point, Vector3D Tangent) first,
            (Point3D Point, Vector3D Tangent) last, int depth)
        {
            var width = b - a;
            var p = first.Point + first.Tangent * (width / 3d);
            var q = last.Point - last.Tangent * (width / 3d);
            var middle = sample((a + b) / 2d);
            if (Fits(0.25d, sample(a + width * 0.25d).Point) && Fits(0.5d, middle.Point)
                && Fits(0.75d, sample(a + width * 0.75d).Point))
            {
                knots.Add(b);
                return true;
            }
            return depth < 10 && Refine(a, (a + b) / 2d, first, middle, depth + 1)
                && Refine((a + b) / 2d, b, middle, last, depth + 1);

            bool Fits(double t, Point3D actual)
            {
                var s = 1d - t;
                var approx = first.Point + (p - first.Point) * (3d * s * s * t)
                    + (q - first.Point) * (3d * s * t * t) + (last.Point - first.Point) * (t * t * t);
                return (approx - actual).Length <= fitTolerance;
            }
        }
    }
}
