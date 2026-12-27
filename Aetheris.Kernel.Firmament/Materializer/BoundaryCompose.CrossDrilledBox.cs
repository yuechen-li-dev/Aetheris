using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanCrossDrilledBox(string name, BoundaryBox stock,
        IReadOnlyList<(string Name, BoundaryCylinder Bore)> holes)
    {
        if (holes.Select(hole => hole.Bore.Axis).Distinct().Count() == 3)
            return PlanTripleCrossDrilledBox(name, stock, holes);
        var junctions = holes.Select(_ => new List<BoundaryUse[]>()).ToArray();
        var directions = new Direction3D?[holes.Count];
        var limits = Enumerable.Repeat(1d, holes.Count).ToArray();
        for (var i = 0; i < holes.Count; i++)
        for (var j = i + 1; j < holes.Count; j++)
        {
            var (firstName, first) = holes[i];
            var (secondName, second) = holes[j];
            var sum = first.Radius + second.Radius;
            if (first.Axis == second.Axis)
            {
                if ((first.Origin - second.Origin).Length <= sum + LinearTolerance)
                    return Fail("cross-drill-overlapping-parallel", "Parallel holes must have separated cylindrical walls.");
                continue;
            }
            if (ClosestCylinderAxes(first, second) is not { } axes)
                return Fail("cross-drill-axes", "Use principal box axes for through holes.");
            var delta = axes.SecondFoot - axes.FirstFoot;
            var gap = delta.Length;
            if (gap > sum + LinearTolerance) continue;
            if (gap <= double.Abs(first.Radius - second.Radius) + LinearTolerance || gap >= sum - LinearTolerance)
                return Fail("cross-drill-junction", "Crossing bores must have a transverse junction with two separate turning heights.");
            var (reachA, reachB) = PartialCylinderJunctionReach(first, second, sum - gap);
            if (!CylinderEndsClear(first, axes.FirstStation, reachA) || !CylinderEndsClear(second, axes.SecondStation, reachB))
                return Fail("cross-drill-breakout", "The wall junction must clear both holes' entry and exit faces.");
            var normal = Direction3D.Create(delta);
            if (!SetChart(i, normal, (gap - second.Radius) / first.Radius)
                || !SetChart(j, Direction3D.Create(-normal.ToVector()), (gap - first.Radius) / second.Radius))
                return Fail("cross-drill-wall-chart", "Each hole's junctions must face the same side of its wall.");
            if (PartialCylinderJunction(firstName + "_" + secondName, first, second, axes.FirstFoot, axes.SecondFoot, gap) is not { } trim)
                return Fail("cross-drill-trim", "The cylinder intersection exceeds the bounded polynomial trim budget.");
            junctions[i].Add(trim.First);
            junctions[j].Add(trim.Second);
        }

        var faces = CrossDrilledStock(name, stock);
        for (var i = 0; i < holes.Count; i++)
        {
            var (holeName, bore) = holes[i];
            var reference = directions[i] ?? TransverseReference(bore.Axis);
            var bands = BuildCylinderBands(holeName, "hole:" + holeName, bore, reference, limits[i], junctions[i], inward: true);
            AddBoxBoreOpenings(faces, bore.Axis, bands.Start, bands.End);
            faces.AddRange(bands.Walls);
        }
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces));

        bool SetChart(int index, Direction3D reference, double cosine)
        {
            if (directions[index] is { } old && old.ToVector().Dot(reference.ToVector()) < 1d - 1e-12d) return false;
            directions[index] = reference;
            limits[index] = double.Min(limits[index], cosine);
            return true;
        }
    }

    internal static BoundaryComposePlan PlanStock(string name, BoundaryBox stock) => new(name, CrossDrilledStock(name, stock));

    private static List<BoundaryComposeFace> CrossDrilledStock(string name, BoundaryBox stock) =>
        BoxPerimeters(stock).Select(side => PlanarBoxFace(side.Side, name + "." + side.Side, side.Perimeter)).ToList();

    private static void AddBoxBoreOpenings(List<BoundaryComposeFace> faces, Direction3D axis,
        BoundaryUse[] start, BoundaryUse[] end)
    {
        var startFace = faces.FindIndex(face => face.Support.Plane is { } plane && plane.Normal.ToVector().Dot(axis.ToVector()) < -0.5d);
        var endFace = faces.FindIndex(face => face.Support.Plane is { } plane && plane.Normal.ToVector().Dot(axis.ToVector()) > 0.5d);
        faces[startFace] = faces[startFace] with { InnerTrims = [.. faces[startFace].InnerTrims, start] };
        faces[endFace] = faces[endFace] with { InnerTrims = [.. faces[endFace].InnerTrims, end] };
    }

    private static (BoundaryComposeFace[] Walls, BoundaryUse[] Start, BoundaryUse[] End) BuildCylinderBands(
        string name, string trace, BoundaryCylinder cylinder, Direction3D reference, double junctionCosine,
        IReadOnlyList<BoundaryUse[]> windows, bool inward)
    {
        var direction = cylinder.Axis.ToVector();
        var start = cylinder.Origin + direction * cylinder.From;
        var end = cylinder.Origin + direction * cylinder.To;
        var away = Direction3D.Create(-reference.ToVector());
        // A wall window can span more than half of the circumference. Leave the seam in the clear band.
        var half = junctionCosine > LinearTolerance ? double.Pi / 2d
            : (double.Acos(double.Clamp(junctionCosine, -1d, 1d)) + double.Pi) / 2d;
        var startCircle = new Circle3Curve(start, cylinder.Axis, cylinder.Radius, reference);
        var endCircle = new Circle3Curve(end, cylinder.Axis, cylinder.Radius, reference);
        var negative = LineEdge(startCircle.Evaluate(-half), endCircle.Evaluate(-half));
        var positive = LineEdge(startCircle.Evaluate(half), endCircle.Evaluate(half));
        var near = new ParameterInterval(-half, half);
        var far = new ParameterInterval(half - double.Pi, double.Pi - half);
        var startNear = Rim(startCircle, near, negative.Start, positive.Start);
        var endNear = Rim(endCircle, near, negative.End, positive.End);
        var startFar = Rim(new(start, cylinder.Axis, cylinder.Radius, away), far, positive.Start, negative.Start);
        var endFar = Rim(new(end, cylinder.Axis, cylinder.Radius, away), far, positive.End, negative.End);

        return ([Wall("Near", reference, [startNear.Forward, positive.Forward, endNear.Backward, negative.Backward], windows),
                 Wall("Far", away, [startFar.Forward, negative.Forward, endFar.Backward, positive.Backward], [])],
            Direct([startFar.Backward, startNear.Backward]), Direct([endNear.Forward, endFar.Forward]));

        BoundaryUse[] Direct(BoundaryUse[] uses) => inward ? ReverseTrim(uses) : uses;
        BoundaryComposeFace Wall(string suffix, Direction3D radial, BoundaryUse[] outer, IReadOnlyList<BoundaryUse[]> holes) =>
            new(name + "." + suffix, trace,
                SurfaceGeometry.FromCylinder(new CylinderSurface(cylinder.Origin, cylinder.Axis, cylinder.Radius, radial)),
                [], Direct(outer), ReverseSurface: inward, AuthoredName: name) { InnerTrims = holes.Select(Direct).ToArray() };

        static BoundaryEdge Rim(Circle3Curve circle, ParameterInterval range, Point3D first, Point3D last) =>
            new(null, CurveGeometry.FromCircle(circle), range, first, last);
    }

    private static BoundaryUse[] ReverseTrim(IEnumerable<BoundaryUse> uses) =>
        uses.Reverse().Select(use => use with { Reversed = !use.Reversed }).ToArray();
}
