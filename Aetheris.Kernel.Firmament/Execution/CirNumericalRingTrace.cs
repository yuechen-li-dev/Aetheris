using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Surfacing;

namespace Aetheris.Kernel.Firmament.Execution;

/// <summary>
/// Diagnostic SSI for branches that are graphs over the cylinder angle. CIR supplies
/// the brackets and all root evaluations. The other surface supplies a regularity
/// check and UV coordinates. No analytic pair roots or expected branch count.
/// </summary>
internal static class CirNumericalRingTrace
{
    private readonly record struct Band(double Low, double High, bool Increasing, double MinSlope);
    private readonly record struct Jet(Point3D Value, Vector3D Derivative);
    private readonly record struct Station(Jet Edge, Jet OnWall, Jet OnRing);

    internal static SurfaceIntersectionResult Trace(RestrictedFieldDiscovery search, int maxSpans = 2048)
    {
        const string a = "cylinder-wall", b = "ring-torus";
        const double target = 1e-7;
        SurfaceIntersectionResult Deferred(string reason) =>
            new(a, b, SurfaceIntersectionClassification.Unsupported, [], null, [reason]);

        if (!search.Complete) return Deferred("cir-ring-incomplete-search");
        if (search.Field.Parameterization is not CylinderWallParameterization wall ||
            search.Field.OppositeTape is not { } tape || tape.Instructions.Count != 1 ||
            tape.Instructions[0].OpCode != SdfTapeOpCode.EvalTorus ||
            !search.Field.SourceSurface.Transform.IsRigid() || wall.Axis.Cross(wall.X).Dot(wall.Y) <= 0)
            return Deferred("cir-ring-unsupported-supports");
        var payload = tape.TorusPayloads.Single();
        if (!payload.InverseTransform.IsRigid() || !(payload.MajorRadius > payload.MinorRadius && payload.MinorRadius > 0))
            return Deferred("cir-ring-regular-torus-required");
        var frame = payload.InverseTransform.Inverse();
        var torus = new TorusSurface(frame.Apply(Point3D.Origin), Direction3D.Create(frame.Apply(new Vector3D(0, 0, 1))),
            payload.MajorRadius, payload.MinorRadius, Direction3D.Create(frame.Apply(new Vector3D(1, 0, 0))));
        var cylinder = new CylinderSurface(wall.Bottom, Direction3D.Create(wall.Axis), wall.X.Length, Direction3D.Create(wall.X));
        var axis = cylinder.Axis.ToVector();
        var height = wall.Axis.Length;
        var n = search.Divisions;
        if (search.Candidates.Count == 0)
            return new(a, b, SurfaceIntersectionClassification.NoIntersection, [], null, ["cir-ring-interval-exclusion"]);
        if (n > search.Candidates.Count) return Deferred("cir-ring-incomplete-turn");

        // Each column must contain the same number of separated, monotone
        // sign-changing bands. Their axial order then identifies the branches.
        var columns = new List<Band>[n];
        foreach (var group in search.Candidates.GroupBy(c => c.I))
        {
            var i = group.Key;
            var bands = columns[i] = [];
            var rows = group.Select(c => c.J).Order().ToArray();
            for (var k = 0; k < rows.Length; k++)
            {
                var lo = rows[k];
                while (k + 1 < rows.Length && rows[k + 1] == rows[k] + 1) k++;
                var hi = rows[k] + 1;
                if (lo == 0 || hi == n) return Deferred("cir-ring-end-cap");
                var u0 = (double)i / n;
                var u1 = (double)(i + 1) / n;
                var v0 = (double)lo / n;
                var v1 = (double)hi / n;
                var lower = tape.EvaluateInterval(wall.Bounds(new(u0, u1, v0, v0)));
                var upper = tape.EvaluateInterval(wall.Bounds(new(u0, u1, v1, v1)));
                var increasing = lower.MaxValue < 0 && upper.MinValue > 0;
                if (!increasing && !(lower.MinValue > 0 && upper.MaxValue < 0))
                    return Deferred("cir-ring-unresolved-contact");
                var center = wall.Evaluate((u0 + u1) / 2, (v0 + v1) / 2);
                var radius = double.Hypot(double.Pi * cylinder.Radius / n, (v1 - v0) * height / 2);
                var slope = MinimumSlope(torus, center, radius, axis, increasing);
                if (!(slope > 1e-10))
                    return Deferred("cir-ring-unresolved-slope");
                bands.Add(new(v0 * height, v1 * height, increasing, slope));
            }
        }
        if (columns[0] is null || columns.Any(c => c is null || c.Count != columns[0].Count))
            return Deferred("cir-ring-incomplete-turn");
        for (var i = 0; i < n; i++)
        for (var j = 0; j < columns[i].Count; j++)
        {
            var x = columns[i][j];
            var y = columns[(i + 1) % n][j];
            if (x.Increasing != y.Increasing || x.High < y.Low || y.High < x.Low)
                return Deferred("cir-ring-unmatched-band");
        }

        var branches = new List<SurfaceIntersectionBranch>();
        var domain = new ParameterInterval(0, double.Tau);
        for (var index = 0; index < columns[0].Count; index++)
        {
            var fitted = false;
            for (var spans = 64; spans <= int.Min(maxSpans, 2048); spans *= 2)
            {
                var stations = new Station[spans + 1];
                for (var k = 0; k <= spans; k++)
                {
                    var u = (double)k / spans;
                    var band = columns[k == spans ? 0 : (int)(n * u)][index];
                    var station = Solve(u * double.Tau, band, cylinder, torus, tape);
                    if (station is not { } s) return Deferred("cir-ring-root-failed");
                    if (k > 0)
                    {
                        var prev = stations[k - 1].OnRing.Value;
                        var p = s.OnRing.Value;
                        s = s with { OnRing = s.OnRing with { Value = new(Unwrap(p.X, prev.X), Unwrap(p.Y, prev.Y), 0) } };
                    }
                    stations[k] = s;
                }
                if ((stations[^1].Edge.Value - stations[0].Edge.Value).Length > target)
                    return Deferred("cir-ring-open-seam");

                var curve = Fit(stations, s => s.Edge);
                var uvA = Fit(stations, s => s.OnWall);
                var uvB = Fit(stations, s => s.OnRing);
                var max = 0d;
                var samples = 4 * spans + 1;
                for (var k = 0; k < samples; k++)
                {
                    var u = (double)k / (samples - 1);
                    var t = double.Tau * u;
                    var p = curve.Evaluate(t);
                    var h = uvA.Evaluate(t);
                    var q = uvB.Evaluate(t);
                    var band = columns[k == samples - 1 ? 0 : (int)(n * u)][index];
                    if (h.Y < band.Low || h.Y > band.High) { max = double.PositiveInfinity; break; }
                    // Near tangency, two small surface distances can still
                    // hide a large error along the wall. The bracket contains
                    // one root at t. Bound distance to it by the mean value
                    // theorem along this generator, plus spline-to-wall drift.
                    var onGenerator = cylinder.Evaluate(t, h.Y);
                    var axialError = double.Abs(tape.Evaluate(onGenerator)) / band.MinSlope;
                    max = double.Max(max, (p - onGenerator).Length + axialError);
                    max = double.Max(max, (p - cylinder.Evaluate(h.X, h.Y)).Length);
                    max = double.Max(max, (p - torus.Evaluate(q.X, q.Y)).Length);
                    if (!(max <= target)) break;
                }
                if (!(max <= target)) continue;
                branches.Add(new($"cir-ring-{index}", CurveGeometry.FromBSpline(curve), domain,
                    PcurveGeometry.Polynomial(domain, uvA), PcurveGeometry.Polynomial(domain, uvB), true, true,
                    new(target, target, max, samples, "cir-axial-bisection-sampled-hermite")));
                fitted = true;
                break;
            }
            if (!fitted) return Deferred("cir-ring-fit-budget");
        }
        return new(a, b, branches.Count == 1 ? SurfaceIntersectionClassification.SingleCurve : SurfaceIntersectionClassification.MultipleCurves,
            branches, branches.Count == 1 ? branches[0].StableId : null, ["cir-ring-sampled-only"]);
    }

