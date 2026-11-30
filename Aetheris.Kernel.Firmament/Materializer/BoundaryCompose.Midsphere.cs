using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanCubeMidsphere(string name,
        string boxName, BoundaryBox box, string sphereName, BoundarySphere sphere)
    {
        var span = box.Max - box.Min;
        var half = span.X / 2d;
        var center = box.Min + span * 0.5d;
        var tolerance = half * 1e-12;
        if (double.Abs(span.Y - span.X) > tolerance || double.Abs(span.Z - span.X) > tolerance
            || (sphere.Center - center).Length > tolerance
            || double.Abs(sphere.Radius - half * double.Sqrt(2d)) > tolerance)
            return Fail("cube-midsphere-unsupported",
                "Use a cube and a concentric sphere tangent to its twelve edge midpoints.");

        var disks = new List<BoundaryComposeFace>(6);
        var cornerEdges = new Dictionary<Vector3D, List<BoundaryEdge>>();
        Direction3D[] axes = [XAxis, YAxis, Up];
        string[] negativeSides = ["Left", "Front", "Bottom"];
        string[] positiveSides = ["Right", "Back", "Top"];
        for (var dimension = 0; dimension < axes.Length; dimension++)
        foreach (var sign in new[] { -1d, 1d })
        {
            var outward = axes[dimension].ToVector() * sign;
            var u = axes[(dimension + 1) % 3];
            var v = axes[(dimension + 2) % 3].ToVector() * sign;
            var normal = Direction3D.Create(outward);
            var diskCenter = center + outward * half;
            var circle = new Circle3Curve(diskCenter, normal, half, u);
            var side = sign < 0d ? negativeSides[dimension] : positiveSides[dimension];
            var diskBoundary = new BoundaryUse[4];
            Vector3D[] radial = [u.ToVector(), v, -u.ToVector(), -v];
            for (var quadrant = 0; quadrant < radial.Length; quadrant++)
            {
                var start = radial[quadrant];
                var end = radial[(quadrant + 1) % radial.Length];
                var arc = new BoundaryEdge(name + "." + side + "." + (quadrant + 1), CurveGeometry.FromCircle(circle),
                    new(quadrant * double.Pi / 2d, (quadrant + 1) * double.Pi / 2d),
                    center + (outward + start) * half, center + (outward + end) * half);
                diskBoundary[quadrant] = arc.Forward;
                var corner = outward + start + end;
                if (!cornerEdges.TryGetValue(corner, out var edges))
                    cornerEdges.Add(corner, edges = []);
                edges.Add(arc);
            }
            disks.Add(new(side, boxName + "." + side,
                SurfaceGeometry.FromPlane(new PlaneSurface(diskCenter, normal, u)), [], diskBoundary));
        }

        var faces = new List<BoundaryComposeFace>(disks);
        foreach (var (corner, edges) in cornerEdges.OrderBy(pair => pair.Key.X).ThenBy(pair => pair.Key.Y).ThenBy(pair => pair.Key.Z))
        {
            var first = edges[0];
            var following = edges.Where(edge => edge != first && edge.End == first.Start).ToArray();
            if (following is not [var next])
                return Fail("cube-midsphere-unsupported", "The positioned cube cannot resolve the sphere patch at a corner.");
            var last = edges.Single(edge => edge != first && edge != next);
            // Place the chart seam away from the octant. Each sphere patch
            // uses the same three arcs as its adjacent disks, reversed.
            var reference = Direction3D.Create(new Vector3D(corner.Y, -corner.X, 0d));
            var support = SurfaceGeometry.FromSphere(new SphereSurface(sphere.Center, Up, sphere.Radius, reference));
            faces.Add(new("Corner" + (faces.Count - disks.Count + 1), sphereName, support, [],
                [first.Backward, next.Backward, last.Backward]));
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));
    }
}
