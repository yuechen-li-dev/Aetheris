using Aetheris.Kernel.Core.Judgment;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Surfacing;

public sealed record PolygonLoftStrip(string Source, double SourceFrom, double SourceTo,
    string Target, double TargetFrom, double TargetTo);
public sealed record PolygonLoftMatch(bool SourceReversed, bool TargetReversed, bool UnitBoxFallback, int CandidateCount,
    double Cost, IReadOnlyList<PolygonLoftStrip> Strips);

/// <summary>Find an ordered common refinement. A split stays on its original straight span.
/// No zero-length edge or duplicate vertex is introduced to pad the shorter loop.</summary>
internal static class PolygonLoftPlanner
{
    private const double Epsilon = 1e-8;
    private readonly record struct Pair(double A, double B);
    private sealed record Path(Pair At, double Cost, Path? Next);
    private sealed record Candidate(Section A, Section B, PolygonLoftStrip[] Strips, double Cost, SurfacingDiagnostic? Refusal);

    internal static (SectionChain Chain, PolygonLoftMatch Match)? Match(SectionChain chain, List<SurfacingDiagnostic> errors)
    {
        if (chain.Sections.Count != 2 || chain.TransitionPolicy != SectionTransitionPolicy.Ruled ||
            chain.Sections.Any(s => s.Profile.Spans.Count is < 3 or > 64 || !Polygon(s)))
        {
            errors.Add(new("section-chain-correspondence-topology-mismatch",
                "Automatic matching requires two closed ruled polygons with 3–64 straight spans each. Split curved spans explicitly."));
            return null;
        }
        var first = chain.Sections[0];
        var second = chain.Sections[1];
        var normal = first.Frame.Normal.ToVector();
        var rise = (second.Frame.Origin - first.Frame.Origin).Dot(normal);
        if (!Parallel(first, second) || Math.Abs(rise) <= Epsilon)
        {
            errors.Add(new("section-chain-section-spacing-invalid", "Place the two polygons on distinct parallel planes."));
            return null;
        }
        if (rise < 0) normal = -normal;
        var x = first.Frame.XAxis.ToVector();
        var y = normal.Cross(x);
        var a = new Ring(first, x, y, normal);
        var b = new Ring(second, x, y, normal);
        var pins = new List<(int A, int B)>();
        void Pin(string left, string right)
        {
            var i = a.Vertex(left); var j = b.Vertex(right);
            if (i < 0 || j < 0 || pins.Any(p => (p.A == i) != (p.B == j)))
                errors.Add(new("section-chain-correspondence-anchor-invalid", $"Missing or conflicting anchor {left} -> {right}. Check the span names and seams."));
            else pins.Add((i, j));
        }
        static bool Pinned(Section s) => s.Profile.ExplicitSeam || s.Profile.SeamSpanId != s.Profile.Spans[0].SpanId;
        if (Pinned(first) || Pinned(second))
            Pin(first.Profile.SeamSpanId, second.Profile.SeamSpanId);
        foreach (var map in chain.Correspondence)
        {
            if (map.SourceSectionId != first.SectionId || map.TargetSectionId != second.SectionId || map.Spans.Count == 0)
                errors.Add(new("section-chain-correspondence-anchor-invalid", $"Specify anchors from {first.SectionId} to {second.SectionId}."));
            foreach (var pair in map.Spans) Pin(pair.SourceSpanId, pair.TargetSpanId);
        }
        if (errors.Count != 0) return null;

        var options = new List<Candidate>();
        // A very different aspect ratio can put all nearest projections outside
        // their spans. Try matching in unit boxes only when similarity matching
        // cannot supply a single path. Neither normalization changes the solid.
        var paths = Paths(a, b, pins).ToList();
        var unitBox = paths.Count == 0;
        if (unitBox)
            paths = Paths(new(first, x, y, normal, true), new(second, x, y, normal, true), pins).ToList();
        foreach (var path in paths)
        {
            var left = new List<SectionProfileSpan>(); var right = new List<SectionProfileSpan>();
            var strips = new List<PolygonLoftStrip>();
            for (var node = path; node.Next is { } next; node = next)
            {
                var u = a.Slice(node.At.A, next.At.A, left);
                var v = b.Slice(node.At.B, next.At.B, right);
                strips.Add(new(u.Id, u.From, u.To, v.Id, v.From, v.To));
            }
            var source = a.Section(left);
            var target = b.Section(right);
            options.Add(new(source, target, strips.ToArray(), path.Cost, CheckStrip(source, target)));
        }
        var judgment = new JudgmentEngine<SectionChain>().Evaluate(chain, options.Select((candidate, i) =>
            new JudgmentCandidate<SectionChain>($"path-{i}", _ => candidate.Refusal is null,
                _ => 1 / (1 + candidate.Cost), _ => candidate.Refusal?.Message ?? "ineligible", i)).ToArray());
        if (!judgment.IsSuccess)
        {
            errors.Add(options.FirstOrDefault()?.Refusal ?? new("section-chain-transition-foldover",
                $"{first.SectionId}->{second.SectionId}: no ordered pairing below 90 degrees of edge twist. Check seam and Correspond anchors or insert an intermediate profile."));
            return null;
        }
        var best = options[judgment.Selection!.Value.Candidate.TieBreakerPriority];
        var tie = options.FirstOrDefault(c => c != best && c.Refusal is null && Math.Abs(c.Cost - best.Cost) <= 1e-10);
        if (tie is not null)
        {
            var at = best.Strips.Zip(tie.Strips).First(p => p.First != p.Second);
            errors.Add(new("section-chain-correspondence-ambiguous",
                $"Equally ranked strips {Describe(at.First)} and {Describe(at.Second)}. Set Seam on each section or add a Correspond anchor."));
            return null;
        }
        var pairs = best.A.Profile.Spans.Zip(best.B.Profile.Spans, (u, v) => new SectionSpanCorrespondence(u.SpanId, v.SpanId)).ToArray();
        var refined = chain with { Sections = [best.A, best.B], MatchPolygons = false,
            Correspondence = [new(first.SectionId, second.SectionId, pairs, "PolygonRefinement")] };
        return (refined, new(a.Reverse, b.Reverse, unitBox, options.Count, best.Cost, best.Strips));

        static string Describe(PolygonLoftStrip s) => $"{s.Source}[{s.SourceFrom:G5},{s.SourceTo:G5}] -> {s.Target}[{s.TargetFrom:G5},{s.TargetTo:G5}]";
    }

