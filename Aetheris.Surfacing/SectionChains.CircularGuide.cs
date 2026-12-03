using System.Diagnostics;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

/// <summary>An XY circular guide with section size interpolated linearly in angle.</summary>
public sealed record SectionCircularGuide(string Name, Point3D Center, double Radius, double StartAngleRadians,
    double SweepAngleRadians, double Thickness)
{
    public Section SectionAt(string id, double halfWidth, double fraction) =>
        new(id, FrameAt(fraction), new(id + "Outline", SquareSpans(halfWidth, inner: false), "Outer.1"));

    internal SectionFrame FrameAt(double fraction)
    {
        var (sine, cosine) = double.SinCos(StartAngleRadians + fraction * SweepAngleRadians);
        var radial = new Vector3D(cosine, sine, 0d);
        return SectionFrame.Create(Center + radial * Radius, radial, new(0d, 0d, -double.Sign(SweepAngleRadians)));
    }

    internal static SectionProfileSpan[] SquareSpans(double halfWidth, bool inner)
    {
        var h = halfWidth;
        SectionPoint2D[] points = [new(-h, -h), new(h, -h), new(h, h), new(-h, h)];
        if (inner) Array.Reverse(points);
        return points.Select((point, i) => new SectionProfileSpan((inner ? "Inner." : "Outer.") + (i + 1),
            new SectionProfileCurve.Line(point, points[(i + 1) % points.Length]))).ToArray();
    }
}

public static partial class SectionChainMaterializer
{
    private static SectionChainMaterializationResult MaterializeCircularGuide(SectionChain chain, SectionCircularGuide guide)
    {
        const double railTolerance = 2e-7d;
        const double clearance = 5d * railTolerance;
        var started = Stopwatch.GetTimestamp();
        SectionChainMaterializationResult Reject(string code, string message) => Failure(chain, [new(code, message)],
            Stopwatch.GetElapsedTime(started).TotalMilliseconds, 0d);

        var span = double.Abs(guide.SweepAngleRadians);
        if (chain.Sections is not [var rear, var front] || chain.Correspondence.Count != 0
            || chain.TransitionPolicy != SectionTransitionPolicy.Ruled || chain.Continuity != SectionChainContinuity.G0
            || chain.StartTermination != SectionTermination.Cap || chain.EndTermination != SectionTermination.Cap
            || chain.EndContinuity != SectionChainCapContinuity.G0 || !double.IsFinite(guide.Radius)
            || !double.IsFinite(guide.StartAngleRadians) || !(span > Tolerance && span <= double.Pi)
            || !double.IsFinite(guide.Thickness) || guide.Thickness < 0d)
            return Reject("loft-guide-invalid", "A circular guide needs two capped ruled sections and an arc of up to 180 degrees.");

        if (!CenteredSquare(rear, 0d, out var rearWidth) || !CenteredSquare(front, 1d, out var frontWidth))
            return Reject("loft-guide-profile-invalid", "The two square sections must use the circular guide's terminal frames and matching side order.");
        var widest = double.Max(rearWidth, frontWidth);
        if (guide.Radius - widest <= clearance)
            return Reject("loft-guide-axis-clearance", "The widest section must clear the arc axis.");
        if (double.Min(rearWidth, frontWidth) - guide.Thickness <= clearance)
            return Reject("loft-guide-bore-clearance", "Thickness must leave a positive opening at both sections.");

        // A corner follows (R + x(t)) times the rotating radial vector, with
        // x and z linear in angle. Bound the fourth derivative in angle for
        // cubic Hermite interpolation, including the taper term.
        var fourthDerivative = guide.Radius + widest + 4d * double.Abs(frontWidth - rearWidth) / span;
        var neededSpans = double.Ceiling(double.Max(span / (double.Pi / 8d),
            span * double.Pow(fourthDerivative / (384d * railTolerance), 0.25d)));
        if (neededSpans > 1024d)
            return Reject("loft-guide-rail-fit-limit", "The circular guide exceeds the polynomial rail fitting budget.");

        var hollow = guide.Thickness > 0d;
        var source = Prepare(WithBore(rear, rearWidth));
        var target = Prepare(WithBore(front, frontWidth));
        var sourceCorners = Corners(source.Section);
        var targetCorners = Corners(target.Section);
        var map = Enumerable.Range(0, sourceCorners.Length).ToArray();
        var rails = map.Select(index => new RuledBoundary.BSpline(source.Section.Profile.Spans[index].SpanId,
            FitRail(sourceCorners[index], targetCorners[index], source.StartPoints[index], target.StartPoints[index], (int)neededSpans))).ToArray();
        var patches = new ISectionChainTransitionPatch[rails.Length];
        for (var i = 0; i < rails.Length; i++)
        {
            var next = i == 3 ? 0 : i == 7 ? 4 : i + 1;
            var a = rails[i];
            var b = rails[next];
            var lowered = RuledSurfaceLowering.Lower(new(chain.StableId + ":" + a.StableId, RuledConstructionKind.RuledTransition,
                a, b, new(a.StableId, guide.Name, "corner-rail"), new(b.StableId, guide.Name, "corner-rail")));
            if (lowered.Patch is not { } patch || !lowered.IsSuccess)
                return Reject("loft-guide-rail-lowering-invalid", string.Join(" | ", lowered.Diagnostics.Select(d => d.Message)));
            var guided = new CircularGuideTransitionPatch(patch, a.Curve, b.Curve);
            if (HasFoldover(guided)) return Reject("loft-guide-foldover", "The guided side's Jacobian is singular or reverses orientation.");
            patches[i] = guided;
        }

        var transitions = new[] { (new PreparedTransition(0, source, target, map), patches) };
        var transitionMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        try
        {
            var (body, evidence, startCap, endCap) = BuildBody(chain, [source, target], transitions, hollow ? 4 : null);
            var stitchingMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds - transitionMs;
            var validation = BrepBindingValidator.Validate(body, true);
            if (!validation.IsSuccess)
                return Reject("loft-guide-brep-invalid", string.Join(" | ", validation.Diagnostics.Select(d => d.Message)));
            if (body.Topology.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2 || uses.Count(use => use.IsReversed) != 1))
                return Reject("loft-guide-shell-open", "Every edge must have two oppositely oriented uses.");
            var pcurves = BrepPcurveValidator.Validate(body, 1e-5d, requireEveryCoedge: true);
            if (!pcurves.IsValid) return Reject("loft-guide-pcurve-invalid", string.Join(" | ", pcurves.Diagnostics));
            return new(chain, body, Structure(chain), evidence, [],
                new(0d, 0d, transitionMs, stitchingMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds - transitionMs - stitchingMs))
            {
                StartCap = startCap, EndCap = endCap, PreviewSource = body.Clone(),
                Pcurves = new(pcurves.PcurveCount, pcurves.EdgeCount, pcurves.MaximumReconstructionDeviation, pcurves.DomainValid,
                    pcurves.OrientationConsistent, pcurves.LoopClosureValid, 1e-5d)
            };
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return Reject("loft-guide-materialization-invalid", exception.Message);
        }

