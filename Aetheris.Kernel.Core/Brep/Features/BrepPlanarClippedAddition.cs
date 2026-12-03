using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    /// <summary>Constructs a line-and-arc prism between a downward-facing XY seat and an inclined plane.
    /// A straight landing can coincide with the seat, sharing one edge directly.</summary>
    internal static BrepBody AddPlanarClippedPrism(BrepBody body, FaceId seat, PlaneSurface slope,
        IReadOnlyList<MarkSegment> outline, double? rootRadius = null)
    {
        const double tolerance = 1e-7;
        var up = new Vector3D(0, 0, 1);
        var x = new Vector3D(1, 0, 0);
        var y = new Vector3D(0, 1, 0);
        var normal = slope.Normal.ToVector();
        if (body.Topology.Shells.Count() != 1 || Surface(body, seat).Plane is not { } plane
            || Outward(body, seat).Dot(up) > -1 + tolerance || normal.Z <= tolerance
            || double.Hypot(normal.X, normal.Y) <= tolerance || outline.Count < 3)
            throw new ArgumentException("Use an inclined lower plane and a downward-facing XY seat on one shell.");
        var gradient = new Vector3D(-normal.X / normal.Z, -normal.Y / normal.Z, 0);
        var origin = plane.Origin;
        var direction = normal * (1 / normal.Z);
        var depths = outline.Select(segment => CurveRange(segment.Curve, segment.Trim, slope.Origin, direction)).ToArray();
        if (depths.Any(depth => depth.Low < -tolerance) || depths.Max(depth => depth.High) <= tolerance
            || outline.Zip(depths).Any(pair => pair.First.Curve.Circle3.HasValue && pair.Second.Low <= tolerance))
            throw new ArgumentException("The lower plane must stay below the seat over the footprint and clear every arc.");
        var xRange = Extent(x);
        var yRange = Extent(y);
        var zRange = new Range(-depths.Max(range => range.High), 0);
        var host = body.Topology.GetFace(seat);
        if (host.LoopIds.SelectMany(loop => body.Topology.GetLoop(loop).CoedgeIds).Select(body.Topology.GetCoedge)
                .Any(use => !CurveRange(body, use.EdgeId, origin, x).Clears(xRange, tolerance)
                         && !CurveRange(body, use.EdgeId, origin, y).Clears(yRange, tolerance))
            || !AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, seat, outline[0].Start, ToleranceContext.Default, default, out var inside) || !inside)
            throw new ArgumentException("The footprint must lie within the seat and clear every existing trim.");
        foreach (var face in body.Topology.Faces.Where(face => face.Id != seat))
            if (!FaceRange(body, face, origin, up).Clears(zRange, tolerance)
                && !FaceRange(body, face, origin, x).Clears(xRange, tolerance)
                && !FaceRange(body, face, origin, y).Clears(yRange, tolerance))
                throw new ArgumentException($"The bounded addition may reach face {face.Id.Value}.");

        var patch = new AnalyticPatchBuilder(body);
        Point3D ProjectToSlope(Point3D point) => point - up * (point - slope.Origin).Dot(direction);
        var top = outline.Select(segment => patch.Vertex(segment.Start)).ToArray();
        var bottom = top.Select(vertex =>
        {
            var point = patch.Point(vertex);
            var lower = ProjectToSlope(point);
            return (lower - point).Length <= tolerance ? vertex : patch.Vertex(lower);
        }).ToArray();
        var rails = top.Zip(bottom, (a, b) => a == b ? (EdgeId?)null : patch.Line(a, b)).ToArray();
        var mouth = new EdgeId[outline.Count];
        var cap = new EdgeId[outline.Count];
        EdgeId? landing = null;
        var major = Direction3D.Create(gradient + up * gradient.LengthSquared);
        for (var i = 0; i < outline.Count; i++)
        {
            var next = (i + 1) % outline.Count;
            var segment = outline[i];
            SurfaceGeometry wall;
            var aligned = true;
            if (segment.Curve.Circle3 is { } circle)
            {
                mouth[i] = patch.Edge(top[i], top[next], segment.Curve, segment.Trim);
                var positive = circle.Normal.Z > 0;
                var ellipse = new Ellipse3Curve(ProjectToSlope(circle.Center), positive ? slope.Normal : Direction3D.Create(-normal),
                    circle.Radius / normal.Z, circle.Radius, major);
                var radial = patch.Point(bottom[i]) - ellipse.Center;
                var start = double.Atan2(radial.Dot(ellipse.YAxis.ToVector()) / ellipse.MinorRadius,
                    radial.Dot(ellipse.XAxis.ToVector()) / ellipse.MajorRadius);
                cap[i] = patch.Edge(bottom[i], bottom[next], CurveGeometry.FromEllipse(ellipse),
                    new(start, start + segment.Trim.End - segment.Trim.Start));
                wall = SurfaceGeometry.FromCylinder(new(circle.Center, Direction3D.Create(up), circle.Radius, circle.XAxis));
                aligned = positive;
            }
            else
            {
                mouth[i] = patch.Line(top[i], top[next]);
                if (rails[i] is null && rails[next] is null)
                {
                    cap[i] = mouth[i];
                    if (rootRadius.HasValue && landing.HasValue)
                        throw new ArgumentException("The clipped root round supports one landing on the seat.");
                    landing = mouth[i];
                    continue;
                }
                cap[i] = patch.Line(bottom[i], bottom[next]);
                var along = Direction3D.Create(outline[next].Start - segment.Start);
                wall = SurfaceGeometry.FromPlane(new(segment.Start, Direction3D.Create(along.ToVector().Cross(up)), along));
            }
            var uses = new List<(EdgeId, bool)> { (mouth[i], true) };
            if (rails[i] is { } first) uses.Add((first, false));
            uses.Add((cap[i], false));
            if (rails[next] is { } last) uses.Add((last, true));
            patch.Face([patch.Loop(uses.ToArray())], wall, aligned, "ClippedWall");
        }
        patch.ReplaceFace(host with { LoopIds = [.. host.LoopIds, patch.Loop(mouth.Select(edge => (edge, false)).ToArray())] });
        patch.Face([patch.Loop(cap.Reverse().Select(edge => (edge, true)).ToArray())],
            SurfaceGeometry.FromPlane(slope), false, "ClippedCap");
        var result = patch.Build();
        if (!BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true).IsSuccess
            || result.Topology.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2))
            throw new ArgumentException("The clipped addition did not produce a closed shell.");
        return rootRadius is { } radius ? SpliceMitredFoot(result, mouth, radius, landing) : result;

        Range Extent(Vector3D axis)
        {
            var ranges = outline.Select(segment => CurveRange(segment.Curve, segment.Trim, origin, axis)).ToArray();
            return new(ranges.Min(range => range.Low), ranges.Max(range => range.High));
        }
    }
}