    // A path starts at source vertex zero. Its partner may be inside an edge.
    // Enumerating that cut on the other ring is sufficient for all cyclic origins.
    // Every move consumes at least one original vertex, and can skip none.
    private static IEnumerable<Path> Paths(Ring a, Ring b, List<(int A, int B)> pins)
    {
        for (var edge = 0; edge < b.Count; edge++)
        foreach (double start in new[] { (double)edge, b.Project(a.At(0), edge) })
        {
            if (!double.IsFinite(start)) continue;
            var end = new Pair(a.Count, start + b.Count);
            var cache = new Dictionary<Pair, Path[]>();
            foreach (var path in Visit(new(0, start))) yield return path;

            Path[] Visit(Pair p)
            {
                if (p == end) return [new(p, 0, null)];
                if (p.A >= end.A || p.B >= end.B) return [];
                if (cache.TryGetValue(p, out var known)) return known;
                if (pins.Any(pin => (p.A == pin.A) != (p.B % b.Count == pin.B))) return [];
                var i = (int)p.A; var j = (int)p.B;
                var u = a.At(p.A); var v = b.At(p.B);
                var paths = new List<Path>();
                Try(new(i + 1, j + 1));
                Try(new(i + 1, b.Project(a.At(i + 1), j)));
                Try(new(a.Project(b.At(j + 1), i), j + 1));
                // Keep a runner-up to detect ties even within the same cyclic cut.
                return cache[p] = paths.OrderBy(path => path.Cost).Take(2).ToArray();

                void Try(Pair q)
                {
                    // The same projected cut is computed once as (edge + t) + count
                    // and once as (edge + count) + t. Do not lose a whole cyclic path
                    // because the two evaluations differ by one rounding unit.
                    if (q.A == end.A && Math.Abs(q.B - end.B) < 1e-12) q = end;
                    if (!(q.A > p.A && q.B > p.B && q.B <= end.B)) return;
                    var da = a.At(q.A) - u; var db = b.At(q.B) - v;
                    var length = da.Length * db.Length;
                    if (length <= 0 || da.Dot(db) <= 1e-10 * length) return;
                    // Normalized edge-vector mismatch includes stretch as well as rotation:
                    // (|a|-|b|)^2 + 2 |a| |b| (1 - cos(angle)).
                    var cost = (u - v).LengthSquared + (da - db).LengthSquared;
                    foreach (var tail in Visit(q)) paths.Add(new(p, cost + tail.Cost, tail));
                }
            }
        }
    }