        bool CenteredSquare(Section section, double t, out double halfWidth)
        {
            halfWidth = section.Profile.Spans.FirstOrDefault()?.Curve is SectionProfileCurve.Line line ? -line.Start.X : 0d;
            if (!(halfWidth > clearance && double.IsFinite(halfWidth))) return false;
            var expected = guide.SectionAt(section.SectionId, halfWidth, t);
            return section.Frame == expected.Frame && section.Profile.Spans.SequenceEqual(expected.Profile.Spans)
                && section.Profile.SeamSpanId == expected.Profile.SeamSpanId;
        }

        Section WithBore(Section section, double halfWidth) => hollow ? section with
        {
            Profile = section.Profile with { Spans = [.. section.Profile.Spans, .. SectionCircularGuide.SquareSpans(halfWidth - guide.Thickness, inner: true)] }
        } : section;

        static SectionPoint2D[] Corners(Section section) => section.Profile.Spans.Select(item => ((SectionProfileCurve.Line)item.Curve).Start).ToArray();

        BSpline3Curve FitRail(SectionPoint2D a, SectionPoint2D b, Point3D start, Point3D end, int spans)
        {
            var controls = new List<Point3D>(3 * spans + 1) { start };
            var knots = Enumerable.Range(0, spans + 1).Select(i => (double)i / spans).ToArray();
            var multiplicities = Enumerable.Repeat(3, knots.Length).ToArray();
            multiplicities[0] = multiplicities[^1] = 4;
            var previous = start;
            var previousTangent = Sample(0d).Tangent;
            var third = 1d / (3d * spans);
            for (var i = 1; i <= spans; i++)
            {
                var (point, tangent) = Sample(knots[i]);
                if (i == spans) point = end;
                controls.Add(previous + previousTangent * third);
                controls.Add(point - tangent * third);
                controls.Add(point);
                previous = point;
                previousTangent = tangent;
            }
            return new(3, controls, multiplicities, knots, "UNSPECIFIED", false, false, "UNSPECIFIED");

            (Point3D Point, Vector3D Tangent) Sample(double t)
            {
                var frame = guide.FrameAt(t);
                var radial = frame.XAxis.ToVector();
                var up = frame.YAxis.ToVector();
                var local = Lerp(a, b, t);
                var rotation = new Vector3D(-radial.Y, radial.X, 0d) * (guide.SweepAngleRadians * (guide.Radius + local.X));
                return (frame.Transform(local), radial * (b.X - a.X) + up * (b.Y - a.Y) + rotation);
            }
        }
    }

    private sealed record CircularGuideTransitionPatch(RuledSurfacePatch Patch, BSpline3Curve Start, BSpline3Curve End) : ISectionChainTransitionPatch
    {
        public SurfaceGeometry ExactSurface => Patch.ExactSurface;
        public SurfaceMaterializationKind MaterializationKind => Patch.MaterializationKind;
        public Point3D Evaluate(double u, double v) => Patch.Evaluate(v, u);
        public BSpline3Curve? LongitudinalBoundary(bool atEndU) => atEndU ? End : Start;
    }
}
