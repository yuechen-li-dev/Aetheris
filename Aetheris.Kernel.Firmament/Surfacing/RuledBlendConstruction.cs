using System.Globalization;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;

using static Aetheris.Kernel.Firmament.Materializer.RuledBoundaryLoft;

namespace Aetheris.Surfacing;

internal static class RuledBlendConstruction
{
    internal static SculptResult Realize(SemicircularBlendConstruction recipe)
    {
        var (name, blend, radius, height, startAngle, startDistance, endDistance, _) = recipe;
        SculptResult Fail(string message) => SculptResult.Failure([new("sculpt-ruled-blend-invalid", message, name)]);
        if (!double.IsFinite(radius) || !double.IsFinite(height) || !double.IsFinite(startAngle)
            || !double.IsFinite(startDistance) || !double.IsFinite(endDistance)
            || double.Min(startDistance, endDistance) <= 1e-7
            || double.Max(startDistance, endDistance) >= double.Min(radius, height) - 1e-7)
            return Fail("Both setbacks must be positive and fit within the semicircle radius and stock height.");

        var axis = new Vector3D(0, 0, 1);
        var up = Direction3D.Create(axis);
        var across = Direction3D.Create(new Vector3D(1, 0, 0));
        var rate = (endDistance - startDistance) / 2d;
        var floor = new BoundaryEdge[2];
        var shoulder = new BoundaryEdge[2];
        var inset = new BoundaryEdge[2];
        for (var i = 0; i < 2; i++)
        {
            const double sweep = double.Pi / 2d;
            var angle = (startAngle % 360d) * (double.Pi / 180d) + i * sweep;
            var distance = startDistance + rate * i;
            if (Fit(t =>
                {
                    var (sin, cos) = double.SinCos(angle + t * sweep);
                    var radial = new Vector3D(radius * cos, radius * sin, 0);
                    return new(Point3D.Origin + radial, axis.Cross(radial) * sweep, -radial * (sweep * sweep));
                }, axis, -distance, -rate) is not { } fitted)
                return Fail("The angularly paired shoulder and inset rails could not be fitted.");

            var knots = fitted.Knots.SelectMany((knot, index) => Enumerable.Repeat(knot, fitted.Multiplicities[index])).ToArray();
            var side = fitted.Stock.Select((point, index) =>
                point + axis * (height - distance - rate * (knots[index + 1] + knots[index + 2] + knots[index + 3]) / 3d)).ToArray();
            var upper = fitted.Offset.Select(point => point + axis * height).ToArray();
            if (i > 0)
            {
                fitted.Stock[0] = floor[i - 1].End;
                side[0] = shoulder[i - 1].End;
                upper[0] = inset[i - 1].End;
            }
            floor[i] = Edge(fitted.Stock);
            shoulder[i] = Edge(side);
            inset[i] = Edge(upper);
            BoundaryEdge Edge(Point3D[] controls) => SplineEdge(null, controls, fitted.Knots, fitted.Multiplicities, 3);
        }

        var first = new[] { Line(floor[0].Start, shoulder[0].Start), Line(shoulder[0].Start, inset[0].Start) };
        var middle = new[] { Line(floor[0].End, shoulder[0].End), Line(shoulder[0].End, inset[0].End) };
        var last = new[] { Line(floor[1].End, shoulder[1].End), Line(shoulder[1].End, inset[1].End) };
        var bottomChord = Line(floor[1].End, floor[0].Start);
        var topChord = Line(inset[1].End, inset[0].Start);
        var chordNormal = Direction3D.Create((bottomChord.End - bottomChord.Start).Cross(axis));
        BoundaryComposeFace[] faces =
        [
            Strip("Wall.1", name, floor[0], shoulder[0], first[0], middle[0]),
            Strip("Wall.2", name, floor[1], shoulder[1], middle[0], last[0]),
            Strip(blend + ".1", blend, shoulder[0], inset[0], first[1], middle[1]),
            Strip(blend + ".2", blend, shoulder[1], inset[1], middle[1], last[1]),
            Face("Bottom", floor[0].Start, Direction3D.Create(-axis), across, [bottomChord.Backward, floor[1].Backward, floor[0].Backward]),
            Face("Top", inset[0].Start, up, across, [inset[0].Forward, inset[1].Forward, topChord.Forward]),
            Face("FlatWall", bottomChord.Start, chordNormal, up,
                [bottomChord.Forward, first[0].Forward, first[1].Forward, topChord.Backward, last[1].Backward, last[0].Backward]),
        ];
        return BuildState(recipe, faces, string.Create(CultureInfo.InvariantCulture,
            $"SemicircularBlend|{name}|{blend}|{radius:R}|{height:R}|{startAngle:R}|{startDistance:R}|{endDistance:R}"),
            "Semicircular ruled blend body.");
    }

