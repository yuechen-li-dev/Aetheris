using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;
using static Aetheris.Surfacing.SectionBernstein;

namespace Aetheris.Surfacing;

public enum SectionEdgeEventKind { Crossing, Touch, End, StationaryEnd }
public readonly record struct SectionEdgeEvent(double Parameter, Point3D Point, SectionEdgeEventKind Kind, double Deviation, int EndpointSide = 0);

public static partial class BoundedSurfaceIntersector
{
    /// <summary>Section one spline face, retaining intervals on the support curves
    /// and both original pcurves. The face is A and the cutting plane is B.</summary>
    public static SurfaceIntersectionResult SectionSplineFace(BrepBody body, FaceId id, PlaneSurface plane, double tolerance = 1e-6)
    {
        if (!body.TryGetFaceSurface(id, out var surface) || surface?.BSplineSurfaceWithKnots is not { } s)
            return new($"face-{id.Value}", "cut", SurfaceIntersectionClassification.Unsupported, [], null, ["spline-section-face-required"]);
        var size = s.ControlPoints.SelectMany(row => row).Max(p => (p - plane.Origin).Length) + 1;
        var request = new SurfaceIntersectionRequest($"face-{id.Value}", surface,
            new(s.DomainStartU, s.DomainEndU, s.DomainStartV, s.DomainEndV), "cut", SurfaceGeometry.FromPlane(plane),
            new(-size, size, -size, size), tolerance, tolerance);
        // A STEP edge may be a separately fitted approximation to the true
        // boundary. Only matching uses its declared accuracy. Never relax the
        // paired-curve fit, and cap the search radius even for coarse files.
        var matchTolerance = Math.Max(tolerance, Math.Min(1e-5,
            body.ImportQualification?.SourceDistanceAccuracyMillimetres ?? 0));
        var support = Intersect(request);
        if (!support.IsSuccess) return support;
        if (support.Branches.Any(b => b.PcurveOnA.PolynomialCurve is null || b.PcurveOnB.PolynomialCurve is null))
            return Failure(request, SurfaceIntersectionClassification.Ambiguous, "spline-section-coincident-boundary");
        if (!SplineGraphProjection.TryCreate(s, out var graph))
            return Failure(request, SurfaceIntersectionClassification.Unsupported, "spline-section-needs-injective-trim-chart");
        try
        {
            var edges = new List<(BSpline3Curve Curve, ParameterInterval Domain)>();
            foreach (var loopId in body.Topology.GetFace(id).LoopIds)
            {
                var loop = body.Topology.GetLoop(loopId);
                if (loop.CoedgeIds.Count == 0) throw new Unresolved("vertex-loop");
                foreach (var use in loop.CoedgeIds)
                {
                    var binding = body.Bindings.GetEdgeBinding(body.Topology.GetCoedge(use).EdgeId);
                    var curve = body.Geometry.GetCurve(binding.CurveGeometryId);
                    if (binding.TrimInterval is not { } domain) throw new Unresolved("missing-edge-domain");
                    if (curve.BSpline3 is { } spline) edges.Add((spline, domain));
                    else if (curve.Line3 is { } line)
                        edges.Add((new(1, [line.Evaluate(domain.Start), line.Evaluate(domain.End)], [2, 2], [0, 1],
                            "UNSPECIFIED", false, false, "UNSPECIFIED"), new(0, 1)));
                    else throw new Unresolved("unsupported-trim-" + curve.Kind);
                }
            }

            // Find intersections on the actual STEP edges, including both sides
            // of narrow openings that would disappear in a sampling-only pass.
            var cuts = support.Branches.Select(b => new List<double> { b.CurveDomain.Start, b.CurveDomain.End }).ToArray();
            foreach (var (edge, domain) in edges)
                foreach (var hit in EdgeEvents(edge, domain.Start, domain.End, plane, body.ImportQualification?.SourceDistanceAccuracyMillimetres ?? 0))
                {
                    var point = hit.Point;
                    int matched = -1;
                    for (int i = 0; i < cuts.Length; i++)
                    {
                        var branch = support.Branches[i];
                        var curve = branch.Curve3D.BSpline3!.Value;
                        foreach (var t in Locate(curve, point, matchTolerance))
                        {
                            if (matched >= 0 && matched != i) throw new Unresolved("trim-event-ambiguous");
                            matched = i;
                            cuts[i].Add(t);
                        }
                    }
                    if (matched < 0) throw new Unresolved("trim-event-unmatched");
                }
            var result = new List<SurfaceIntersectionBranch>();
            for (int i = 0; i < cuts.Length; i++)
            {
                var b = support.Branches[i];
                var spline = b.Curve3D.BSpline3!.Value;
                var ordered = cuts[i].Distinct().Order().ToArray();
                for (int j = 1; j < ordered.Length; j++)
                {
                    var interval = new ParameterInterval(ordered[j - 1], ordered[j]);
                    if (interval.End - interval.Start < 1e-10) continue;
                    if (!Contains(spline.Evaluate(Mid(interval)))) continue;
                    result.Add(b with
                    {
                        StableId = b.StableId + "-trim-" + j,
                        CurveDomain = interval,
                        PcurveOnA = PcurveGeometry.Polynomial(interval, b.PcurveOnA.PolynomialCurve!.Value),
                        PcurveOnB = PcurveGeometry.Polynomial(interval, b.PcurveOnB.PolynomialCurve!.Value)
                    });
                }
            }
            return Complete(request, result);

            bool Contains(Point3D p)
            {
                // Parity is invariant under the injective projection. Retry rays
                // hitting vertices instead of double-counting adjacent coedges.
                foreach (double angle in new[] { .223, .841, 1.511 })
                {
                    var ray = graph.UAxis.ToVector() * Math.Cos(angle) + graph.VAxis.ToVector() * Math.Sin(angle);
                    var normal = graph.Normal.ToVector().Cross(ray);
                    var test = new PlaneSurface(p, Direction3D.Create(normal), graph.Normal);
                    int hits = 0;
                    bool vertex = false;
                    foreach (var (edge, domain) in edges)
                    {
                        if (Math.Abs((edge.Evaluate(domain.Start) - p).Dot(normal)) <= tolerance ||
                            Math.Abs((edge.Evaluate(domain.End) - p).Dot(normal)) <= tolerance)
                        { vertex = true; break; }
                        foreach (var hit in EdgeEvents(edge, domain.Start, domain.End, test, 0))
                        {
                            if (hit.Kind == SectionEdgeEventKind.Touch) continue;
                            var x = (hit.Point - p).Dot(ray);
                            if (Math.Abs(x) <= tolerance) throw new Unresolved("ambiguous-trim-side");
                            if (x > 0) hits++;
                        }
                    }
                    if (!vertex) return (hits & 1) == 1;
                }
                throw new Unresolved("trim-ray-degenerate");
            }
        }
        catch (Unresolved e) { return Failure(request, SurfaceIntersectionClassification.Ambiguous, "spline-section-" + e.Message); }
    }

