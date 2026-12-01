using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal readonly record struct BoundaryTorus(Point3D Center, Direction3D Axis, double MajorRadius, double MinorRadius);

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanCylinderWithTorus(string name,
        string torusName, BoundaryTorus torus, string cylinderName, BoundaryCylinder cylinder)
    {
        var axis = cylinder.Axis.ToVector();
        var offset = torus.Center - cylinder.Origin;
        var station = offset.Dot(axis);
        var lower = cylinder.From - station;
        var upper = cylinder.To - station;
        var tolerance = 1e-12 * cylinder.Radius;
        if (!cylinder.IsFinite || !double.IsFinite(station)
            || axis.Cross(torus.Axis.ToVector()).Length > 1e-12 || (offset - axis * station).Length > tolerance
            || cylinder.Radius < torus.MajorRadius + torus.MinorRadius
            || lower <= -torus.MinorRadius + LinearTolerance || lower >= -LinearTolerance
            || upper <= LinearTolerance || upper >= torus.MinorRadius - LinearTolerance)
            return Fail("torus-cylinder-band-unsupported",
                "Use a finite cylinder coaxial with the ring torus and at least as wide. Its ends must cut the tube on opposite sides of the torus center.");

        var lowerHalfWidth = CircleRadius(torus.MinorRadius, lower);
        var upperHalfWidth = CircleRadius(torus.MinorRadius, upper);
        if (!HasThreeDistinctRadii(lowerHalfWidth) || !HasThreeDistinctRadii(upperHalfWidth))
            return Fail("torus-cylinder-band-unsupported", "Each end plane must leave a positive-width ledge and intersect the tube in a positive-width ring.");

        var reference = TransverseReference(cylinder.Axis);
        var lowerCenter = cylinder.Origin + axis * cylinder.From;
        var upperCenter = cylinder.Origin + axis * cylinder.To;
        var startRim = Rim("StartRim", lowerCenter, cylinder.Radius);
        var endRim = Rim("EndRim", upperCenter, cylinder.Radius);
        var startOuter = Rim("StartOuterJunction", lowerCenter, torus.MajorRadius + lowerHalfWidth);
        var endOuter = Rim("EndOuterJunction", upperCenter, torus.MajorRadius + upperHalfWidth);
        var startInner = Rim("StartInnerJunction", lowerCenter, torus.MajorRadius - lowerHalfWidth);
        var endInner = Rim("EndInnerJunction", upperCenter, torus.MajorRadius - upperHalfWidth);
        var tube = TorusSupport(torus, cylinder.Axis, startRim.Curve.Circle3!.Value.XAxis);
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            CylinderWall(cylinderName, cylinder, reference, startRim, endRim),
            CylinderEndFace("StartLedge", cylinderName, reference, atEnd: false, startRim, startOuter),
            CylinderEndFace("StartDisk", cylinderName, reference, atEnd: false, startInner),
            CylinderEndFace("EndLedge", cylinderName, reference, atEnd: true, endRim, endOuter),
            CylinderEndFace("EndDisk", cylinderName, reference, atEnd: true, endInner),
            TorusTube("LowerTube", torusName, tube, startInner, startOuter),
            TorusTube("UpperTube", torusName, tube, endOuter, endInner)
        ]));

        bool HasThreeDistinctRadii(double halfWidth) => halfWidth > LinearTolerance
            && torus.MajorRadius - halfWidth > LinearTolerance
            && cylinder.Radius - (torus.MajorRadius + halfWidth) > LinearTolerance;

        BoundaryEdge Rim(string suffix, Point3D center, double radius) =>
            BoundaryEdge.Circle(name + "." + suffix, new Circle3Curve(center, cylinder.Axis, radius, reference));
    }

    internal static KernelResult<BoundaryComposePlan> PlanBoxWithTorus(string name,
        string boxName, BoundaryBox box, string torusName, BoundaryTorus torus)
    {
        var center = torus.Center;
        var radius = torus.MajorRadius + torus.MinorRadius;
        var lower = box.Min.Z - center.Z;
        var upper = box.Max.Z - center.Z;
        if (torus.Axis.X != 0d || torus.Axis.Y != 0d
            || center.X - radius < box.Min.X || center.X + radius > box.Max.X
            || center.Y - radius < box.Min.Y || center.Y + radius > box.Max.Y
            || lower <= -torus.MinorRadius + LinearTolerance || lower >= -LinearTolerance
            || upper <= LinearTolerance || upper >= torus.MinorRadius - LinearTolerance)
            return Fail("torus-box-band-unsupported", "Use a vertical ring torus contained by the four box sides, with the top and bottom cutting the tube on opposite sides of its center.");

        var lowerWidth = CircleRadius(torus.MinorRadius, lower);
        var upperWidth = CircleRadius(torus.MinorRadius, upper);
        if (radius - (torus.MajorRadius + lowerWidth) <= LinearTolerance
            || radius - (torus.MajorRadius + upperWidth) <= LinearTolerance)
            return Fail("torus-box-band-unsupported", "Both circular openings must clear the outside edges of the box.");

        // Keep the periodic seam clear of contacts on the four side planes.
        var reference = Direction3D.Create(new Vector3D(1, 1, 0));
        var bottomOuter = Rim("BottomOuterJunction", box.Min.Z, torus.MajorRadius + lowerWidth);
        var bottomInner = Rim("BottomInnerJunction", box.Min.Z, torus.MajorRadius - lowerWidth);
        var topOuter = Rim("TopOuterJunction", box.Max.Z, torus.MajorRadius + upperWidth);
        var topInner = Rim("TopInnerJunction", box.Max.Z, torus.MajorRadius - upperWidth);
        var tube = TorusSupport(torus, Up, reference);
        var patches = BoxPerimeters(box).Select(side => PlanarBoxFace(side.Side, boxName + "." + side.Side,
            side.Perimeter, side.Side switch { "Bottom" => bottomOuter.Forward, "Top" => topOuter.Backward, _ => null })).ToList();
        patches.Add(CylinderEndFace("BottomDisk", boxName, reference, atEnd: false, bottomInner) with { Trace = boxName + ".Bottom" });
        patches.Add(CylinderEndFace("TopDisk", boxName, reference, atEnd: true, topInner) with { Trace = boxName + ".Top" });
        patches.Add(TorusTube("LowerTube", torusName, tube, bottomInner, bottomOuter));
        patches.Add(TorusTube("UpperTube", torusName, tube, topOuter, topInner));
        return KernelResult<BoundaryComposePlan>.Success(new(name, patches));

        BoundaryEdge Rim(string suffix, double z, double rimRadius) =>
            BoundaryEdge.Circle(name + "." + suffix, new Circle3Curve(new(center.X, center.Y, z), Up, rimRadius, reference));
    }

    private static SurfaceGeometry TorusSupport(BoundaryTorus torus, Direction3D axis, Direction3D reference) =>
        SurfaceGeometry.FromTorus(new TorusSurface(torus.Center, axis, torus.MajorRadius, torus.MinorRadius, reference));

    private static BoundaryComposeFace TorusTube(string name, string trace, SurfaceGeometry tube, BoundaryEdge first, BoundaryEdge second) =>
        new(name, trace, tube, [], [first.Forward], SecondTrim: [second.Backward]);
}
