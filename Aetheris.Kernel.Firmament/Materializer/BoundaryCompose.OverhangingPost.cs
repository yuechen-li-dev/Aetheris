using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanOverhangingPostChamfer(string name, string plateName, BoundaryBox plate,
        string postName, BoundaryCylinder post, string boreName, BoundaryCylinder bore, BoundaryBoreChamfer chamfer)
    {
        var from = post.Origin.Z + post.From;
        var to = post.Origin.Z + post.To;
        var x = post.Origin.X;
        var y = post.Origin.Y;
        var setback = chamfer.Radial;
        var depth = chamfer.Axial;
        var offset = plate.Max.X - x;
        if (post.Axis != Up || bore.Axis != Up || !post.IsFinite || double.Abs(from - plate.Min.Z) > LinearTolerance
            || to <= plate.Max.Z + LinearTolerance || offset <= LinearTolerance || offset >= post.Radius - LinearTolerance
            || x - post.Radius <= plate.Min.X + LinearTolerance || y - post.Radius <= plate.Min.Y + LinearTolerance
            || y + post.Radius >= plate.Max.Y - LinearTolerance || double.Hypot(x - bore.Origin.X, y - bore.Origin.Y) > LinearTolerance
            || bore.IsFinite && (bore.Origin.Z + bore.From > from || bore.Origin.Z + bore.To < to)
            || !(depth > LinearTolerance && 2 * depth < to - from - LinearTolerance && bore.Radius + setback < post.Radius - LinearTolerance))
            return Fail("chamfer-overhang-unsupported", "Use a vertical post crossing only the plate's +X side, flush at the base, and a coaxial bore with room for both chamfers.");

        var angle = double.Acos(offset / post.Radius);
        var span = post.Radius * double.Sin(angle);
        var low = PlateRing(from);
        var high = PlateRing(plate.Max.Z);
        var faces = new List<BoundaryComposeFace>
        {
            Flat("Bottom", plateName, -Up.ToVector(), low[0].Start, Reverse(low)),
        };
        var plateTop = high.Select(edge => edge.Forward).ToArray();
        var inside = Arc(plate.Max.Z, angle, double.Tau - angle, high[2].End, high[2].Start);
        plateTop[2] = inside.Backward;
        faces.Add(Flat("PlateTop", plateName, Up.ToVector(), high[0].Start, plateTop));
        var posts = low.Zip(high, (a, b) => LineEdge(a.Start, b.Start)).ToArray();
        var cylinder = SurfaceGeometry.FromCylinder(new CylinderSurface(post.Origin, Up, post.Radius, XAxis));
        for (var i = 0; i < low.Length; i++)
        {
            var loop = new[] { low[i].Forward, posts[(i + 1) % low.Length].Forward, high[i].Backward, posts[i].Backward };
            if (i == 2) faces.Add(new("Overhang", postName, cylinder, [], loop));
            else faces.Add(Flat("PlateWall." + i, plateName, (low[i].End - low[i].Start).Cross(Up.ToVector()), low[i].Start, loop));
        }

        var outer = Rim(to, post.Radius);
        var lowMouth = Rim(from, bore.Radius + setback);
        var lowBore = Rim(from + depth, bore.Radius);
        var highBore = Rim(to - depth, bore.Radius);
        var highMouth = Rim(to, bore.Radius + setback);
        faces[0] = faces[0] with { SecondTrim = [lowMouth.Forward] };
        faces.Add(new("PostWall", postName, cylinder, [], [high[2].Forward, inside.Forward], SecondTrim: [outer.Backward]));
        faces.Add(Flat("PostTop", postName, Up.ToVector(), outer.Start, [outer.Forward]) with { SecondTrim = [highMouth.Backward] });
        AddBevel("BottomBevel", lowMouth, lowBore, false);
        AddBevel("TopBevel", highBore, highMouth, true);
        faces.Add(new("Bore", boreName, SurfaceGeometry.FromCylinder(new CylinderSurface(bore.Origin, Up, bore.Radius, XAxis)),
            [], [lowBore.Backward], ReverseSurface: true, SecondTrim: [highBore.Forward]));
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces) { RimFinish = chamfer.Name });

        void AddBevel(string label, BoundaryEdge lower, BoundaryEdge upper, bool opensUp)
        {
            var circle = lower.Curve.Circle3!.Value;
            var axis = opensUp ? Up : Direction3D.Create(-Up.ToVector());
            var cone = SurfaceGeometry.FromCone(new ConeSurface(circle.Center, axis, circle.Radius, double.Atan2(setback, depth), XAxis));
            faces.Add(new(label, boreName, cone, [], [lower.Backward], ReverseSurface: true, SecondTrim: [upper.Forward]));
        }

        BoundaryEdge[] PlateRing(double z)
        {
            Point3D[] points = [new(plate.Min.X, plate.Min.Y, z), new(plate.Max.X, plate.Min.Y, z), new(plate.Max.X, y - span, z),
                new(plate.Max.X, y + span, z), new(plate.Max.X, plate.Max.Y, z), new(plate.Min.X, plate.Max.Y, z)];
            return points.Select((point, i) => i == 2 ? Arc(z, -angle, angle, point, points[3])
                : LineEdge(point, points[(i + 1) % points.Length])).ToArray();
        }
        BoundaryEdge Rim(double z, double radius) => BoundaryEdge.Circle(null, new(new(x, y, z), Up, radius, XAxis));
        BoundaryEdge Arc(double z, double lo, double hi, Point3D a, Point3D b) =>
            new(null, CurveGeometry.FromCircle(new(new(x, y, z), Up, post.Radius, XAxis)), new(lo, hi), a, b);
        static BoundaryUse[] Reverse(IEnumerable<BoundaryEdge> edges) => edges.Reverse().Select(edge => edge.Backward).ToArray();
        static BoundaryComposeFace Flat(string label, string trace, Vector3D normal, Point3D origin, BoundaryUse[] trim)
        {
            var axis = Direction3D.Create(normal);
            return new(label, trace, SurfaceGeometry.FromPlane(new PlaneSurface(origin, axis, TransverseReference(axis))), [], trim);
        }
    }
}
