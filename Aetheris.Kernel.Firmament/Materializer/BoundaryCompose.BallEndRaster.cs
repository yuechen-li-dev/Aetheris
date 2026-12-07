using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct RasterTip(double X, double Z);

internal static partial class BoundaryComposePlanner
{
    // In an XZ slice the ball leaves a disk of radius sqrt(r² - dy²).
    // Identical passes are nested in this slice, so only the closest pass can
    // contribute. Adjacent strips therefore share the exact same bisector edge.
    internal static KernelResult<BoundaryComposePlan> PlanBallEndRaster(string name, string feature, string stockName,
        BoundaryBox stock, double radius, IReadOnlyList<double> passes, IReadOnlyList<RasterTip> path)
    {
        var min = stock.Min;
        var max = stock.Max;
        if (!double.IsFinite(radius) || radius <= LinearTolerance || path.Count < 2 || passes.Count == 0
            || path.Any(point => !double.IsFinite(point.X) || !double.IsFinite(point.Z))
            || passes.Any(y => !double.IsFinite(y) || y < min.Y || y > max.Y))
            return Fail("raster-dimensions", "Provide a positive ball radius, at least two tool-tip stations, and pass coordinates within the stock.");

        var boundaries = new double[passes.Count + 1];
        boundaries[0] = min.Y;
        boundaries[^1] = max.Y;
        for (var i = 1; i < passes.Count; i++)
        {
            var spacing = passes[i] - passes[i - 1];
            if (spacing <= LinearTolerance)
                return Fail("raster-pass-order", "List the pass coordinates in strictly increasing Y order.");
            boundaries[i] = passes[i - 1] + spacing / 2d;
        }

        var farthest = 0d;
        for (var i = 0; i < passes.Count; i++)
            farthest = double.Max(farthest, double.Max(passes[i] - boundaries[i], boundaries[i + 1] - passes[i]));
        if (farthest >= radius - LinearTolerance)
            return Fail("raster-coverage", "Every stock Y coordinate must be within the radius of a pass, with positive overlap.");
        if (path.Min(point => point.Z) <= min.Z + LinearTolerance
            || path.Max(point => point.Z) + radius - CircleRadius(radius, farthest) >= max.Z - LinearTolerance)
            return Fail("raster-depth", "The swept ball must leave a positive floor and cut below the stock top throughout the raster.");
        if (path[0].X > min.X - radius || path[^1].X < max.X + radius)
            return Fail("raster-overtravel", "Start and end the tool-tip path at least one radius beyond the corresponding stock ends.");

        var directions = new List<Direction3D>();
        var normals = new List<Vector3D>();
        var stations = new List<RasterTip> { path[0] };
        for (var i = 1; i < path.Count; i++)
        {
            var dx = path[i].X - path[i - 1].X;
            var dz = path[i].Z - path[i - 1].Z;
            if (dx <= LinearTolerance || !Direction3D.TryCreate(new(dx, 0, dz), out var direction)
                || direction.ToVector().X <= LinearTolerance)
                return Fail("raster-path-order", "The cutter path must advance in +X on nonvertical straight moves.");
            if (directions.Count > 0 && directions[^1].ToVector().Cross(direction.ToVector()).Length <= 1e-12d)
            {
                stations[^1] = path[i];
                continue;
            }
            directions.Add(direction);
            normals.Add(direction.ToVector().Cross(-YAxis.ToVector()));
            stations.Add(path[i]);
        }

        // Between corner neighborhoods the cross-section is the offset line.
        // Within a neighborhood, only the two incident moves can reach the
        // slice. This admits an exposed ball at valleys and a miter at crests.
        for (var i = 1; i < stations.Count - 1; i++)
        {
            if (stations[i].X - radius <= min.X + LinearTolerance || stations[i].X + radius >= max.X - LinearTolerance
                || i > 1 && stations[i].X - stations[i - 1].X <= 2d * radius + LinearTolerance)
                return Fail("raster-corner-clearance", "Keep full-radius corner neighborhoods disjoint and clear of the stock ends.");
        }

        var faces = new List<BoundaryComposeFace>();
        var stripeEdges = new List<(BoundaryEdge Left, BoundaryEdge Right)>();
        var south = new List<BoundaryUse>();
        List<BoundaryEdge>? previous = null;
        for (var i = 0; i < passes.Count; i++)
        {
            var y = passes[i];
            var low = boundaries[i];
            var high = boundaries[i + 1];
            var rails = new List<BoundaryEdge>();
            var supports = new List<(SurfaceGeometry Surface, Circle3Curve? Section)>();

            rails.Add(EndRail(min.X, 0));
            for (var j = 0; j < directions.Count; j++)
            {
                var start = stations[j];
                var center = new Point3D(start.X, y, start.Z + radius);
                supports.Add((SurfaceGeometry.FromCylinder(new CylinderSurface(center, directions[j], radius,
                    Direction3D.Create(-normals[j]))), null));
                if (j == directions.Count - 1)
                {
                    rails.Add(EndRail(max.X, j));
                    break;
                }

                var corner = stations[j + 1];
                var joint = new Point3D(corner.X, y, corner.Z + radius);
                var before = normals[j];
                var after = normals[j + 1];
                if (before.Cross(after).Y < 0d)
                {
                    rails.Add(Rail(joint, before));
                    supports.Add((SurfaceGeometry.FromSphere(new SphereSurface(joint, YAxis, radius, Up)),
                        new Circle3Curve(joint, Direction3D.Create(-YAxis.ToVector()), radius, Direction3D.Create(before))));
                    rails.Add(Rail(joint, after));
                }
                else
                {
                    var miter = (before + after) / (1d + before.Dot(after));
                    if (double.Abs(miter.X) > 1d || !double.IsFinite(miter.Length))
                        return Fail("raster-miter-extent", "The offset miter must remain within the ball radius of its X station.");
                    rails.Add(Rail(joint, miter));
                }
            }

            if (previous is not null)
            {
                // Both strips share the ridge and its exact BRep vertices.
                rails[0] = rails[0] with { Start = previous[0].Start };
                for (var j = 0; j < previous.Count; j++)
                    rails[j + 1] = rails[j + 1] with { Start = previous[j].End };
            }
            var next = new List<BoundaryEdge>();
            for (var j = 0; j < supports.Count; j++)
            {
                var (surface, section) = supports[j];
                var lower = previous?[j] ?? Section(rails[j].Start, rails[j + 1].Start, low, section);
                var upper = Section(rails[j].End, rails[j + 1].End, high, section);
                next.Add(upper);
                faces.Add(new($"{feature}.Pass{i + 1}.Patch{j + 1}", feature, surface, [],
                    [lower.Forward, rails[j + 1].Forward, upper.Backward, rails[j].Backward],
                    ReverseSurface: true, AuthoredName: feature));
                if (i == 0) south.Add(lower.Forward);
            }
            previous = next;
            stripeEdges.Add((rails[0], rails[^1]));

            BoundaryEdge EndRail(double x, int segment)
            {
                var tip = stations[segment];
                var axis = directions[segment].ToVector();
                var z = tip.Z + radius + (x - tip.X) * axis.Z / axis.X;
                return Rail(new(x, y, z), new(0d, 0d, -1d / axis.X));
            }

            BoundaryEdge Rail(Point3D center, Vector3D displacement)
            {
                var reference = Direction3D.Create(displacement);
                var normal = Direction3D.Create(displacement.Cross(YAxis.ToVector()));
                var interval = new ParameterInterval(double.Asin((low - y) / radius), double.Asin((high - y) / radius));
                var start = center + displacement * CircleRadius(radius, low - y) + YAxis.ToVector() * (low - y);
                var end = center + displacement * CircleRadius(radius, high - y) + YAxis.ToVector() * (high - y);
                // Set Y from the strip boundary, avoiding an unnecessary round trip through the pass ordinate.
                start = new(start.X, low, start.Z);
                end = new(end.X, high, end.Z);
                var length = displacement.Length;
                var curve = length > 1d + 1e-12d
                    ? CurveGeometry.FromEllipse(new Ellipse3Curve(center, normal, radius * length, radius, reference))
                    : CurveGeometry.FromCircle(new Circle3Curve(center, normal, radius, reference));
                return new(null, curve, interval, start, end);
            }

            BoundaryEdge Section(Point3D start, Point3D end, double station, Circle3Curve? template)
            {
                if (template is not { } circle) return LineEdge(start, end);
                var center = new Point3D(circle.Center.X, station, circle.Center.Z);
                var arc = new Circle3Curve(center, circle.Normal, CircleRadius(radius, station - y), circle.XAxis);
                var delta = end - center;
                var angle = double.Atan2(delta.Dot(arc.YAxis.ToVector()), delta.Dot(arc.XAxis.ToVector()));
                return new(null, CurveGeometry.FromCircle(arc), new(0d, angle), start, end);
            }
        }

        BoundaryUse[][] rim =
        [
            south.ToArray(),
            stripeEdges.Select(stripe => stripe.Right.Forward).ToArray(),
            previous!.AsEnumerable().Reverse().Select(edge => edge.Backward).ToArray(),
            stripeEdges.AsEnumerable().Reverse().Select(stripe => stripe.Left.Backward).ToArray(),
        ];
        return CloseRasterStock(name, feature, stockName, stock, faces, rim);
    }

