using System.Globalization;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Materializer;
using static Aetheris.Kernel.Firmament.Materializer.RuledBoundaryLoft;

namespace Aetheris.Surfacing;

internal static partial class PatchStockMaterializer
{
    private static readonly double[] Knots = [0d, 1d];

    internal static SculptResult Realize(PatchStockConstruction recipe)
    {
        const double tolerance = BoundaryComposePlanner.LinearTolerance;
        var name = recipe.BaseId;
        var net = recipe.ControlPoints;
        var floor = recipe.Floor;
        SculptResult Fail(string message) => SculptResult.Failure([new("sculpt-patch-stock-invalid", message, name)]);
        if (net.Count is < 2 or > 16 || net[0].Count is < 2 or > 16
            || net.Any(row => row.Count != net[0].Count) || !double.IsFinite(floor))
            return Fail("UnderPatch requires a rectangular Bézier control net with two to sixteen points per direction and a finite floor.");

        var degreeU = net.Count - 1;
        var degreeV = net[0].Count - 1;
        var origin = net[0][0];
        var opposite = net[^1][^1];
        var width = opposite.X - origin.X;
        var depth = opposite.Y - origin.Y;
        if (!double.IsFinite(width) || !double.IsFinite(depth) || width <= tolerance || depth <= tolerance)
            return Fail("UnderPatch requires increasing X and Y axes with positive spans.");

        // Canonicalize the affine XY map so that the side walls are exact planes.
        var controls = new Point3D[net.Count][];
        for (var i = 0; i < controls.Length; i++)
        {
            controls[i] = new Point3D[degreeV + 1];
            for (var j = 0; j < controls[i].Length; j++)
            {
                var point = net[i][j];
                var x = i == degreeU ? opposite.X : origin.X + width * (i / (double)degreeU);
                var y = j == degreeV ? opposite.Y : origin.Y + depth * (j / (double)degreeV);
                if (!(double.Abs(point.X - x) <= tolerance && double.Abs(point.Y - y) <= tolerance
                    && double.IsFinite(point.Z) && (recipe.RoundFootprint is not null || point.Z - floor > tolerance)))
                    return Fail("UnderPatch control points must lie over an even XY grid and strictly above the floor.");
                controls[i][j] = new(x, y, point.Z);
            }
        }

        var roof = new BSplineSurfaceWithKnots(degreeU, degreeV, controls, "UNSPECIFIED", false, false, false,
            [degreeU + 1, degreeU + 1], [degreeV + 1, degreeV + 1], Knots, Knots, "UNSPECIFIED");
        if (recipe.RoundFootprint is { } footprint)
        {
            if (degreeU != 1 || degreeV != 1 || recipe.Fillet is not null)
                return Fail("RoundFootprint requires a bilinear roof with no South blend.");
            return RealizeRound(recipe, footprint, controls, roof);
        }
        BSplineSurfaceWithKnots? blend = null;
        if (recipe.Fillet is { } fillet)
        {
            if (degreeU != 3 || degreeV != 3)
                return Fail("UnderPatch South blends require a bicubic Bézier roof.");
            if (new PatchStockRound(controls, floor, fillet.Radius).Fit() is not { } fitted)
                return Fail("The South blend radius does not produce a bounded, monotone rolling-ball fit on this patch.");
            (roof, blend) = fitted;
        }
        var south = Rail("Roof.South", roof, alongU: true, last: false);
        var north = Rail("Roof.North", roof, alongU: true, last: true);
        var west = Rail("Roof.West", roof, alongU: false, last: false);
        var east = Rail("Roof.East", roof, alongU: false, last: true);
        var faces = new List<BoundaryComposeFace>
        {
            RectangularPatch("Roof", name, SurfaceGeometry.FromBSplineSurfaceWithKnots(roof), south, north, west, east),
        };

        var wallSouth = south;
        var wallEast = new List<BoundaryUse> { east.Backward };
        var wallWest = new List<BoundaryUse> { west.Forward };
        if (blend is not null && recipe.Fillet is { } round)
        {
            wallSouth = Rail(round.Name + ".Wall", blend, alongU: true, last: false);
            var start = Rail(round.Name + ".West", blend, alongU: false, last: false);
            var end = Rail(round.Name + ".East", blend, alongU: false, last: true);
            wallEast.Add(end.Backward);
            wallWest.Insert(0, start.Forward);
            faces.Add(RectangularPatch(round.Name, round.Name, SurfaceGeometry.FromBSplineSurfaceWithKnots(blend), wallSouth, south, start, end));
        }

        IReadOnlyList<BoundaryUse>[] rims = [[wallSouth.Backward], wallEast, [north.Forward], wallWest];
        Point3D[] corners = [wallSouth.Start, wallSouth.End, north.End, north.Start];
        var bottom = corners.Select(point => new Point3D(point.X, point.Y, floor)).ToArray();
        var floorEdges = bottom.Select((point, index) => Line(point, bottom[(index + 1) % 4])).ToArray();
        var seams = bottom.Select((point, index) => Line(point, corners[index])).ToArray();
        var z = new Vector3D(0, 0, 1);
        var up = Direction3D.Create(z);
        faces.Add(Plane("Bottom", bottom[0], Direction3D.Create(-z), Direction3D.Create(new Vector3D(1, 0, 0)),
            floorEdges.Reverse().Select(edge => edge.Backward).ToArray()));
        foreach (var (index, side) in new[] { (0, "South"), (1, "East"), (2, "North"), (3, "West") })
        {
            var next = (index + 1) % 4;
            var normal = Direction3D.Create((bottom[next] - bottom[index]).Cross(z));
            faces.Add(Plane(side, bottom[index], normal, up,
                [floorEdges[index].Forward, seams[next].Forward, .. rims[index], seams[index].Backward]));
        }

        return Complete(recipe, controls, faces);
    }

