using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry.Intersections;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Decompile;

/// <summary>How much of one landmark a rebuilt part has: the share of the source's own area that the rebuild covers.</summary>
public sealed record LandmarkScore(string Landmark, double Area, double Covered, IReadOnlyList<(FaceId Face, double Covered, double? Off, Point3D At)> Faces)
{
    public double Share => Area <= 0 ? 1 : Covered / Area;
}

/// <summary>
/// Compares a rebuilt part with its source, one landmark at a time. A piece of a source face counts as covered when the rebuild has
/// a face there that faces the same way and whose exact surface passes within the tolerance. The reverse is measured too, since
/// material that the source does not have covers nothing of it and would otherwise go unseen.
/// </summary>
public static class LandmarkCheck
{
    public sealed record Report(IReadOnlyList<LandmarkScore> Landmarks, double SourceCovered, double RebuildCovered, IReadOnlyList<(Point3D At, double Area)> Extra, double Tolerance);

    public static Report? Run(PartLandmarks source, BrepBody rebuild, double tolerance = .02)
    {
        if (BrepFeatureSurvey.Read(rebuild) is not { } survey) return null;
        var ours = new Skin(source.Survey, source.Surface); 
        var theirs = new Skin(survey, f => rebuild.TryGetFaceSurfaceGeometry(f, out var s) ? s! : throw new InvalidOperationException());
        var scores = ours.Pieces.GroupBy(p => Name(source.Explained.GetValueOrDefault(p.Face, "not explained"))).Select(g =>
        {
            var faces = g.GroupBy(p => p.Face).Select(f =>
            {
                double area = 0, covered = 0; double? off = null; var worst = f.First().At;
                foreach (var piece in f)
                {
                    area += piece.Area;
                    var gap = theirs.Gap(piece, tolerance);
                    if (gap <= tolerance) covered += piece.Area; else if (off is null || gap > off) (off, worst) = (gap, piece.At);
                }
                return (f.Key, covered / area, double.IsFinite(off ?? 0) ? off : null, worst, area, covered);
            }).ToArray();
            return new LandmarkScore(g.Key, faces.Sum(f => f.area), faces.Sum(f => f.covered), faces.Select(f => (f.Key, f.Item2, f.Item3, f.worst)).ToArray());
        }).OrderByDescending(s => s.Area - s.Covered).ToArray();
        var extra = theirs.Pieces.Where(p => ours.Gap(p, tolerance) > tolerance).ToArray();
        return new(scores, scores.Sum(s => s.Covered) / scores.Sum(s => s.Area), 1 - extra.Sum(p => p.Area) / theirs.Pieces.Sum(p => p.Area),
            extra.GroupBy(p => p.Face).Select(g => (g.MaxBy(p => p.Area).At, g.Sum(p => p.Area))).OrderByDescending(x => x.Item2).ToArray(), tolerance);
    }

