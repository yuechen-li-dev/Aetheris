using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Surfacing;

namespace Aetheris.CLI;

public static partial class StepAnalyzer
{
    private static bool NearContact(Point2D a, Point2D b) =>
        Math.Abs(a.U - b.U) <= 1e-6 && Math.Abs(a.V - b.V) <= 1e-6;

    private static IReadOnlyList<SectionEdgeEvent> TrimEvents(BrepBody body,
        Kernel.Core.Geometry.Curves.BSpline3Curve spline, ParameterInterval domain, SectionFrame frame) =>
        BoundedSurfaceIntersector.SectionSplineEdgeEvents(spline, domain, SectionPlane(frame),
            body.ImportQualification?.SourceDistanceAccuracyMillimetres ?? 0);

    // A rim may be split into two coedges exactly at a stationary point.
    // Check both one-sided signs before treating that vertex as a touch.
    private static IEnumerable<(EdgeId Edge, SectionEdgeEvent Hit)> JoinTrimEvents(
        List<(EdgeId Edge, SectionEdgeEvent Hit)> hits)
    {
        var ends = new List<(EdgeId Edge, SectionEdgeEvent Hit)>();
        foreach (var item in hits)
            if (item.Hit.EndpointSide == 0) yield return item;
            else ends.Add(item);
        while (ends.Count > 0)
        {
            var first = ends[^1];
            ends.RemoveAt(ends.Count - 1);
            int match = ends.FindIndex(e => (e.Hit.Point - first.Hit.Point).Length < 1e-8);
            if (match < 0) { yield return first; continue; }
            var other = ends[match].Hit;
            ends.RemoveAt(match);
            if (first.Hit.Kind == SectionEdgeEventKind.StationaryEnd &&
                other.Kind == SectionEdgeEventKind.StationaryEnd && first.Hit.EndpointSide == other.EndpointSide)
                yield return (first.Edge, first.Hit with { Kind = SectionEdgeEventKind.Touch });
            else yield return first;
        }
    }

    private static void RecordContact(List<SectionContact> contacts, EdgeId edge, SectionEdgeEvent hit, SectionFrame frame)
    {
        var p = ProjectPoint(frame, hit.Point);
        if (contacts.Any(c => NearContact(c.Point, p))) return;
        contacts.Add(new(edge.Value, p, hit.Deviation, hit.Deviation > 1e-12 ? "WithinSourceAccuracy" : "Touch"));
    }

    // A drilled wall can end on a curved roof. Its periodic seam is not a
    // trim event. Classify each angular interval by casting an axial ray.
    private static IReadOnlyList<RawSectionSegment> CylinderWithSplineRim(BrepBody body, Face face,
        CylinderSurface cylinder, SectionFrame frame, ICollection<string> notes, List<SectionContact> contacts)
    {
        var center3 = cylinder.Origin + frame.Normal * (-SignedSectionDistance(cylinder.Origin, frame));
        var center = ProjectPoint(frame, center3);
        var rims = new List<(Kernel.Core.Geometry.Curves.BSpline3Curve Curve, ParameterInterval Trim)>();
        // The section drawing tolerance can exceed the entire height of a
        // grazing cut. Use the trim event resolution for axial parity too.
        const double axialTolerance = 1e-9;
        var caps = new List<double>();
        var hits = new List<(EdgeId Edge, SectionEdgeEvent Hit)>();
        foreach (var group in face.LoopIds.SelectMany(id => body.Topology.GetLoop(id).CoedgeIds)
            .GroupBy(id => body.Topology.GetCoedge(id).EdgeId))
        {
            if (group.Count() == 2) continue;
            var binding = body.Bindings.GetEdgeBinding(group.Key);
            var curve = body.Geometry.GetCurve(binding.CurveGeometryId);
            if (binding.TrimInterval is { } trim && curve.BSpline3 is { } spline)
            {
                rims.Add((spline, trim));
                hits.AddRange(TrimEvents(body, spline, trim, frame).Select(hit => (group.Key, hit)));
            }
            else if (curve.Circle3 is { } circle && binding.TrimInterval is { } span &&
                Math.Abs(Math.Abs(span.End - span.Start) - Math.Tau) < 1e-7)
                caps.Add(SignedSectionDistance(circle.Center, frame));
            else
            {
                notes.Add($"UnsupportedSectionCurve:face={face.Id.Value}:cylindrical-trim-needs-full-rims");
                return [];
            }
        }
        var angles = new List<double>();
        foreach (var (edge, hit) in JoinTrimEvents(hits))
        {
            if (hit.Kind == SectionEdgeEventKind.Touch) RecordContact(contacts, edge, hit, frame);
            var q = ProjectPoint(frame, hit.Point);
            angles.Add(Math.Atan2(q.V - center.V, q.U - center.U));
        }
        var events = angles.Distinct().Order().ToList();
        if (events.Count == 1) events.Add(events[0] + Math.PI);
        if (events.Count == 0) events.Add(.137);
        events.Add(events[0] + Math.Tau);
        var result = new List<RawSectionSegment>();
        bool bore = body.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface == false;
        for (int i = 1; i < events.Count; i++)
        {
            var start = events[i - 1];
            var sweep = events[i] - start;
            if (sweep < 1e-10) continue;
            var sample = start + .411 * sweep;
            var radial = frame.UAxis * Math.Cos(sample) + frame.VAxis * Math.Sin(sample);
            var test = new PlaneSurface(center3, Direction3D.Create(frame.Normal.Cross(radial)), Direction3D.Create(radial));
            int above = caps.Count(z => z > axialTolerance);
            foreach (var (edge, domain) in rims)
                above += BoundedSurfaceIntersector.SectionSplineEdgeEvents(edge, domain, test)
                    .Count(hit => hit.Kind != SectionEdgeEventKind.Touch && (hit.Point - center3).Dot(radial) > 0 &&
                        SignedSectionDistance(hit.Point, frame) > axialTolerance);
            if (above % 2 == 0) continue;
            Point2D At(double t) => new(center.U + cylinder.Radius * Math.Cos(t), center.V + cylinder.Radius * Math.Sin(t));
            var arc = RawSectionSegment.Arc(At(start), At(start + sweep), center, cylinder.Radius, "ccw", sweep)
                with
            {
                SourceFace = face.Id.Value,
                SurfaceFamily = "Cylinder",
                SourceEntity = $"ADVANCED_FACE:{face.Id.Value}",
                MaterialSideEvidence = "axial-ray-spline-rim"
            };
            result.Add(bore ? arc.Reversed() : arc);
        }
        return result;
    }