    private static SculptResult Complete(PatchStockConstruction recipe, Point3D[][] controls,
        IReadOnlyList<BoundaryComposeFace> faces)
    {
        var name = recipe.BaseId;
        var floor = recipe.Floor;
        var built = BoundaryComposeMaterializer.Build(new(name, faces));
        if (!built.IsSuccess)
            return SculptResult.Failure([new("sculpt-patch-stock-invalid",
                string.Join(" | ", built.Diagnostics.Select(item => item.Message)), name)]);
        var identity = string.Create(CultureInfo.InvariantCulture, $"PatchStock|{name}|{floor:R}|") + string.Join("|",
            controls.SelectMany(row => row).Select(point => string.Create(CultureInfo.InvariantCulture, $"{point.X:R},{point.Y:R},{point.Z:R}")));
        if (recipe.Fillet is { } finish) identity += string.Create(CultureInfo.InvariantCulture, $"|{finish.Name}|{finish.Radius:R}");
        if (recipe.RoundFootprint is { } footprint)
            identity += string.Create(CultureInfo.InvariantCulture, $"|Round|{footprint.X:R}|{footprint.Y:R}|{footprint.Radius:R}|{footprint.BoreRadius:R}");
        var stateId = BodyStateId.Derive(identity);
        var inventory = new Dictionary<string, SculptSemanticEntity>(StringComparer.Ordinal)
        {
            [name] = new(name, SculptEntityKind.Body, stateId.Value, "Stock bounded by a Bézier roof, vertical walls and a planar floor."),
        };
        var authority = new ConstructionState(ConstructionState.CurrentSchemaId, ConstructionState.CurrentSchemaVersion, recipe, []);
        SculptValidationEvidence[] evidence = recipe.Fillet is null ? [] : [new("RollingBallFit", true, LocalityEvidenceLevel.SampledConservative,
            null, PatchStockRound.FitTolerance, "The reparameterized roof and blend fit the contact construction at sampled stations.")];
        return new(true, new(stateId, null, name, name, built.Value.Body, null, inventory, null, evidence, ConstructionAuthority: authority), null, evidence, []);
    }

    private static BoundaryEdge Rail(string name, BSplineSurfaceWithKnots surface, bool alongU, bool last)
    {
        var net = surface.ControlPoints;
        if (alongU)
            return SplineEdge(name, net.Select(row => last ? row[^1] : row[0]).ToArray(),
                surface.KnotValuesU.ToArray(), surface.KnotMultiplicitiesU.ToArray(), surface.DegreeU);
        return SplineEdge(name, (last ? net[^1] : net[0]).ToArray(), surface.KnotValuesV.ToArray(),
            surface.KnotMultiplicitiesV.ToArray(), surface.DegreeV);
    }

    private static BoundaryComposeFace Plane(string name, Point3D origin, Direction3D normal, Direction3D axis, BoundaryUse[] trim) =>
        new(name, name, SurfaceGeometry.FromPlane(new(origin, normal, axis)), [], trim);
}
