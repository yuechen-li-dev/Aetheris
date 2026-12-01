using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Planar;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal sealed record BoundaryJunctionRound(string Name, string Left, string Right, double Radius);

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanPairedBossRounds(string name, string stockName, BoundaryBox box, string bossName,
        (double X, double Y) center, double radius, double top, (string Name, double Radius) root, (string Name, double Radius) rim)
    {
        var z = box.Max.Z;
        var rootStation = z + root.Radius;
        var rimStation = top - rim.Radius;
        var gap = rimStation - rootStation;
        var outer = radius + root.Radius;
        if (root.Radius <= LinearTolerance || rim.Radius <= LinearTolerance || gap < -1e-9
            || gap > 1e-9 && gap <= LinearTolerance || radius - rim.Radius <= LinearTolerance
            || center.X - outer <= box.Min.X + LinearTolerance || center.X + outer >= box.Max.X - LinearTolerance
            || center.Y - outer <= box.Min.Y + LinearTolerance || center.Y + outer >= box.Max.Y - LinearTolerance)
            return Fail("boss-paired-rounds-unsupported", "Both rounds must fit their supports. They may share a tangent rim but may not overlap.");

        var reference = TransverseReference(Up);
        var bottom = Ring(root.Name + ".Foot", outer, z);
        var rootEnd = Ring(root.Name + ".Contact", radius, rootStation);
        var rimStart = gap > LinearTolerance ? Ring(rim.Name + ".Contact", radius, rimStation) : rootEnd;
        var cap = Ring(rim.Name + ".Cap", radius - rim.Radius, top);
        var faces = BoxPerimeters(box).Select(side => PlanarBoxFace(side.Side, stockName + "." + side.Side, side.Perimeter,
            side.Side == "Top" ? bottom.Backward : null)).ToList();
        var rootTorus = new BoundaryTorus(new(center.X, center.Y, rootStation), Up, outer, root.Radius);
        var rimTorus = new BoundaryTorus(new(center.X, center.Y, rimStation), Up, radius - rim.Radius, rim.Radius);
        faces.Add(TorusTube(root.Name, bossName, TorusSupport(rootTorus, Up, reference), bottom, rootEnd) with { ReverseSurface = true });
        if (gap > LinearTolerance)
            faces.Add(CylinderWall(bossName, new(new(center.X, center.Y, 0), Up, radius, rootStation, rimStation), reference, rootEnd, rimStart));
        faces.Add(TorusTube(rim.Name, bossName, TorusSupport(rimTorus, Up, reference), rimStart, cap));
        faces.Add(CylinderEndFace("BossTop", bossName, reference, atEnd: true, cap));
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));

        BoundaryEdge Ring(string label, double r, double station) =>
            BoundaryEdge.Circle(label, new Circle3Curve(new(center.X, center.Y, station), Up, r, reference));
    }

    internal static KernelResult<BoundaryComposePlan> PlanSpherePostRound(string name, string sphereName, BoundarySphere sphere,
        string postName, BoundaryCylinder post, BoundaryJunctionRound round)
    {
        var radius = round.Radius;
        var major = post.Radius + radius;
        var expandedSphere = sphere.Radius + radius;
        var rise = CircleRadius(expandedSphere, major);
        var halfChord = CircleRadius(sphere.Radius, post.Radius);
        if (!post.IsFinite || !CoaxialStation(post.Origin, post.Axis, sphere.Center, out var center)
            || post.Radius >= sphere.Radius - LinearTolerance || !double.IsFinite(rise) || radius <= LinearTolerance
            || double.Abs(post.From - center) >= halfChord - LinearTolerance || post.To <= center + rise + LinearTolerance)
            return Fail("sphere-post-round-unsupported", "Use a coaxial post narrower than the sphere, starting inside it and extending past the round.");
        var contact = new CoaxialPoint(sphere.Radius * (major / expandedSphere), center + sphere.Radius * (rise / expandedSphere));
        var postContact = new CoaxialPoint(post.Radius, center + rise);
        var top = new CoaxialPoint(post.Radius, post.To);
        var startAngle = double.Atan2(-rise, -major);
        var spans = new List<BoundaryMeridianSpan>();
        AddSphere(spans, "Sphere", sphereName, center, sphere.Radius, -double.Pi / 2d, Latitude(contact, center));
        spans.Add(new(round.Name, sphereName, new PlanarArc((major, postContact.Station), radius, startAngle, -double.Pi - startAngle)));
        AddLine(spans, "Wall", postName, postContact, top);
        AddLine(spans, "Top", postName, top, new(0d, post.To));
        AddLine(spans, null, sphereName, new(0d, post.To), new(0d, center - sphere.Radius));
        var plan = AxialPlan(name, post.Origin, post.Axis, spans);
        return plan.IsSuccess ? KernelResult<BoundaryComposePlan>.Success(plan.Value with { RimFinish = round.Name }) : plan;
    }

    internal static KernelResult<BoundaryComposePlan> PlanToroidalBore(string name, string boxName, BoundaryBox box,
        string torusName, BoundaryTorus torus)
    {
        var center = torus.Center;
        var lower = box.Min.Z - center.Z;
        var upper = box.Max.Z - center.Z;
        var major = torus.MajorRadius;
        var minor = torus.MinorRadius;
        if (torus.Axis.X != 0d || torus.Axis.Y != 0d || lower < -minor || upper > minor
            || center.X - major <= box.Min.X + LinearTolerance || center.X + major >= box.Max.X - LinearTolerance
            || center.Y - major <= box.Min.Y + LinearTolerance || center.Y + major >= box.Max.Y - LinearTolerance)
            return Fail("toroidal-bore-unsupported", "Use a vertical ring torus whose tube spans both plate caps and whose bore clears the four sides.");

        var reference = TransverseReference(Up);
        var bottom = Rim("BoreBottom", box.Min.Z, lower);
        var top = Rim("BoreTop", box.Max.Z, upper);
        var faces = BoxPerimeters(box).Select(side => PlanarBoxFace(side.Side, boxName + "." + side.Side, side.Perimeter,
            side.Side switch { "Bottom" => bottom.Forward, "Top" => top.Backward, _ => null })).ToList();
        // On the inside branch, the torus normal already points into the bore.
        faces.Add(TorusTube("Bore", torusName, TorusSupport(torus, Up, reference), top, bottom));
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));

        BoundaryEdge Rim(string label, double z, double offset)
        {
            var boreRadius = major - CircleRadius(minor, offset);
            return BoundaryEdge.Circle(label, new Circle3Curve(new(center.X, center.Y, z), Up, boreRadius, reference));
        }
    }
}