    internal static SculptResult Realize(BoxEdgeBlendConstruction recipe)
    {
        var (name, blend, width, depth, height, start, end, _) = recipe;
        const double tolerance = 1e-7;
        SculptResult Fail(string message) => SculptResult.Failure([new("sculpt-ruled-blend-invalid", message, name)]);
        if (!double.IsFinite(width) || !double.IsFinite(depth) || !double.IsFinite(height) || !double.IsFinite(start) || !double.IsFinite(end)
            || height <= tolerance || double.Min(start, end) <= tolerance || double.Max(start, end) >= double.Min(width, depth) - tolerance)
            return Fail("Both blend radii must be positive and fit within the width and depth of a box with positive height.");

        var axis = new Vector3D(0, 0, 1);
        var up = Direction3D.Create(axis);
        var across = Direction3D.Create(new Vector3D(1, 0, 0));
        var center = new Point3D(width - start, depth - start, 0d);
        const double sweep = double.Pi / 2d;
        if (Fit(t =>
            {
                var (sin, cos) = t == 1d ? (1d, 0d) : double.SinCos(t * sweep);
                var radial = new Vector3D(start * cos, start * sin, 0);
                return new(center + radial, axis.Cross(radial) * sweep, -radial * (sweep * sweep));
            }, axis, end - start) is not { } fitted)
            return Fail("The angularly paired fillet rails could not be fitted.");

        var displacement = new Vector3D(start - end, start - end, height);
        var topControls = fitted.Offset.Select(point => point + displacement).ToArray();
        var bottom = Rim(fitted.Stock, 0d, start);
        var top = Rim(topControls, height, end);
        var seams = bottom.Select((edge, i) => Line(edge.Start, top[i].Start)).ToArray();
        var faces = new List<BoundaryComposeFace>
        {
            Face("Bottom", Point3D.Origin, Direction3D.Create(-axis), across, bottom.Reverse().Select(edge => edge.Backward).ToArray()),
            Face("Top", new(0d, 0d, height), up, across, top.Select(edge => edge.Forward).ToArray()),
            Strip(blend, blend, bottom[2], top[2], seams[2], seams[3]),
        };
        foreach (var (edge, label) in new[] { (0, "MinusY"), (1, "PlusX"), (3, "PlusY"), (4, "MinusX") })
        {
            var next = (edge + 1) % bottom.Length;
            var normal = Direction3D.Create((bottom[edge].End - bottom[edge].Start).Cross(axis));
            faces.Add(Face(label, bottom[edge].Start, normal, up,
                [bottom[edge].Forward, seams[next].Forward, top[edge].Backward, seams[edge].Backward]));
        }

        return BuildState(recipe, faces, string.Create(CultureInfo.InvariantCulture,
            $"BoxEdgeBlend|{name}|{blend}|{width:R}|{depth:R}|{height:R}|{start:R}|{end:R}"), "Box-edge ruled fillet body.");

        BoundaryEdge[] Rim(Point3D[] controls, double z, double radius)
        {
            controls[0] = new(width, depth - radius, z);
            controls[^1] = new(width - radius, depth, z);
            var arc = SplineEdge(null, controls, fitted.Knots, fitted.Multiplicities, 3);
            var origin = new Point3D(0d, 0d, z);
            var x = new Point3D(width, 0d, z);
            var y = new Point3D(0d, depth, z);
            return [Line(origin, x), Line(x, arc.Start), arc, Line(arc.End, y), Line(y, origin)];
        }
    }

    private static SculptResult BuildState(IBaseConstruction recipe, IReadOnlyList<BoundaryComposeFace> faces, string identity, string description)
    {
        var name = recipe.BaseId;
        var built = BoundaryComposeMaterializer.Build(new(name, faces));
        if (!built.IsSuccess)
            return SculptResult.Failure([new("sculpt-ruled-blend-invalid", string.Join(" | ", built.Diagnostics.Select(item => item.Message)), name)]);
        var stateId = BodyStateId.Derive(identity);
        var inventory = new Dictionary<string, SculptSemanticEntity>(StringComparer.Ordinal)
        {
            [name] = new(name, SculptEntityKind.Body, stateId.Value, description),
        };
        var authority = new ConstructionState(ConstructionState.CurrentSchemaId, ConstructionState.CurrentSchemaVersion, recipe, []);
        var evidence = new SculptValidationEvidence("RuledRails", true, LocalityEvidenceLevel.SampledConservative, null, 5e-8,
            "The fitted rails are shared by their incident faces and evaluated with angular correspondence.");
        return new(true, new(stateId, null, name, name, built.Value.Body, null, inventory, null, [evidence],
            ConstructionAuthority: authority), null, [evidence], []);
    }

    private static BoundaryComposeFace Face(string name, Point3D origin, Direction3D normal, Direction3D axis, BoundaryUse[] trim) =>
        new(name, name, SurfaceGeometry.FromPlane(new(origin, normal, axis)), [], trim);
}