    private static PlaneSurface SectionPlane(SectionFrame f) =>
        new(f.Origin, Direction3D.Create(f.Normal), Direction3D.Create(f.UAxis));

    private static List<RawSectionSegment> SplineFragments(BrepBody body, Face face, SectionFrame frame,
        double epsilon, List<string> notes)
    {
        var section = BoundedSurfaceIntersector.SectionSplineFace(body, face.Id, SectionPlane(frame), Math.Min(epsilon * .05, 1e-7));
        if (!section.IsSuccess)
        {
            if (section.Classification != SurfaceIntersectionClassification.NoIntersection)
                notes.Add($"UnsupportedSectionCurve:face={face.Id.Value}:surface=BSplineSurfaceWithKnots:{string.Join(",", section.Diagnostics)}");
            return [];
        }

        var result = new List<RawSectionSegment>();
        foreach (var b in section.Branches)
        {
            var curve = b.Curve3D.BSpline3!.Value;
            Point2D At(double t) => ProjectPoint(frame, curve.Evaluate(t));
            if (!Append(b.CurveDomain.Start, b.CurveDomain.End, 0))
            {
                notes.Add($"UnsupportedSectionCurve:face={face.Id.Value}:spline-arrangement-budget");
                return [];
            }

            // The arrangement consumes lines and circular arcs. Preserve trim
            // endpoints, test intermediate positions and split on excess error.
            bool Append(double l, double r, int depth)
            {
                if (depth > 16 || result.Count >= 2048) return false;
                double mid = (l + r) * .5;
                var a = At(l);
                var z = At(r);
                var m = At(mid);
                double x = m.U - a.U, y = m.V - a.V, u = z.U - a.U, v = z.V - a.V;
                double cross = x * v - y * u, len = Math.Sqrt(u * u + v * v);
                bool Split() => Append(l, mid, depth + 1) && Append(mid, r, depth + 1);
                if (len <= epsilon) return Split();
                var samples = Enumerable.Range(0, 17).Select(i => At(l + (r - l) * i / 16)).ToArray();
                RawSectionSegment segment;
                if (Math.Abs(cross) <= epsilon * len * .25)
                {
                    double last = 0;
                    foreach (var q in samples)
                    {
                        var along = ((q.U - a.U) * u + (q.V - a.V) * v) / len;
                        if (along < last - epsilon || Math.Abs((q.U - a.U) * v - (q.V - a.V) * u) > epsilon * len * .5) return Split();
                        last = along;
                    }
                    segment = RawSectionSegment.Line(a, z);
                }
                else
                {
                    var center = new Point2D(a.U + ((x * x + y * y) * v - (u * u + v * v) * y) / (2 * cross),
                        a.V + ((u * u + v * v) * x - (x * x + y * y) * u) / (2 * cross));
                    double Radius(Point2D p) => Math.Sqrt(Math.Pow(p.U - center.U, 2) + Math.Pow(p.V - center.V, 2));
                    double Angle(Point2D p) => Math.Atan2(p.V - center.V, p.U - center.U);
                    double rad = Radius(a), sweep = 0, previous = Angle(a);
                    foreach (var p in samples)
                    {
                        var delta = Math.IEEERemainder(Angle(p) - previous, Math.Tau);
                        if (delta * cross < 0 || Math.Abs(Radius(p) - rad) > epsilon * .5) return Split();
                        previous = Angle(p);
                        sweep += delta;
                    }
                    if (Math.Abs(sweep) > Math.PI + .000001) return Split();
                    segment = RawSectionSegment.Arc(a, z, center, rad, sweep < 0 ? "cw" : "ccw", sweep);
                }
                result.Add(segment with
                {
                    SourceFace = face.Id.Value,
                    SurfaceFamily = "BSplineSurfaceWithKnots",
                    SourceEntity = $"ADVANCED_FACE:{face.Id.Value}",
                    MaterialSideEvidence = $"sampled:{b.Evidence.Method}:arrangementTolerance={epsilon:R}"
                });
                return true;
            }
        }
        notes.Add($"section-spline:face={face.Id.Value}:intervals={section.Branches.Count}:sampled-arrangement-tolerance={epsilon:R}");
        return result;
    }
}
