using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

internal static partial class BoundaryComposePlanner
{
    internal static KernelResult<BoundaryComposePlan> PlanFrustumSideFlat(string name, string stockName,
        BoundaryFrustum stock, string planeName, BoundaryPlane plane, bool above, string flat)
    {
        var axis = stock.Axis.ToVector();
        var keep = above ? plane.Normal : Direction3D.Create(-plane.Normal.ToVector());
        var inward = keep.ToVector();
        var offset = (stock.Origin - plane.Origin).Dot(inward);
        var smallRadius = double.Min(stock.BottomRadius, stock.TopRadius);
        var largeRadius = double.Max(stock.BottomRadius, stock.TopRadius);
        if (double.Abs(axis.Dot(inward)) > 1e-10 || smallRadius <= LinearTolerance
            || offset <= smallRadius + LinearTolerance || offset >= largeRadius - LinearTolerance)
            return Fail("frustum-flat-unsupported", "Keep the frustum axis with a parallel plane that cuts exactly the larger end rim.");
        if (flat is "Wall" or "SmallEnd" or "LargeEnd" || flat.StartsWith("Wall.", StringComparison.Ordinal))
            return Fail("frustum-flat-name-conflict", "Give the flat a name distinct from the wall and end faces.");

        var widening = stock.BottomRadius < stock.TopRadius;
        var coneAxis = widening ? stock.Axis : Direction3D.Create(-axis);
        var smallCenter = stock.Origin + axis * (widening ? stock.From : stock.To);
        var largeCenter = stock.Origin + axis * (widening ? stock.To : stock.From);
        var slope = (largeRadius - smallRadius) / (stock.To - stock.From);
        var semiAngle = double.Atan(slope);
        if (!(semiAngle > 0d && semiAngle < double.Pi / 2d))
            return Fail("frustum-flat-unsupported", "The frustum must have a finite conical taper.");
        var cone = new ConeSurface(smallCenter, coneAxis, smallRadius, semiAngle, keep);
        var crossing = TransverseConePlaneIntersection.IntersectParallel(cone, plane.Origin, keep);
        if (!crossing.IsSuccess) return Fail("frustum-flat-intersection", crossing.Diagnostics[0].Message);

        var angle = double.Acos(-offset / largeRadius);
        double[] limits = [-angle, 0d, angle, double.Tau - angle];
        var smallCircle = new Circle3Curve(smallCenter, coneAxis, smallRadius, keep);
        var largeCircle = new Circle3Curve(largeCenter, coneAxis, largeRadius, keep);
        var smallPoints = limits.Take(3).Select(smallCircle.Evaluate).ToArray();
        var largePoints = limits.Take(3).Select(largeCircle.Evaluate).ToArray();
        var hyperbola = crossing.Value;
        var halfTrim = double.Asinh(CircleRadius(largeRadius, offset) / offset);
        var flatRim = new BoundaryEdge(flat + ".Rim", CurveGeometry.FromHyperbola(hyperbola),
            new(-halfTrim, halfTrim), largePoints[2], largePoints[0]);
        var chord = LineEdge(largePoints[2], largePoints[0]);
        var rails = new[]
        {
            LineEdge(smallPoints[0], largePoints[0]),
            LineEdge(smallPoints[1], largePoints[1]),
            LineEdge(smallPoints[2], largePoints[2]),
        };
        var smallRim = new BoundaryEdge[3];
        var largeRim = new BoundaryEdge[2];
        var faces = new List<BoundaryComposeFace>();
        for (var sector = 0; sector < 3; sector++)
        {
            var next = (sector + 1) % 3;
            smallRim[sector] = new(null, CurveGeometry.FromCircle(smallCircle),
                new(limits[sector], limits[sector + 1]), smallPoints[sector], smallPoints[next]);
            var upper = flatRim;
            if (sector < 2)
                upper = largeRim[sector] = new(null, CurveGeometry.FromCircle(largeCircle),
                    new(limits[sector], limits[sector + 1]), largePoints[sector], largePoints[next]);
            faces.Add(new("Wall." + (sector + 1), stockName, SurfaceGeometry.FromCone(cone), [],
                [smallRim[sector].Forward, rails[next].Forward, upper.Backward, rails[sector].Backward],
                AuthoredName: "Wall"));
        }
        faces.Add(new("SmallEnd", stockName, SurfaceGeometry.FromPlane(new PlaneSurface(smallCenter,
            Direction3D.Create(-coneAxis.ToVector()), keep)), [], smallRim.Reverse().Select(rim => rim.Backward).ToArray()));
        faces.Add(new("LargeEnd", stockName, SurfaceGeometry.FromPlane(new PlaneSurface(largeCenter, coneAxis, keep)), [],
            [largeRim[0].Forward, largeRim[1].Forward, chord.Forward]));
        faces.Add(new(flat, planeName, SurfaceGeometry.FromPlane(new PlaneSurface(plane.Origin,
            Direction3D.Create(-inward), coneAxis)), [], [flatRim.Forward, chord.Backward]));

        var unclipped = PlanAxialStack(name, [(stockName, stock)], null, null);
        if (!unclipped.IsSuccess) return unclipped;
        var meridian = unclipped.Value.Meridian!;
        var spans = meridian.Spans.Select(span => span with
        {
            Name = span.Name switch
            {
                "Bottom" => widening ? "SmallEnd" : "LargeEnd",
                "Top" => widening ? "LargeEnd" : "SmallEnd",
                null => null,
                _ => "Wall",
            },
        }).ToArray();
        var restoredStock = unclipped.Value with { Meridian = meridian with { Spans = spans } };
        return KernelResult<BoundaryComposePlan>.Success(new(name, faces) { PlaneCut = (flat, restoredStock) });
    }
}
