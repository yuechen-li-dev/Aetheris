using Aetheris.Kernel.Core.Math;
using XY = (double X, double Y);

namespace Aetheris.Continuum.Backends.Sdf;

public abstract record SdfProfileEdge;
public sealed record SdfProfileLine(XY Start, XY End) : SdfProfileEdge;
public sealed record SdfProfileArc(XY Center, double Radius, double StartRadians, double SweepRadians) : SdfProfileEdge;

/// <summary>Finite prism of an even-odd section. Each span is a line or a
/// circular arc within one quadrant, ordered by Y for half-open crossings.
/// Splitting arcs at extrema gives tight local bounds without flattening.</summary>
public sealed record SdfProfileExtrusionNode : SdfNode
{
    internal readonly record struct Span(XY A, XY B, XY Center, double Radius)
    {
        internal bool Right => A.X + B.X > 2 * Center.X;
    }

    internal IReadOnlyList<Span> Spans { get; }
    public override SdfBounds Bounds { get; }

    private SdfProfileExtrusionNode(List<Span> spans, double from, double to) : base(SdfNodeKind.ProfileExtrusion)
    {
        Spans = spans.AsReadOnly();
        Bounds = new(new(spans.Min(s => Math.Min(s.A.X, s.B.X)), spans.Min(s => s.A.Y), from),
            new(spans.Max(s => Math.Max(s.A.X, s.B.X)), spans.Max(s => s.B.Y), to));
    }

    /// <summary>The caller owns contour validity and nesting. Reject open joins,
    /// sub-resolution geometry and excessive shader specialization.</summary>
    public static SdfProfileExtrusionNode? TryCreate(IEnumerable<IEnumerable<SdfProfileEdge>> loops, double from, double to)
    {
        static bool Admitted(double x) => double.IsFinite(x) && Math.Abs(x) <= 1e6;
        if (!Admitted(from) || !Admitted(to) || to - from < 1e-5 || (float)from == (float)to) return null;
        var spans = new List<Span>();
        foreach (var loop in loops)
        {
            var parts = new List<Span>();
            foreach (var edge in loop)
            {
                if (edge is SdfProfileLine line) parts.Add(new(line.Start, line.End, default, 0));
                else if (edge is SdfProfileArc arc && Admitted(arc.Center.X) && Admitted(arc.Center.Y)
                    && Admitted(arc.Radius) && arc.Radius >= 1e-5 && double.IsFinite(arc.StartRadians)
                    && Math.Abs(arc.SweepRadians) is > 0 and <= (Math.Tau + 1e-12))
                    SplitArc(arc, parts);
                else return null;
                if (spans.Count + parts.Count > 32) return null;
            }
            if (parts.Count < 2) return null;
            for (var i = 0; i < parts.Count; i++)
            {
                var s = parts[i];
                // Neighbours must use the very same endpoint even on the
                // scanline through a trigonometric join (cos(pi/2) is not zero).
                var a = s.A;
                var b = parts[(i + 1) % parts.Count].A;
                if (!Admitted(a.X) || !Admitted(a.Y) || !Admitted(s.B.X) || !Admitted(s.B.Y)
                    || Math.Abs(b.X - s.B.X) > 1e-7 || Math.Abs(b.Y - s.B.Y) > 1e-7
                    || Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y)) < 1e-5
                    || (float)a.X == (float)b.X && (float)a.Y == (float)b.Y) return null;
                spans.Add(a.Y <= b.Y ? s with { B = b } : s with { A = b, B = a });
            }
        }
        return spans.Count == 0 ? null : new(spans, from, to);
    }

    private static void SplitArc(SdfProfileArc arc, List<Span> parts)
    {
        const double quadrant = Math.PI / 2;
        var start = Math.IEEERemainder(arc.StartRadians, Math.Tau);
        var end = start + arc.SweepRadians;
        var direction = Math.Sign(arc.SweepRadians);
        var cut = (Math.Floor(start * direction / quadrant) + 1) * direction * quadrant;
        XY At(double angle) => (arc.Center.X + arc.Radius * Math.Cos(angle),
            arc.Center.Y + arc.Radius * Math.Sin(angle));
        var a = At(start);
        for (; (end - cut) * direction > 1e-12; cut += direction * quadrant)
        {
            if (Math.Abs(cut - start) < 1e-12) continue;
            var b = At(cut);
            parts.Add(new(a, b, arc.Center, arc.Radius));
            a = b;
        }
        parts.Add(new(a, At(end), arc.Center, arc.Radius));
    }

    public override double Evaluate(Point3D p)
    {
        var minimum = double.PositiveInfinity;
        var inside = false;
        foreach (var s in Spans)
        {
            var (a, b, center, radius) = s;
            var x = p.X - a.X;
            var y = p.Y - a.Y;
            var dx = b.X - a.X;
            var dy = b.Y - a.Y;
            bool crosses;
            if (radius == 0)
            {
                var t = Math.Clamp((x * dx + y * dy) / (dx * dx + dy * dy), 0, 1);
                minimum = Math.Min(minimum, Square(x - t * dx) + Square(y - t * dy));
                crosses = x * dy < y * dx;
            }
            else
            {
                var u = p.X - center.X;
                var v = p.Y - center.Y;
                var radial = Math.Sqrt(u * u + v * v) - radius;
                var side = s.Right ? 1 : -1;
                var onArc = side * ((a.X - center.X) * v - (a.Y - center.Y) * u) >= 0
                    && side * ((b.X - center.X) * v - (b.Y - center.Y) * u) <= 0;
                minimum = Math.Min(minimum, onArc ? Square(radial)
                    : Math.Min(x * x + y * y, Square(x - dx) + Square(y - dy)));
                crosses = s.Right ? u < 0 || radial < 0 : u < 0 && radial > 0;
            }
            if (p.Y >= a.Y && p.Y < b.Y && crosses) inside = !inside;
        }
        var section = (inside ? -1 : 1) * Math.Sqrt(minimum);
        var cap = Math.Max(Bounds.Min.Z - p.Z, p.Z - Bounds.Max.Z);
        return Math.Sqrt(Square(Math.Max(section, 0)) + Square(Math.Max(cap, 0))) + Math.Min(Math.Max(section, cap), 0);
    }

    private static double Square(double x) => x * x;
}
