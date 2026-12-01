using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    private static KernelResult<BoundaryComposePlan> PlanSphericalCapChamfer(string name, BoundaryPlane plane, BoundarySphere sphere,
        BoundaryFaceRequest cap, BoundaryFaceRequest disk, BoundaryRimChamfer chamfer)
    {
        if (chamfer.Face != disk.Name && chamfer.Face != name + "." + disk.Name)
            return Fail("chamfer-face-unsupported", $"Select the traced disk '{disk.Name}' to define the setback and angle.");

        var axis = cap.Keep == BoundaryKeep.Above ? plane.Normal : Direction3D.Create(-plane.Normal.ToVector());
        var along = axis.ToVector();
        var station = (plane.Origin - sphere.Center).Dot(along);
        var solved = CoaxialChamfer.OnSphericalCap(sphere.Radius, station, chamfer.Distance, chamfer.SideDistance, chamfer.Angle, LinearTolerance);
        if (!solved.IsSuccess) return KernelResult<BoundaryComposePlan>.Failure(solved.Diagnostics);
        var section = solved.Value;
        var reference = TransverseReference(axis);
        var baseCenter = sphere.Center + along * station;
        var upper = BoundaryEdge.Circle(chamfer.Name + ".SideRim",
            new(sphere.Center + along * section.ContactStation, axis, section.ContactRadius, reference));

        var radialChange = section.ContactRadius - section.DiskRadius;
        var depth = section.ContactStation - station;
        var semiAngle = double.Atan2(double.Abs(radialChange), depth);
        if (semiAngle >= double.Pi / 2d
            || radialChange != 0d && !double.IsFinite(((baseCenter - Point3D.Origin) - along * (section.DiskRadius * (depth / radialChange))).Length))
            return Fail("chamfer-support-out-of-range", "The chamfer generator exceeds the supported conical frame range.");
        var bevel = radialChange == 0d
            ? SurfaceGeometry.FromCylinder(new CylinderSurface(baseCenter, axis, section.DiskRadius, reference))
            : SurfaceGeometry.FromCone(new ConeSurface(baseCenter,
                radialChange > 0d ? axis : Direction3D.Create(-along), section.DiskRadius,
                semiAngle, reference));

        var plan = new List<BoundaryComposeFace> { SphericalFace(cap, sphere, upper, positiveSide: true) };
        BoundaryUse[]? lowerTrim = null;
        if (section.DiskRadius > 0d)
        {
            var lower = BoundaryEdge.Circle(chamfer.Name + ".FaceRim", new(baseCenter, axis, section.DiskRadius, reference));
            var support = SurfaceGeometry.FromPlane(new PlaneSurface(plane.Origin, plane.Normal, reference));
            plan.Add(new(disk.Name, disk.Trace, support, [], [lower.Backward], disk.Reverse));
            lowerTrim = [lower.Forward];
        }
        // Each full circle is a separate trim loop. At a consumed disk the apex
        // belongs to the conical support and needs no collapsed rim.
        plan.Add(new(chamfer.Name, chamfer.Face, bevel, [], Trim: [upper.Backward], SecondTrim: lowerTrim));
        return KernelResult<BoundaryComposePlan>.Success(new(name, plan)
        {
            RimFinish = new(chamfer.Name, section.DiskRadius == 0d ? disk.Name : null),
        });
    }
}