    private sealed class Ring
    {
        private readonly Section original;
        private readonly SectionFrame frame;
        private readonly Vector3D[] points;
        private readonly bool flip;
        public readonly bool Reverse;
        public int Count => points.Length;

        public Ring(Section section, Vector3D x, Vector3D y, Vector3D normal, bool unitBox = false)
        {
            original = section;
            flip = section.Frame.Normal.ToVector().Dot(normal) < 0;
            frame = !flip ? section.Frame : section.Frame with
            {
                Normal = Direction3D.Create(normal), YAxis = Direction3D.Create(-section.Frame.YAxis.ToVector())
            };
            var raw = Vertices(section);
            var area = raw.Select((p, i) => (p - raw[0]).Cross(raw[(i + 1) % raw.Length] - raw[0]).Dot(normal)).Sum();
            Reverse = area < 0;
            var xy = raw.Select(p => new Vector3D((p - raw[0]).Dot(x), (p - raw[0]).Dot(y), 0)).ToArray();
            var lo = new Vector3D(xy.Min(v => v.X), xy.Min(v => v.Y), 0);
            var hi = new Vector3D(xy.Max(v => v.X), xy.Max(v => v.Y), 0);
            var size = hi - lo;
            var center = (hi + lo) * .5;
            points = xy.Select(v => unitBox && Math.Min(size.X, size.Y) > Epsilon
                ? new Vector3D((v.X - center.X) / size.X, (v.Y - center.Y) / size.Y, 0)
                : (v - center) / size.Length).ToArray();
        }

        public int Vertex(string id)
        {
            var i = original.Profile.Spans.ToList().FindIndex(s => s.SpanId == id);
            return i < 0 ? -1 : Reverse ? (Count - i) % Count : i;
        }

        private Vector3D Point(int i) => points[Reverse ? (Count - i % Count) % Count : i % Count];
        public Vector3D At(double t) => Point((int)t) + (Point((int)t + 1) - Point((int)t)) * (t - (int)t);
        public double Project(Vector3D p, int edge)
        {
            var direction = Point(edge + 1) - Point(edge);
            var t = (p - Point(edge)).Dot(direction) / direction.LengthSquared;
            return t is > Epsilon and < 1 - Epsilon ? edge + t : double.NaN;
        }

        public (string Id, double From, double To) Slice(double from, double to, List<SectionProfileSpan> output)
        {
            var index = (int)from;
            var span = original.Profile.Spans[Reverse ? Count - 1 - index % Count : index % Count];
            var line = (SectionProfileCurve.Line)span.Curve;
            var u = Reverse ? 1 - (from - index) : from - index;
            var v = Reverse ? 1 - (to - index) : to - index;
            SectionPoint2D At(double t) => new(line.Start.X + t * (line.End.X - line.Start.X),
                (flip ? -1 : 1) * (line.Start.Y + t * (line.End.Y - line.Start.Y)));
            var id = Math.Abs(v - u) == 1 ? span.SpanId : $"{span.SpanId}#{output.Count}";
            output.Add(new(id, new SectionProfileCurve.Line(At(u), At(v))));
            return (span.SpanId, u, v);
        }

        public Section Section(List<SectionProfileSpan> spans) =>
            original with { Frame = frame, Profile = new(original.Profile.StableId, spans, spans[0].SpanId) };
    }

    private static bool Polygon(Section s) => s.Profile.Spans.All(p => p.Curve is SectionProfileCurve.Line);
    private static Point3D[] Vertices(Section s) => s.Profile.Spans
        .Select(p => s.Frame.Transform(((SectionProfileCurve.Line)p.Curve).Start)).ToArray();
    private static bool Parallel(Section a, Section b) =>
        a.Frame.Normal.ToVector().Cross(b.Frame.Normal.ToVector()).Length <= 1e-12;

