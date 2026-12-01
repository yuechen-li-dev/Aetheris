using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class ProfileRuledChamfer
{
    internal static ProfileBoundaryChamferPlanResult TryPlanVariableArc(ResolvedProfile2D profile, ResolvedProfileLoop2D loop,
        ProfileBoundaryChamferTarget target, double startDistance, double endDistance)
    {
        ProfileBoundaryChamferPlanResult Fail(string detail) => new(false, null, null, target, [detail]);
        var bottom = profile.LocalStartDepth ?? -1d;
        var top = profile.LocalEndDepth ?? 1d;
        if (target.Side != ProfileBoundaryChamferSide.Top || target.SegmentIds.Count != 1 || profile.Loops.Count != 1
            || profile.Draft is not null || !loop.IsOuter || loop.Segments.Count != 2
            || loop.Segments.SingleOrDefault(segment => segment.Name == target.SegmentIds[0])?.Geometry is not LineArcCircularArc2D arc
            || double.Abs(arc.SweepAngleRadians - double.Pi) > 1e-8
            || loop.Segments.Count(segment => segment.Geometry is LineArcLineSegment2D) != 1
            || double.Max(startDistance, endDistance) >= double.Min(arc.Radius, top - bottom) - 1e-7)
            return Fail("ProfileVariableChamferRequiresSemicircularPrismRim");

        var frame = profile.EffectiveConstructionPlane;
        var axis = frame.AxisZ.ToVector();
        var center = frame.ToWorld(arc.Center);
        var rate = (endDistance - startDistance) / 2d;
        var low = new BoundaryEdge[2];
        var shoulder = new BoundaryEdge[2];
        var inset = new BoundaryEdge[2];
        for (var i = 0; i < 2; i++)
        {
            var angle = arc.StartAngleRadians + i * double.Pi / 2d;
            var distance = startDistance + rate * i;
            if (Fit(t =>
                {
                    var scale = double.Pi / 2d;
                    var (sin, cos) = double.SinCos(angle + t * scale);
                    var radial = frame.ToWorldVector((cos, sin)) * arc.Radius;
                    return new(center + radial, axis.Cross(radial) * scale, -radial * (scale * scale));
                }, axis, -distance, -rate) is not { } fitted) return Fail("ProfileRuledChamferOffsetFitFailed");

            if (i > 0)
            {
                fitted.Stock[0] = low[i - 1].End - axis * bottom;
                fitted.Offset[0] = inset[i - 1].End - axis * top;
            }
            var knots = fitted.Knots.SelectMany((knot, index) => Enumerable.Repeat(knot, fitted.Multiplicities[index])).ToArray();
            low[i] = Edge(fitted.Stock.Select(point => point + axis * bottom).ToArray());
            shoulder[i] = Edge(fitted.Stock.Select((point, index) =>
                point + axis * (top - distance - rate * (knots[index + 1] + knots[index + 2] + knots[index + 3]) / 3d)).ToArray());
            inset[i] = Edge(fitted.Offset.Select(point => point + axis * top).ToArray());
            BoundaryEdge Edge(Point3D[] points) => SplineEdge(null, points, fitted.Knots, fitted.Multiplicities, 3);
        }

        var first = new[] { Line(low[0].Start, shoulder[0].Start), Line(shoulder[0].Start, inset[0].Start) };
        var middle = new[] { Line(low[0].End, shoulder[0].End), Line(shoulder[0].End, inset[0].End) };
        var last = new[] { Line(low[1].End, shoulder[1].End), Line(shoulder[1].End, inset[1].End) };
        var bottomChord = Line(low[1].End, low[0].Start);
        var topChord = Line(inset[1].End, inset[0].Start);
        var chordNormal = Direction3D.Create((bottomChord.End - bottomChord.Start).Cross(axis));
        BoundaryComposeFace[] faces =
        [
            Strip("Wall.1", loop.Name, low[0], shoulder[0], first[0], middle[0]),
            Strip("Wall.2", loop.Name, low[1], shoulder[1], middle[0], last[0]),
            Strip("Bevel.1", loop.Name, shoulder[0], inset[0], first[1], middle[1]),
            Strip("Bevel.2", loop.Name, shoulder[1], inset[1], middle[1], last[1]),
            Face("Bottom", low[0].Start, Direction3D.Create(-axis), frame.AxisX, [bottomChord.Backward, low[1].Backward, low[0].Backward]),
            Face("Top", inset[0].Start, frame.AxisZ, frame.AxisX, [inset[0].Forward, inset[1].Forward, topChord.Forward]),
            Face("FlatWall", bottomChord.Start, chordNormal, frame.AxisZ,
                [bottomChord.Forward, first[0].Forward, first[1].Forward, topChord.Backward, last[1].Backward, last[0].Backward]),
        ];
        var material = BoundaryComposeMaterializer.Build(new(target.HostBodyId, faces));
        return material.IsSuccess ? new(true, material.Value.Body, material.Value.Correspondence, target, [])
            : Fail(string.Join(" | ", material.Diagnostics.Select(item => item.Message)));
    }

    private static BoundaryComposeFace Face(string name, Point3D origin, Direction3D normal, Direction3D axis, BoundaryUse[] trim) =>
        new(name, name, SurfaceGeometry.FromPlane(new(origin, normal, axis)), [], trim);

    internal static KernelResult<(BrepBody Body, SemanticTopologyCorrespondence Correspondence)> BuildVariableBox(
        string name, IReadOnlyList<double> size, double startDistance, double endDistance, double sideDistance)
    {
        var x = size[0] / 2d;
        var y = size[1] / 2d;
        const int bevel = 2;
        var bottom = Corners(0d, startDistance);
        var top = Corners(size[2], endDistance);
        var lower = Rim(bottom);
        var upper = Rim(top);
        // Shared generators use a common subdivision along Z so the mesh retains the twist.
        const int subdivisions = 16;
        var knots = Enumerable.Range(0, subdivisions + 1).Select(index => (double)index / subdivisions).ToArray();
        var multiplicities = knots.Select(knot => knot is 0d or 1d ? 2 : 1).ToArray();
        var walls = bottom.Select((point, index) => index is bevel or bevel + 1
            ? SplineEdge(null, knots.Select(t => point + (top[index] - point) * t).ToArray(), knots, multiplicities, 1)
            : Line(point, top[index])).ToArray();
        var up = Direction3D.Create(new Vector3D(0, 0, 1));
        var down = Direction3D.Create(-up.ToVector());
        var across = Direction3D.Create(new Vector3D(1, 0, 0));
        var faces = new List<BoundaryComposeFace>
        {
            Face("Bottom", bottom[0], down, across, lower.Select((edge, i) => i == bevel ? edge.Forward : edge.Backward).Reverse().ToArray()),
            Face("Top", top[0], up, across, upper.Select((edge, i) => i == bevel ? edge.Backward : edge.Forward).ToArray()),
            Strip("Bevel", "Bevel", walls[bevel + 1], walls[bevel], lower[bevel], upper[bevel]),
        };
        string[] wallNames = ["-Y", "+X", "", "+Y", "-X"];
        for (var i = 0; i < bottom.Length; i++)
        {
            if (i == bevel) continue;
            var next = (i + 1) % bottom.Length;
            var normal = Direction3D.Create((bottom[next] - bottom[i]).Cross(up.ToVector()));
            faces.Add(Face(wallNames[i], bottom[i], normal, up,
                [lower[i].Forward, walls[next].Forward, upper[i].Backward, walls[i].Backward]));
        }
        return BoundaryComposeMaterializer.Build(new(name, faces));

        Point3D[] Corners(double z, double setback) =>
            [new(-x, -y, z), new(x, -y, z), new(x, y - setback, z), new(x - sideDistance, y, z), new(-x, y, z)];

        BoundaryEdge[] Rim(Point3D[] points) => points.Select((point, i) =>
        {
            var next = points[(i + 1) % points.Length];
            return i == bevel ? Line(next, point) : Line(point, next);
        }).ToArray();
    }
}
