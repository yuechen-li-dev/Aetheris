using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

internal static partial class BrepImportedEdgeFinish
{
    internal sealed record MarkSegment(Point3D Start, CurveGeometry Curve, ParameterInterval Trim);

    /// <summary>Attaches shallow blind cavities from validated, disjoint, outward-CCW outlines.</summary>
    internal static BrepBody EngravePlanarOutlines(BrepBody body, PlaneSurface frame, double depth,
        IReadOnlyList<IReadOnlyList<MarkSegment>> outlines)
    {
        const double tolerance = 1e-6;
        if (!(depth > tolerance) || !double.IsFinite(depth) || outlines.Count == 0)
            throw new ArgumentException("An engraving needs at least one outline and a finite positive depth.");
        var origin = frame.Origin;
        var normal = frame.Normal.ToVector();
        var u = frame.UAxis.ToVector();
        var v = frame.VAxis.ToVector();
        var all = outlines.SelectMany(loop => loop).ToArray();
        var uRange = Extent(u);
        var vRange = Extent(v);
        Range zRange = new(-depth, 0d);
        var topology = body.Topology;
        var center = frame.Evaluate((uRange.Low + uRange.High) / 2d, (vRange.Low + vRange.High) / 2d);
        var numeric = ToleranceContext.Default;
        var candidates = topology.Faces.Where(face => Surface(body, face.Id).Plane is { } plane
            && (plane.Origin - origin).Dot(normal) is var distance && double.Abs(distance) <= tolerance
            && Outward(body, face.Id).Dot(normal) >= 1d - 1e-12
            && face.LoopIds.SelectMany(loop => topology.GetLoop(loop).CoedgeIds).Select(topology.GetCoedge)
                .All(use => CurveRange(body, use.EdgeId, origin, u).Clears(uRange, tolerance) || CurveRange(body, use.EdgeId, origin, v).Clears(vRange, tolerance))
            && AnalyticPlanarFaceDomain.TryContainsInPlanarFace(body, face.Id, center, numeric, default, out var inside) && inside).ToArray();
        if (candidates is not [var host]) throw new ArgumentException("The mark must lie within one outward planar face and clear its trim boundaries.");

        var box = (from x in new[] { uRange.Low, uRange.High }
                   from y in new[] { vRange.Low, vRange.High }
                   from z in new[] { -depth, 0d }
                   select frame.Evaluate(x, y) + normal * z).ToArray();
        foreach (var other in topology.Faces.Where(face => face.Id != host.Id))
        {
            if (FaceRange(body, other, origin, normal).Clears(zRange, tolerance)
                || FaceRange(body, other, origin, u).Clears(uRange, tolerance)
                || FaceRange(body, other, origin, v).Clears(vRange, tolerance)) continue;
            var surface = Surface(body, other.Id);
            if (surface.Plane is { } plane && Project(box, plane.Origin, plane.Normal.ToVector()).Clears(new(0d, 0d), tolerance)) continue;
            if (surface.Cylinder is { } cylinder && box.All(point =>
                    (point - cylinder.Origin).Cross(cylinder.Axis.ToVector()).Length < cylinder.Radius - tolerance)) continue;
            if (surface.Cone is { } cone)
            {
                var axis = cone.Axis.ToVector();
                var axial = Project(box, cone.Apex, axis);
                var reference = cone.ReferenceAxis.ToVector();
                var radial = Direction3D.Create(reference - axis * reference.Dot(axis)).ToVector();
                var radialMinimum = double.Hypot(MinimumAbsolute(Project(box, cone.Apex, radial)),
                    MinimumAbsolute(Project(box, cone.Apex, axis.Cross(radial))));
                if (axial.High < -tolerance || radialMinimum > double.Max(0d, axial.High) * double.Tan(cone.SemiAngleRadians) + tolerance) continue;
            }
            throw new ArgumentException($"The bounded engraving corridor cannot clear face {other.Id.Value}.");
        }

        var patch = new Patch(body, tolerance, []);
        foreach (var outline in outlines)
        {
            var tops = outline.Select(segment => patch.Vertex(segment.Start)).ToArray();
            var floors = outline.Select(segment => patch.Vertex(segment.Start - normal * depth)).ToArray();
            var rails = tops.Zip(floors, patch.Line).ToArray();
            var mouth = new EdgeId[outline.Count];
            var floor = new EdgeId[outline.Count];
            for (var i = 0; i < outline.Count; i++)
            {
                var next = (i + 1) % outline.Count;
                var segment = outline[i];
                SurfaceGeometry wall;
                var aligned = true;
                if (segment.Curve.Circle3 is { } circle)
                {
                    mouth[i] = patch.Edge(tops[i], tops[next], segment.Curve, segment.Trim);
                    var below = new Circle3Curve(circle.Center - normal * depth, circle.Normal, circle.Radius, circle.XAxis);
                    floor[i] = patch.Edge(floors[i], floors[next], CurveGeometry.FromCircle(below), segment.Trim);
                    wall = SurfaceGeometry.FromCylinder(new(circle.Center, frame.Normal, circle.Radius, circle.XAxis));
                    aligned = circle.Normal.ToVector().Dot(normal) < 0d;
                }
                else
                {
                    mouth[i] = patch.Line(tops[i], tops[next]);
                    floor[i] = patch.Line(floors[i], floors[next]);
                    var along = Direction3D.Create(outline[next].Start - segment.Start);
                    wall = SurfaceGeometry.FromPlane(new(segment.Start, Direction3D.Create(normal.Cross(along.ToVector())), along));
                }
                patch.Finish(wall, [new(mouth[i], false), new(rails[next], false), new(floor[i], true), new(rails[i], true)], aligned, storePcurves: false);
            }
            patch.AttachInnerLoop(host.Id, mouth.Reverse().Select(edge => new Use(edge, true)).ToArray());
            patch.Finish(SurfaceGeometry.FromPlane(new(origin - normal * depth, frame.Normal, frame.UAxis)),
                floor.Select(edge => new Use(edge, false)).ToArray(), storePcurves: false);
        }
        var result = patch.Build([]);
        if (!TopologyGraphValidator.Validate(result.Topology).IsSuccess)
            throw new ArgumentException("Engraving did not produce valid shared boundaries.");
        return result;

        Range Extent(Vector3D axis)
        {
            var ranges = all.Select(segment => CurveRange(segment.Curve, segment.Trim, origin, axis)).ToArray();
            return new(ranges.Min(range => range.Low), ranges.Max(range => range.High));
        }

        static double MinimumAbsolute(Range range) => double.Max(0d, double.Max(range.Low, -range.High));
    }
}
