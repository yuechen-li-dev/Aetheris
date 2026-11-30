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
        var tubeReference = startRim.Curve.Circle3!.Value.XAxis;
        var tube = SurfaceGeometry.FromTorus(new TorusSurface(torus.Center, cylinder.Axis, torus.MajorRadius, torus.MinorRadius, tubeReference));
        return KernelResult<BoundaryComposePlan>.Success(new(name,
        [
            CylinderWall(cylinderName, cylinder, reference, startRim, endRim),
            CylinderEndFace("StartLedge", cylinderName, reference, atEnd: false, startRim, startOuter),
            CylinderEndFace("StartDisk", cylinderName, reference, atEnd: false, startInner),
            CylinderEndFace("EndLedge", cylinderName, reference, atEnd: true, endRim, endOuter),
            CylinderEndFace("EndDisk", cylinderName, reference, atEnd: true, endInner),
            new("LowerTube", torusName, tube, [], [startInner.Forward], SecondTrim: [startOuter.Backward]),
            new("UpperTube", torusName, tube, [], [endOuter.Forward], SecondTrim: [endInner.Backward])
        ]));

        bool HasThreeDistinctRadii(double halfWidth) => halfWidth > LinearTolerance
            && torus.MajorRadius - halfWidth > LinearTolerance
            && cylinder.Radius - (torus.MajorRadius + halfWidth) > LinearTolerance;

        BoundaryEdge Rim(string suffix, Point3D center, double radius) =>
            BoundaryEdge.Circle(name + "." + suffix, new Circle3Curve(center, cylinder.Axis, radius, reference));
    }
}