    public static string Write(Report report)
    {
        var text = new StringBuilder();
        text.Append(FormattableString.Invariant($"{report.SourceCovered:P1} of the source is matched within {report.Tolerance} mm. {1 - report.RebuildCovered:P1} of the rebuild is not in the source.\nOpen, largest first:\n"));
        foreach (var s in report.Landmarks.Where(s => s.Share < .999))
        {
            var worst = s.Faces.Where(f => f.Covered < .999).OrderByDescending(f => f.Off ?? double.MaxValue).First();
            text.Append(FormattableString.Invariant($"  {s.Share,6:P0}  {s.Landmark} ({s.Faces.Count(f => f.Covered < .999)} of {s.Faces.Count} faces open), for example at ({worst.At.X:0.#}, {worst.At.Y:0.#}, {worst.At.Z:0.#}): {(worst.Off is { } off ? FormattableString.Invariant($"{off:0.###} mm off") : "nothing there")}\n"));
        }
        var done = report.Landmarks.Where(s => s.Share >= .999).Select(s => s.Landmark).ToArray();
        if (done.Length > 0) text.Append($"  done: {string.Join(", ", done)}\n");
        foreach (var (at, area) in report.Extra.Take(6)) text.Append(FormattableString.Invariant($"  extra: {area:0} mm2 at ({at.X:0.#}, {at.Y:0.#}, {at.Z:0.#})\n"));
        return text.ToString();
    }

    private static string Name(string explained) => explained.EndsWith(" step", StringComparison.Ordinal) ? explained[..^5] : explained;

    private readonly record struct Piece(FaceId Face, Point3D At, Vector3D Normal, double Area);

    private sealed class Skin
    {
        private const double Near = .6;
        private readonly Dictionary<(int, int, int), List<int>> cells = [];
        private readonly List<(Point3D A, Point3D B, Point3D C, FaceId Face, Vector3D Normal)> triangles = [];
        private readonly Dictionary<FaceId, SurfaceField> fields;
        private readonly double cell;
        public List<Piece> Pieces { get; } = [];

        public Skin(BrepFeatureSurvey survey, Func<FaceId, Core.Geometry.SurfaceGeometry> surface)
        {
            cell = double.Max(5, survey.Size.Length / 60);
            fields = survey.Patches.Select(p => p.FaceId).Distinct().ToDictionary(f => f, f => new SurfaceField(surface(f)));
            foreach (var patch in survey.Patches)
                for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
                {
                    var (a, b, c) = (patch.Positions[patch.TriangleIndices[i]], patch.Positions[patch.TriangleIndices[i + 1]], patch.Positions[patch.TriangleIndices[i + 2]]);
                    var cross = (b - a).Cross(c - a) * survey.Orientation; var area = cross.Length / 2;
                    if (area < 1e-9) continue;
                    var normal = cross * (1 / cross.Length);
                    var index = triangles.Count; triangles.Add((a, b, c, patch.FaceId, normal));
                    foreach (var key in Cells(a, b, c)) { if (!cells.TryGetValue(key, out var list)) cells[key] = list = []; list.Add(index); }
                    Split(a, b, c, area, normal, patch.FaceId, 0);
                }
        }

        // Long triangles are measured in pieces, so that a wall half covered scores a half.
        private void Split(Point3D a, Point3D b, Point3D c, double area, Vector3D normal, FaceId face, int depth)
        {
            var (x, y, z) = ((b - a).Length, (c - b).Length, (a - c).Length); var longest = double.Max(x, double.Max(y, z));
            if (longest > 2 * cell && depth < 9)
            {
                var (p, q, r) = longest == x ? (a, b, c) : longest == y ? (b, c, a) : (c, a, b); var m = p + (q - p) * .5;
                Split(p, m, r, area / 2, normal, face, depth + 1); Split(m, q, r, area / 2, normal, face, depth + 1);
                return;
            }
            var at = a + ((b - a) + (c - a)) * (1 / 3d);
            if (fields[face].TryAt(at, out var off, out var n) && double.Abs(off) < Near) { at -= n * off; if (n.Dot(normal) < 0) n = -n; normal = n; }
            Pieces.Add(new(face, at, normal, area));
        }

        private IEnumerable<(int, int, int)> Cells(Point3D a, Point3D b, Point3D c)
        {
            int Of(double v) => (int)double.Floor(v / cell);
            var (x0, x1) = (Of(double.Min(a.X, double.Min(b.X, c.X)) - Near), Of(double.Max(a.X, double.Max(b.X, c.X)) + Near));
            var (y0, y1) = (Of(double.Min(a.Y, double.Min(b.Y, c.Y)) - Near), Of(double.Max(a.Y, double.Max(b.Y, c.Y)) + Near));
            var (z0, z1) = (Of(double.Min(a.Z, double.Min(b.Z, c.Z)) - Near), Of(double.Max(a.Z, double.Max(b.Z, c.Z)) + Near));
            for (var x = x0; x <= x1; x++) for (var y = y0; y <= y1; y++) for (var z = z0; z <= z1; z++) yield return (x, y, z);
        }

        /// <summary>How far this skin's exact surface is from a piece that faces the same way, or infinity where nothing is near.</summary>
        public double Gap(Piece piece, double tolerance)
        {
            var best = double.PositiveInfinity;
            if (!cells.TryGetValue(((int)double.Floor(piece.At.X / cell), (int)double.Floor(piece.At.Y / cell), (int)double.Floor(piece.At.Z / cell)), out var near)) return best;
            foreach (var i in near)
            {
                var t = triangles[i];
                if (t.Normal.Dot(piece.Normal) < .9 || Distance(piece.At, t.A, t.B, t.C) > Near) continue;
                best = double.Min(best, fields[t.Face].DistanceAt(piece.At));
                if (best <= tolerance) return best;
            }
            return best;
        }

        private static double Distance(Point3D p, Point3D a, Point3D b, Point3D c)
        {
            var (ab, ac, ap) = (b - a, c - a, p - a);
            var (d1, d2) = (ab.Dot(ap), ac.Dot(ap)); if (d1 <= 0 && d2 <= 0) return ap.Length;
            var bp = p - b; var (d3, d4) = (ab.Dot(bp), ac.Dot(bp)); if (d3 >= 0 && d4 <= d3) return bp.Length;
            var vc = d1 * d4 - d3 * d2; if (vc <= 0 && d1 >= 0 && d3 <= 0) return (p - (a + ab * (d1 / (d1 - d3)))).Length;
            var cp = p - c; var (d5, d6) = (ab.Dot(cp), ac.Dot(cp)); if (d6 >= 0 && d5 <= d6) return cp.Length;
            var vb = d5 * d2 - d1 * d6; if (vb <= 0 && d2 >= 0 && d6 <= 0) return (p - (a + ac * (d2 / (d2 - d6)))).Length;
            var va = d3 * d6 - d5 * d4; if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return (p - (b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6))))).Length;
            var n = ab.Cross(ac); return double.Abs(ap.Dot(n)) / n.Length;
        }
    }
}