    // Each fitted knot span is regular. Include seam endpoints independently.
    private static IEnumerable<double> Locate(BSpline3Curve curve, Point3D target, double tolerance)
    {
        double Distance(double t) => (curve.Evaluate(t) - target).Length;
        int startControl = 0;
        for (int i = 1; i < curve.KnotValues.Count; i++)
        {
            double a = curve.KnotValues[i - 1], b = curve.KnotValues[i];
            // Reject unrelated spans using their control hull before refining.
            var first = startControl;
            startControl += curve.KnotMultiplicities[i];
            var box = curve.ControlPoints.Skip(first).Take(curve.Degree + 1);
            if (box.All(q => q.X < target.X - tolerance) || box.All(q => q.X > target.X + tolerance) ||
                box.All(q => q.Y < target.Y - tolerance) || box.All(q => q.Y > target.Y + tolerance) ||
                box.All(q => q.Z < target.Z - tolerance) || box.All(q => q.Z > target.Z + tolerance)) continue;
            if (Distance(a) <= tolerance) { yield return a; continue; }
            if (Distance(b) <= tolerance) { yield return b; continue; }
            for (int k = 0; k < 55; k++)
            {
                var third = (b - a) / 3;
                if (Distance(a + third) < Distance(b - third)) b -= third; else a += third;
            }
            double mid = (a + b) / 2;
            if (Distance(mid) <= tolerance) yield return mid;
        }
    }

    /// <summary>Shared edge events for adjacent planar faces in a STEP section.</summary>
    public static IReadOnlyList<Point3D> SectionSplineEdge(BSpline3Curve curve, ParameterInterval domain, PlaneSurface plane)
        => SectionSplineEdgeEvents(curve, domain, plane).Select(hit => hit.Point).ToArray();

    public static IReadOnlyList<SectionEdgeEvent> SectionSplineEdgeEvents(BSpline3Curve curve, ParameterInterval domain,
        PlaneSurface plane, double accuracy = 0) => EdgeEvents(curve, domain.Start, domain.End, plane, accuracy);
}