    private static KernelResult<BoundaryComposePlan> CloseRasterStock(string name, string feature, string stockName,
        BoundaryBox stock, List<BoundaryComposeFace> faces, BoundaryUse[][] rim)
    {
        var min = stock.Min;
        var max = stock.Max;
        Point3D[] corners = [min, new(max.X, min.Y, min.Z), new(max.X, max.Y, min.Z), new(min.X, max.Y, min.Z)];
        var bottom = corners.Select((point, i) => LineEdge(point, corners[(i + 1) % corners.Length])).ToArray();
        var vertical = corners.Select((point, i) => LineEdge(point, Start(rim[i][0]))).ToArray();
        string[] sides = ["Front", "Right", "Back", "Left"];
        for (var i = 0; i < corners.Length; i++)
        {
            var direction = Direction3D.Create(bottom[i].End - bottom[i].Start);
            var support = SurfaceGeometry.FromPlane(new PlaneSurface(corners[i],
                Direction3D.Create(direction.ToVector().Cross(Up.ToVector())), direction));
            var top = rim[i].Reverse().Select(use => new BoundaryUse(use.Edge, !use.Reversed));
            faces.Add(new(sides[i], stockName + "." + sides[i], support, [],
                [bottom[i].Forward, vertical[(i + 1) % corners.Length].Forward, .. top, vertical[i].Backward]));
        }
        faces.Add(new("Bottom", stockName + ".Bottom", SurfaceGeometry.FromPlane(
            new PlaneSurface(min, Direction3D.Create(-Up.ToVector()), XAxis)), [],
            bottom.Reverse().Select(edge => edge.Backward).ToArray()));
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces) { PathFinishes = [("Raster", feature)] });

        static Point3D Start(BoundaryUse use) => use.Reversed ? use.Edge.End : use.Edge.Start;
    }
}
