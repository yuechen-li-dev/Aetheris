using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    /// <summary>
    /// A coaxial bore through a wall: entered square to one flat face, turned to each of <paramref name="steps"/> for its
    /// depth in turn, and out at <paramref name="last"/> through the flat face on the other side, which may lean (the
    /// opening there is an exact ellipse). Steps may grow or shrink, so a seat can be cut from either side.
    /// </summary>
    internal static BrepBody BoreThroughSteps(BrepBody body, Point3D mouth, Direction3D axis,
        IReadOnlyList<(double Radius, double Depth)> steps, double last)
    {
        if (!(last > 1e-6) || steps.Any(step => !(step.Radius > 1e-6) || !(step.Depth > 1e-6) || !double.IsFinite(step.Radius + step.Depth))
            || steps.Select(step => step.Radius).Append(last).Zip(steps.Select(step => step.Radius).Append(last).Skip(1)).Any(pair => double.Abs(pair.First - pair.Second) < 1e-6))
            throw new ArgumentException("Each step needs a positive diameter and depth, and a different diameter from the next.");
        var z = axis.ToVector();
        var spans = new List<(double Start, double End, double Radius)>();
        var at = 0d;
        foreach (var (size, depth) in steps) { spans.Add((at, at + depth, size)); at += depth; }
        spans.Add((at, at, last));
        var any = Direction3D.Create(double.Abs(z.X) < 0.9 ? z.Cross(new(1, 0, 0)) : z.Cross(new(0, 1, 0)));
        var (entry, leaving, reach) = ClearedToolEntry(body, mouth, axis, any, spans, last, new());
        var exit = leaving!;
        var normal = Outward(body, exit.Id);
        // The exit ellipse is longest along the slope: the whole bore is clocked to it, so each wall splits on its axis.
        var slope = normal - z * normal.Dot(z);
        var x = slope.Length > 1e-9 ? Direction3D.Create(slope) : any;
        var y = Direction3D.Create(z.Cross(x.ToVector()));

        var patch = new AnalyticPatchBuilder(body);
        var ring = Ring(0, spans[0].Radius);
        patch.ReplaceFace(entry with { LoopIds = [.. entry.LoopIds, patch.Loop([(ring.A, false), (ring.B, false)])] });
        for (var i = 0; i < spans.Count; i++)
        {
            var (start, end, size) = spans[i];
            if (i > 0)
            {
                // The shoulder between two steps faces the mouth where the bore narrows and the far side where it widens.
                var before = spans[i - 1].Radius;
                var inner = Ring(start, size);
                var narrows = size < before;
                var (wide, slim) = narrows ? (ring, inner) : (inner, ring);
                patch.Face([
                    patch.Loop(narrows ? [(wide.B, true), (wide.A, true)] : [(wide.A, false), (wide.B, false)]),
                    patch.Loop(narrows ? [(slim.A, false), (slim.B, false)] : [(slim.B, true), (slim.A, true)])
                ], SurfaceGeometry.FromPlane(new(mouth + z * start, narrows ? Direction3D.Create(-z) : axis, x)), true, "BoreShoulder");
                ring = inner;
            }
            var far = i + 1 < spans.Count ? Ring(end, size) : Opening(size);
            var a = patch.Line(patch.Start(ring.A), patch.Start(far.A));
            var b = patch.Line(patch.Start(ring.B), patch.Start(far.B));
            var wall = SurfaceGeometry.FromCylinder(new(mouth, axis, size, x));
            patch.Face([patch.Loop([(ring.A, true), (a, false), (far.A, false), (b, true)])], wall, false, "BoreWall");
            patch.Face([patch.Loop([(ring.B, true), (b, false), (far.B, false), (a, true)])], wall, false, "BoreWall");
            ring = far;
        }
        patch.ReplaceFace(exit with { LoopIds = [.. exit.LoopIds, patch.Loop([(ring.B, true), (ring.A, true)])] });
        return Closed(patch, "The bore did not produce a closed shell.");

        (EdgeId A, EdgeId B) Ring(double depth, double size) =>
            (patch.Circle(mouth + z * depth, axis, size, x, 0, double.Pi), patch.Circle(mouth + z * depth, axis, size, x, double.Pi, double.Pi));

        (EdgeId A, EdgeId B) Opening(double size)
        {
            var middle = (reach.Low + reach.High) / 2;
            if (slope.Length <= 1e-9) return Ring(middle, size);
            var along = x.ToVector() - z * (normal.Dot(x.ToVector()) / normal.Dot(z));
            var curve = new Ellipse3Curve(mouth + z * middle, Direction3D.Create(along.Cross(y.ToVector())), size * along.Length, size, Direction3D.Create(along));
            EdgeId Half(double from) => patch.Edge(patch.Vertex(curve.Evaluate(from)), patch.Vertex(curve.Evaluate(from + double.Pi)),
                CurveGeometry.FromEllipse(curve), new(from, from + double.Pi));
            return (Half(0), Half(double.Pi));
        }
    }

    private static BrepBody Closed(AnalyticPatchBuilder patch, string open, bool discard = false, (FaceId Face, SurfaceGeometry Surface)? retarget = null)
    {
        if (retarget is { } turned) patch.Resurface(turned.Face, turned.Surface);
        var result = patch.Build(discard);
        if (!BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true).IsSuccess
            || result.Topology.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2))
            throw new ArgumentException(open);
        return result;
    }
}