    // On parallel planes every generator reaches the same height at parameter t.
    // A collapsed edge, backtracking adjacent edges or a nonlocal intersection
    // must therefore appear in one of the moving planar sections.
    internal static SurfacingDiagnostic? CheckStrip(Section a, Section b)
    {
        if (!Polygon(a) || !Polygon(b) || !Parallel(a, b)) return null;
        var source = Vertices(a); var target = Vertices(b);
        var n = source.Length;
        var normal = a.Frame.Normal.ToVector();
        string Span(int i) => $"{a.SectionId}->{b.SectionId}/{a.Profile.Spans[i].SpanId}->{b.Profile.Spans[i].SpanId}";
        Motion Edge(int i, int j) => new(source[j % n] - source[i % n], target[j % n] - target[i % n]);
        for (int i = 0; i < n; i++)
        {
            var e = Edge(i, i + 1);
            if (e.Start.Dot(e.End) <= 1e-10 * e.Start.Length * e.End.Length)
                return new("section-chain-transition-foldover",
                    $"{Span(i)}: paired edges turn 90 degrees or more. Align the seam or add an intermediate section.");
        }

        for (int i = 0; i < n; i++)
        for (int j = i + 1; j < n; j++)
        {
            var first = Edge(i, i + 1);
            var second = Edge(j, j + 1);
            var adjacent = j == i + 1 || i == 0 && j == n - 1;
            var offset = Edge(i, j);
            var budget = 512;
            if (!Separate(first, second, offset, 0, 1, out var witness))
                return new("section-chain-transition-foldover",
                    $"{Span(i)} and {Span(j)}: crossing, backtrack or unresolved separation near t={witness:G9}. Move the vertices or change the correspondence.");

            bool Separate(Motion u, Motion v, Motion d, double low, double high, out double t)
            {
                t = (low + high) / 2;
                if (adjacent)
                {
                    if (Side(u, v) != 0 || Positive(u, v)) return true;
                }
                else
                {
                    if (SameSide(u, d, d + v) || SameSide(v, d, d - u)) return true;
                    // Collinear segments can also separate along a fixed axis.
                    if (Disjoint(d, d + v, d - u, d + v - u)) return true;
                }
                if (--budget <= 0 || high - low < 1e-10) return false;
                var mid = t;
                return Separate(u.Left, v.Left, d.Left, low, mid, out t) &&
                       Separate(u.Right, v.Right, d.Right, mid, high, out t);
            }
        }
        return null;

        bool SameSide(Motion edge, Motion p, Motion q) => Side(edge, p) * Side(edge, q) > 0;

        // The three Bernstein controls bound the quadratic signed area throughout this interval.
        int Side(Motion p, Motion q)
        {
            double Cross(Vector3D u, Vector3D v) => u.Cross(v).Dot(normal);
            var left = Cross(p.Start, q.Start);
            var middle = (Cross(p.Start, q.End) + Cross(p.End, q.Start)) * .5;
            var right = Cross(p.End, q.End);
            var tol = Epsilon * Math.Max(p.Start.Length, p.End.Length);
            if (left > tol && middle > tol && right > tol) return 1;
            return left < -tol && middle < -tol && right < -tol ? -1 : 0;
        }
        static bool Positive(Motion p, Motion q) => p.Start.Dot(q.Start) > 0 && p.End.Dot(q.End) > 0 &&
            p.Start.Dot(q.End) + p.End.Dot(q.Start) > 0;
        static bool Disjoint(Motion a, Motion b, Motion c, Motion d)
        {
            var axis = a.Start;
            var tol = Epsilon * axis.Length;
            bool Ahead(Motion p) => axis.Dot(p.Start) > tol && axis.Dot(p.End) > tol;
            return Ahead(a) && Ahead(b) && Ahead(c) && Ahead(d);
        }
    }

    private readonly record struct Motion(Vector3D Start, Vector3D End)
    {
        public Motion Left => new(Start, (Start + End) * .5);
        public Motion Right => new((Start + End) * .5, End);
        public static Motion operator +(Motion a, Motion b) => new(a.Start + b.Start, a.End + b.End);
        public static Motion operator -(Motion a, Motion b) => new(a.Start - b.Start, a.End - b.End);
    }
}
