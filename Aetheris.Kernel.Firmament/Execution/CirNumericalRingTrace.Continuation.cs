using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Execution;

internal static partial class CirNumericalRingTrace
{
    private static SurfaceIntersectionResult ContinueLoops(RestrictedFieldDiscovery search, CylinderSurface wall,
        double height, TorusSurface torus, SdfTape tape, int maxSpans)
    {
        var tol = new ToleranceContext(1e-10, 1e-10);
        var grid = search.SampleCandidates();
        var extraction = RestrictedFieldMarchingSquaresExtractor.Extract(grid, search.Field.Parameterization, tol);
        if (!extraction.Success || extraction.Segments.Count == 0 || grid.Counts.UnknownCellCount > 0 ||
            extraction.Segments.Any(s => s.Diagnostics.Count != 0))
            return Deferred("cir-ring-unresolved-contour");

        // Identify the seam for connectivity only. Keep the continuation chart unbounded in U.
        static SurfaceTrimContourPoint2D Wrap(SurfaceTrimContourPoint2D p) => p.U == 1 ? p with { U = 0 } : p;
        var stitched = SurfaceTrimContourStitcher.Stitch(extraction with
        {
            Segments = extraction.Segments.Select(s => s with { A = Wrap(s.A), B = Wrap(s.B) }).ToArray()
        }, tol);
        if (!stitched.Success || stitched.ClosedLoopCount != stitched.Chains.Count || stitched.Chains.Count == 0)
            return Deferred("cir-ring-open-or-ambiguous-contour");

        var branches = new List<SurfaceIntersectionBranch>();
        var radius = wall.Radius;
        var cell = double.Hypot(double.Tau * radius, height) / search.Divisions;
        var stepLimit = double.Min(cell, double.Min(radius, torus.MinorRadius) / 8);
        var dx = double.Pi * radius / search.Divisions;
        var dy = height / (2 * search.Divisions);
        // An isolated contact may have no marching-squares segments at all.
        // Check every surviving patch, including those away from the seeds.
        foreach (var c in search.Candidates)
            if (!RegularOrEmpty((2 * c.I + 1) * dx, (2 * c.J + 1) * dy, dx, dy, 6))
                return Deferred("cir-ring-unresolved-contact");

        foreach (var chain in stitched.Chains)
        {
            var seed = chain.Points[0];
            var start = new Vector3D(seed.U * double.Tau * radius, seed.V * height, 0);
            if (!Gradient(start, out var normal) || !normal.TryNormalize(out var direction) ||
                Correct(start, direction, cell / 2) is not { } first)
                return Deferred("cir-ring-singular-seed");

            var stations = new List<Station> { first };
            var knots = new List<double> { 0 };
            var step = stepLimit;
            var worst = 0d;
            while (true)
            {
                if (stations.Count > int.Min(2048, maxSpans)) return Deferred("cir-ring-fit-budget");
                if (step < 1e-8) return Deferred("cir-ring-continuation-stalled");
                var current = stations[^1];
                var chart = current.OnWall;
                var at = new Vector3D(radius * chart.Value.X, chart.Value.Y, 0);
                var tangent = new Vector3D(radius * chart.Derivative.X, chart.Derivative.Y, 0);
                var back = new Vector3D(radius * Unwrap(first.OnWall.Value.X, chart.Value.X),
                    first.OnWall.Value.Y, 0) - at;
                var close = stations.Count > 4 && back.Length <= step * 1.1 &&
                    back.Dot(tangent) > .98 * back.Length && first.Edge.Derivative.Dot(current.Edge.Derivative) > .98;
                // Predictor in the wall metric. The correction direction is fixed
                // so the displacement along the old tangent stays exactly step.
                var trial = close ? first : Correct(at + tangent * step, new(-tangent.Y, tangent.X, 0), step / 3);
                if (trial is not { } next || current.Edge.Derivative.Dot(next.Edge.Derivative) < .97)
                {
                    step *= .5;
                    continue;
                }
                next = next with
                {
                    OnWall = Unwrapped(next.OnWall, chart, false),
                    OnRing = Unwrapped(next.OnRing, current.OnRing, true)
                };
                // Third-order chord correction gives a common length parameter
                // for the 3D spline and both UVs with unit 3D endpoint speeds.
                var length = (current.Edge.Value - next.Edge.Value).Length *
                    (1 + (current.Edge.Derivative - next.Edge.Derivative).LengthSquared / 24);
                var error = SpanError(current, next, length);
                if (!(error <= Target * .7))
                {
                    step *= .5;
                    continue;
                }
                worst = double.Max(worst, error);
                stations.Add(next);
                knots.Add(knots[^1] + length);
                if (close) break;
                step = double.Min(stepLimit, step * (error < Target / 10 ? 1.4 : 1));
            }

            // A short return to the seed must not silently skip part of a chain.
            if (chain.Points.Any(p => p.Point3D is not { } point ||
                !stations.Any(s => (s.Edge.Value - point).LengthSquared <= cell * cell)))
                return Deferred("cir-ring-chain-mismatch");
            var domain = new ParameterInterval(0, knots[^1]);
            branches.Add(new($"cir-ring-{chain.ChainId}", CurveGeometry.FromBSpline(Fit(stations, s => s.Edge, knots)), domain,
                PcurveGeometry.Polynomial(domain, Fit(stations, s => s.OnWall, knots)),
                PcurveGeometry.Polynomial(domain, Fit(stations, s => s.OnRing, knots)), true, true,
                new(Target, Target, worst, 4 * (stations.Count - 1) + 1, "cir-pseudo-arclength-sampled-hermite")));
        }
        return new("cylinder-wall", "ring-torus", branches.Count == 1 ? SurfaceIntersectionClassification.SingleCurve :
            SurfaceIntersectionClassification.MultipleCurves, branches, branches.Count == 1 ? branches[0].StableId : null,
            ["cir-ring-sampled-only", "cir-ring-pseudo-arclength"]);

        bool RegularOrEmpty(double x, double y, double halfX, double halfY, int depth)
        {
            var p = wall.Evaluate(x / radius, y);
            var ball = double.Hypot(halfX, halfY);
            if (double.Abs(tape.Evaluate(p)) > ball + tol.Linear) return true;
            // Bound the change of both normals over the patch. Their cross
            // product has the same magnitude as the intrinsic gradient.
            if (RingFrame(torus, p, out var n, out var reach, out _, out _, out _) && reach > ball &&
                n.Cross(wall.Normal(x / radius).ToVector()).Length > halfX / radius + ball / (reach - ball))
                return true;
            if (depth == 0) return false;
            halfX *= .5;
            halfY *= .5;
            for (int i = -1; i <= 1; i += 2)
                for (int j = -1; j <= 1; j += 2)
                    if (!RegularOrEmpty(x + i * halfX, y + j * halfY, halfX, halfY, depth - 1)) return false;
            return true;
        }

        bool Gradient(Vector3D q, out Vector3D gradient)
        {
            gradient = default;
            var u = q.X / radius;
            var p = wall.Evaluate(u, q.Y);
            if (!RingFrame(torus, p, out var n, out _, out _, out _, out _)) return false;
            var axis = wall.Axis.ToVector();
            gradient = new(n.Dot(axis.Cross(wall.Normal(u).ToVector())), n.Dot(axis), 0);
            return gradient.Length > 1e-6;
        }

        Station? Correct(Vector3D predictor, Vector3D direction, double limit)
        {
            var q = predictor;
            for (var i = 0; i < 10; i++)
            {
                if (!(q.Y > 0 && q.Y < height && (q - predictor).Length <= limit) ||
                    !Gradient(q, out var gradient)) return null;
                var slope = gradient.Dot(direction);
                if (!(double.Abs(slope) > .8 * gradient.Length)) return null;
                var correction = tape.Evaluate(wall.Evaluate(q.X / radius, q.Y)) / slope;
                if (double.Abs(correction) <= 1e-11)
                    return Differentiate(q.X / radius, q.Y, wall, torus, axial: false);
                q -= direction * correction;
            }
            return null;
        }

        double SpanError(Station a, Station b, double length)
        {
            var max = 0d;
            for (var i = 0; i <= 4; i++)
            {
                var t = i * .25;
                Point3D Sample(Jet x, Jet y) => x.Value + (y.Value - x.Value) * (t * t * (3 - 2 * t))
                    + (x.Derivative * (1 - t) - y.Derivative * t) * (length * t * (1 - t));
                var p = Sample(a.Edge, b.Edge);
                var w = Sample(a.OnWall, b.OnWall);
                var r = Sample(a.OnRing, b.OnRing);
                if (!(w.Y > 0 && w.Y < height) || !Gradient(new(radius * w.X, w.Y, 0), out var g))
                    return double.PositiveInfinity;
                var onWall = wall.Evaluate(w.X, w.Y);
                max = double.Max(max, (p - onWall).Length + double.Abs(tape.Evaluate(onWall)) / g.Length);
                max = double.Max(max, (p - torus.Evaluate(r.X, r.Y)).Length);
            }
            return max;
        }

        static Jet Unwrapped(Jet next, Jet prior, bool periodicV) => next with
        {
            Value = new(Unwrap(next.Value.X, prior.Value.X),
                periodicV ? Unwrap(next.Value.Y, prior.Value.Y) : next.Value.Y, 0)
        };
    }
}
