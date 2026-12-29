using System.Text.Json;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;
using Aetheris.Surfacing;

// Reads lock outlines, lofts each lock as a smooth Aetheris SectionChain, and samples the resulting B-spline faces.
int Around = args.Length > 2 ? int.Parse(args[2]) : 6, Along = args.Length > 3 ? int.Parse(args[3]) : 5; // per span, per transition
string[] names = ["Tip", "Left", "Scalp", "Right"];
var locks = JsonSerializer.Deserialize<LockIn[]>(File.ReadAllText(args[0]), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
using var w = new BinaryWriter(File.Create(args[1]));
int ok = 0, retried = 0; double worst = 0, worstAngle = 0; var why = new Dictionary<string, int>(); var clock = System.Diagnostics.Stopwatch.StartNew(); var good = new List<int>();
var sections0 = locks[0].Sections.Length; var data = new List<float[]>();
for (var n = 0; n < locks.Length; n++)
{
    var L = locks[n];
    var squeeze = 1.0;
again:
    var secs = L.Sections.Select((s, k) => new Section($"S{k}",
        SectionFrame.Create(P(s.O), V(s.X), V(s.Y)),
        new SectionProfile($"{L.Id}.S{k}", s.Spans.Select((c, m) => new SectionProfileSpan(names[m],
            new SectionProfileCurve.PolynomialBSpline(3, c.Select(q => new SectionPoint2D(q[0] * squeeze, q[1] * squeeze)).ToArray(), [4, 1, 1, 1, 4], [0, .25, .5, .75, 1]))).ToArray(), names[0]))).ToArray();
    var match = names.Select(x => new SectionSpanCorrespondence(x, x)).ToArray();
    var chain = new SectionChain(L.Id, secs, Enumerable.Range(0, secs.Length - 1).Select(k => new AdjacentSectionCorrespondence($"S{k}", $"S{k + 1}", match)).ToArray(),
        SectionTransitionPolicy.SmoothPolynomial, SectionTermination.Cap, SectionTermination.Cap, SectionChainContinuity.G1);
    var r = SectionChainMaterializer.Materialize(chain);
    if (!r.IsSuccess && squeeze > 0.4) { squeeze *= 0.8; retried++; goto again; } // a lock that would fold is made narrower
    if (!r.IsSuccess) { var m = r.Diagnostics[0].ToString(); m = m[..Math.Min(m.Length, 150)]; why[m] = why.GetValueOrDefault(m) + 1; continue; }
    worst = Math.Max(worst, r.ContinuityEvidence!.MaximumPositionError); worstAngle = Math.Max(worstAngle, r.ContinuityEvidence.MaximumNormalAngleDegrees);
    var faces = r.Body!.Geometry.Surfaces.Select(x => x.Value).Where(x => x.BSplineSurfaceWithKnots is not null).Select(x => x.BSplineSurfaceWithKnots!).ToArray();
    int T = (secs.Length - 1) * Along + 1, A = 4 * Around; var grid = new float[T * A * 3];
    for (var k = 0; k < secs.Length - 1; k++) for (var m = 0; m < 4; m++)
    {
        var from = secs[k].Frame.Transform(First(secs[k], m)); var to = secs[k + 1].Frame.Transform(First(secs[k + 1], m)); var next = secs[k].Frame.Transform(First(secs[k], (m + 1) % 4));
        // find the face that starts at this corner, whichever way round it is parameterised
        (double e, BSplineSurfaceWithKnots s, int kind) best = (1e9, faces[0], 0);
        foreach (var s in faces) for (var kind = 0; kind < 8; kind++)
        { var e = D(At(s, kind, 0, 0), from) + D(At(s, kind, 0, 1), to) + D(At(s, kind, 1, 0), next); if (e < best.e) best = (e, s, kind); }
        if (best.e > 1e-3) throw new Exception($"{L.Id}: no face for S{k} {names[m]} ({best.e})");
        for (var i = 0; i <= Along; i++) for (var j = 0; j < Around; j++)
        { var q = At(best.s, best.kind, j / (double)Around, i / (double)Along); var at = ((k * Along + i) * A + m * Around + j) * 3; grid[at] = (float)(q.X / 10); grid[at + 1] = (float)(q.Y / 10); grid[at + 2] = (float)(q.Z / 10); }
    }
    ok++; good.Add(n); data.Add(grid);
}
w.Write(ok); w.Write((sections0 - 1) * Along + 1); w.Write(4 * Around); foreach (var g in good) w.Write(g); foreach (var g in data) foreach (var x in g) w.Write(x);
Console.WriteLine($"{ok}/{locks.Length} locks lofted in {clock.ElapsedMilliseconds} ms; worst join gap {worst:E1} mm, worst crease {worstAngle:E1} deg; narrowing retries {retried}");
foreach (var (m, c) in why.OrderByDescending(x => x.Value).Take(8)) Console.WriteLine($"  {c} x {m}");

static Point3D P(double[] a) => new(a[0], a[1], a[2]);
static Vector3D V(double[] a) => new(a[0], a[1], a[2]);
static SectionPoint2D First(Section s, int m) => ((SectionProfileCurve.PolynomialBSpline)s.Profile.Spans[m].Curve).ControlPoints[0];
static double D(Point3D a, Point3D b) => (a - b).Length;
static Point3D At(BSplineSurfaceWithKnots s, int kind, double a, double t)
{
    if ((kind & 1) != 0) a = 1 - a; if ((kind & 2) != 0) t = 1 - t; if ((kind & 4) != 0) (a, t) = (t, a);
    return s.Evaluate(s.DomainStartU + (s.DomainEndU - s.DomainStartU) * a, s.DomainStartV + (s.DomainEndV - s.DomainStartV) * t);
}
record LockIn(string Id, SectionIn[] Sections);
record SectionIn(double[] O, double[] X, double[] Y, double[][][] Spans);
