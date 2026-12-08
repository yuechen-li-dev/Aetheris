using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private static KernelResult<BoundaryComposePlan> PlanTripleCrossDrilledBox(string name, BoundaryBox stock,
        IReadOnlyList<(string Name, BoundaryCylinder Bore)> holes)
    {
        var radius = holes[0].Bore.Radius;
        if (holes.Count > 64 || holes.Any(hole => hole.Bore.Radius != radius))
            return Fail("cross-drill-triple-radius", "Three-way bore junctions need equal radii and at most 64 holes.");

        var sets = holes.ToLookup(hole => hole.Bore.Axis);
        var junctions = holes.ToDictionary(hole => hole.Name, _ => new List<Point3D>(), StringComparer.Ordinal);
        var crossingPairs = new HashSet<(string, string)>();
        foreach (var x in sets[XAxis])
        foreach (var y in sets[YAxis])
        foreach (var z in sets[Up])
        {
            if (x.Bore.Origin.Z != y.Bore.Origin.Z || x.Bore.Origin.Y != z.Bore.Origin.Y || y.Bore.Origin.X != z.Bore.Origin.X) continue;
            var center = new Point3D(z.Bore.Origin.X, z.Bore.Origin.Y, x.Bore.Origin.Z);
            junctions[x.Name].Add(center);
            junctions[y.Name].Add(center);
            junctions[z.Name].Add(center);
            crossingPairs.Add((x.Name, y.Name));
            crossingPairs.Add((x.Name, z.Name));
            crossingPairs.Add((y.Name, z.Name));
        }

        for (var i = 0; i < holes.Count; i++)
        for (var j = i + 1; j < holes.Count; j++)
        {
            var (aName, a) = holes[i];
            var (bName, b) = holes[j];
            var separation = a.Axis == b.Axis ? (a.Origin - b.Origin).Length
                : double.Abs((a.Origin - b.Origin).Dot(a.Axis.ToVector().Cross(b.Axis.ToVector())));
            if (separation <= 2d * radius + LinearTolerance && !crossingPairs.Contains((aName, bName)) && !crossingPairs.Contains((bName, aName)))
                return Fail("cross-drill-triple-layout", "Each crossing must be an isolated junction of three concurrent axes. Other bores must stay separated.");
        }

        var faces = CrossDrilledStock(name, stock);
        var shared = new Dictionary<(Point3D, Point3D), BoundaryEdge>();
        var diagonal = radius / double.Sqrt(2d);
        foreach (var (holeName, bore) in holes)
        {
            var axis = bore.Axis.ToVector();
            var reference = TransverseReference(bore.Axis);
            var x = reference.ToVector();
            var y = axis.Cross(x);
            var radials = new[] { x, y, -x, -y };
            var centers = junctions[holeName].OrderBy(point => (point - bore.Origin).Dot(axis)).ToArray();
            var stations = centers.Select(point => (point - bore.Origin).Dot(axis)).ToArray();
            if (stations.Any(station => !CylinderEndsClear(bore, station, diagonal))
                || stations.Zip(stations.Skip(1)).Any(pair => pair.Second - pair.First <= 2d * diagonal + LinearTolerance))
                return Fail("cross-drill-triple-clearance", "The three-way junctions must clear the ends and one another on every bore.");

            var start = Mouth(bore.From);
            var end = Mouth(bore.To);
            AddBoxBoreOpenings(faces, bore.Axis, start, ReverseTrim(end));
            var previous = start;
            for (var k = 0; k <= centers.Length; k++)
            {
                var next = k == centers.Length ? end : Junction(centers[k], -1d);
                var generators = previous.Zip(next, (from, to) => LineEdge(Start(from), Start(to))).ToArray();
                for (var side = 0; side < radials.Length; side++)
                {
                    var outer = ReverseTrim([previous[side], generators[(side + 1) % radials.Length].Forward,
                        Reverse(next[side]), generators[side].Backward]);
                    var wall = new CylinderSurface(bore.Origin, bore.Axis, radius, Direction3D.Create(radials[side]));
                    faces.Add(new(holeName + "." + (k + 1) + "." + (side + 1), "hole:" + holeName,
                        SurfaceGeometry.FromCylinder(wall), [], outer, ReverseSurface: true, AuthoredName: holeName));
                }
                if (k < centers.Length) previous = Junction(centers[k], 1d);
            }

            BoundaryUse[] Mouth(double station)
            {
                var center = bore.Origin + axis * station;
                return radials.Select(radial =>
                {
                    var around = axis.Cross(radial);
                    var circle = new Circle3Curve(center, bore.Axis, radius, Direction3D.Create(radial));
                    return new BoundaryEdge(null, CurveGeometry.FromCircle(circle), new(-double.Pi / 4d, double.Pi / 4d),
                        center + (radial - around) * diagonal, center + (radial + around) * diagonal).Forward;
                }).ToArray();
            }

            BoundaryUse[] Junction(Point3D center, double sign) => radials.Select(radial =>
            {
                var around = axis.Cross(radial);
                var major = Direction3D.Create(axis * sign + radial);
                var first = center + (axis * sign + radial - around) * diagonal;
                var last = center + (axis * sign + radial + around) * diagonal;
                if (shared.TryGetValue((first, last), out var forward)) return forward.Forward;
                if (shared.TryGetValue((last, first), out var reverse)) return reverse.Backward;
                // Each cut ellipse stops where the third cylinder reaches it, at ±r/√2.
                var ellipse = new Ellipse3Curve(center, Direction3D.Create(major.ToVector().Cross(around)),
                    radius * double.Sqrt(2d), radius, major);
                var edge = new BoundaryEdge(null, CurveGeometry.FromEllipse(ellipse), new(-double.Pi / 4d, double.Pi / 4d), first, last);
                shared.Add((first, last), edge);
                return edge.Forward;
            }).ToArray();
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));

        static Point3D Start(BoundaryUse use) => use.Reversed ? use.Edge.End : use.Edge.Start;
        static BoundaryUse Reverse(BoundaryUse use) => use with { Reversed = !use.Reversed };
    }
}