    // A ball around the patch bounds normal variation. For a ring torus the
    // two nonzero Hessian eigenvalues of distance are bounded by 1/rho and
    // 1/d, where rho is distance to axis and d is distance to the center circle.
    // Both distances are 1-Lipschitz. Refuse a ball reaching either singular set.
    private static double MinimumSlope(TorusSurface torus, Point3D point, double radius, Vector3D axis, bool increasing)
    {
        var delta = point - torus.Center;
        var z = torus.Axis.ToVector();
        var h = delta.Dot(z);
        var planar = delta - z * h;
        var rho = planar.Length;
        var d = double.Hypot(rho - torus.MajorRadius, h);
        var clearance = double.Min(rho, d) - radius;
        if (!(clearance > 0)) return 0;
        var normal = (planar * ((rho - torus.MajorRadius) / rho) + z * h) / d;
        return (increasing ? 1 : -1) * normal.Dot(axis) - radius / clearance;
    }

    private static Station? Solve(double t, Band band, CylinderSurface wall, TorusSurface torus, SdfTape tape)
    {
        var (lo, hi) = (band.Low, band.High);
        for (var k = 0; k < 60 && hi - lo > 1e-11; k++)
        {
            var mid = (lo + hi) / 2;
            var value = tape.Evaluate(wall.Evaluate(t, mid));
            if (!double.IsFinite(value)) return null;
            if ((value > 0) == band.Increasing) hi = mid;
            else lo = mid;
        }
        var v = (lo + hi) / 2;
        var p = wall.Evaluate(t, v);
        if (!(double.Abs(tape.Evaluate(p)) <= 1e-9)) return null;

        // Implicit derivative along a regular level set, then resolve the
        // tangent in each support's own metric. UV seams are unwrapped later.
        var z = torus.Axis.ToVector();
        var offset = p - torus.Center;
        var h = offset.Dot(z);
        var planar = offset - z * h;
        var (u, w) = torus.ProjectNonAxial(planar, h);
        var normal = torus.Normal(u, w).ToVector();
        var axis = wall.Axis.ToVector();
        var around = axis.Cross(wall.Normal(t).ToVector()) * wall.Radius;
        var slope = normal.Dot(axis);
        if (!(double.Abs(slope) > 1e-10)) return null;
        var dv = -normal.Dot(around) / slope;
        var tangent = around + axis * dv;
        var azimuth = z.Cross(planar) / planar.Length;
        var du = tangent.Dot(azimuth) / planar.Length;
        var dw = tangent.Dot(normal.Cross(azimuth)) / torus.MinorRadius;
        return new(new(p, tangent), new(new(t, v, 0), new(1, dv, 0)), new(new(u, w, 0), new(du, dw, 0)));
    }

    private static double Unwrap(double angle, double previous) =>
        previous + System.Math.IEEERemainder(angle - previous, double.Tau);

    private static BSpline3Curve Fit(Station[] stations, Func<Station, Jet> select)
    {
        var spans = stations.Length - 1;
        var h = double.Tau / spans;
        var points = new List<Point3D>(3 * spans + 1) { select(stations[0]).Value };
        for (var i = 0; i < spans; i++)
        {
            var a = select(stations[i]);
            var b = select(stations[i + 1]);
            points.Add(a.Value + a.Derivative * (h / 3));
            points.Add(b.Value - b.Derivative * (h / 3));
            points.Add(b.Value);
        }
        return new(3, points, Enumerable.Range(0, spans + 1).Select(i => i == 0 || i == spans ? 4 : 3).ToArray(),
            Enumerable.Range(0, spans + 1).Select(i => i * h).ToArray(), "UNSPECIFIED", false, false, "UNSPECIFIED");
    }
}
