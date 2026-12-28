using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// The round where two volumes of a region meet, as one more volume: what a ball cannot reach that touches both. It is added where
/// the volumes are joined and taken away where one is cut from the other. Its wall is a cylinder, a torus or a sphere, so only
/// junctions are taken where that is exact. All others are refused by name.
/// </summary>
internal static class RegionRounds
{
    internal sealed class Refused(string code, string message) : Exception(message) { public string Code { get; } = code; }

    /// <param name="Tube">The surface of the ball on its way.</param>
    /// <param name="First">How far the ball touches the second side from the first, and the other way round.</param>
    private sealed record Blend(Carrier Tube, double First, double Second);

    internal static RegionNode Apply(RegionNode region, IReadOnlySet<RegionNode.Guide> a, IReadOnlySet<RegionNode.Guide> b, double radius, string name)
    {
        var done = false; var result = Visit(region);
        return done ? result : throw new Refused("junction-round-apart", "The two volumes are not both in this region.");

        RegionNode Visit(RegionNode node)
        {
            if (done || !Holds(node, a) || !Holds(node, b)) return node;
            switch (node)
            {
                case RegionNode.Any any:
                    if (any.Of.Any(n => Holds(n, a) && Holds(n, b))) return new RegionNode.Any(any.Of.Select(Visit).ToArray());
                    done = true; return new RegionNode.Any([.. any.Of, Between(node, 1, 1)]);
                case RegionNode.All all:
                    if (all.Of.Any(n => Holds(n, a) && Holds(n, b))) return new RegionNode.All(all.Of.Select(Visit).ToArray());
                    done = true; return new RegionNode.Except(node, [Between(node, -1, -1)]);
                case RegionNode.Except e:
                    if (Holds(e.From, a) && Holds(e.From, b)) return new RegionNode.Except(Visit(e.From), e.Without);
                    var cut = e.Without.ToList(); if (cut.FindIndex(n => Holds(n, a) && Holds(n, b)) is var both and >= 0) { cut[both] = Visit(cut[both]); return new RegionNode.Except(e.From, cut); }
                    if (!Holds(e.From, a) && !Holds(e.From, b)) { done = true; return new RegionNode.Except(e.From, [.. e.Without, Between(new RegionNode.Any(e.Without), 1, 1)]); }
                    done = true; var solid = Holds(e.From, a); return new RegionNode.Except(node, [Between(node, solid ? -1 : 1, solid ? 1 : -1)]);
                default: throw new Refused("junction-round-same", "Name two different volumes.");
            }
        }

        // 1: the round lies outside the volume. -1: inside it.
        RegionNode Between(RegionNode node, int sa, int sb)
        {
            var parts = new List<RegionNode>(); var meets = RegionEvaluator.Junctions(node).Where(m => m.Inner == (sa > 0 && sb > 0)).ToArray(); var any = false;
            foreach (var one in Leaves(node).Where(a.Contains)) foreach (var two in Leaves(node).Where(b.Contains))
                {
                    var blends = new Dictionary<(int, int), Blend[]>();
                    for (var i = 0; i < one.Sides.Count; i++) for (var j = 0; j < two.Sides.Count; j++)
                        {
                            var (p, q) = (one.Sides[i], two.Sides[j]); var real = meets.Where(m => m.First.Same(p.Carrier) != 0 && m.Second.Same(q.Carrier) != 0 || m.First.Same(q.Carrier) != 0 && m.Second.Same(p.Carrier) != 0).ToArray();
                            if (real.Length == 0) continue; any = true; var found = Blends(p.Carrier, p.Sign * sa, q.Carrier, q.Sign * sb, radius, name);
                            if (found is null) throw new Refused("junction-round-inexact", $"'{p.Carrier.Name}' and '{q.Carrier.Name}' meet at {FormattableString.Invariant($"[{real[0].At.X:0.###}, {real[0].At.Y:0.###}, {real[0].At.Z:0.###}]")} mm where a round is no cylinder, torus or sphere. Only planes and round surfaces that share an axis or run along each other can be rounded so far.");
                            if (found.Length == 0) throw new Refused("junction-round-too-large", $"A ball of radius {FormattableString.Invariant($"{radius:0.###}")} mm does not fit between '{p.Carrier.Name}' and '{q.Carrier.Name}'.");
                            blends[(i, j)] = found;
                        }
                    if (blends.Count == 0) continue;
                    var near = one.Bounds ?? two.Bounds;
                    parts.Add(new RegionNode.Guide(name, blends.Values.SelectMany(x => x).Select(x => (x.Tube, 1)).ToArray(), near?.Select(x => (x.Centre, x.Radius + radius)).ToArray())
                    {
                        Within = p =>
                        {
                            var i = Beside(one, p, sa, radius); if (i.Count == 0) return false; var j = Beside(two, p, sb, radius); if (j.Count == 0) return false;
                            bool Filled(int x, int y) => blends.TryGetValue((x, y), out var some) && some.Any(z => one.Sides[x].Carrier.Value(p) * one.Sides[x].Sign * sa < z.First && two.Sides[y].Carrier.Value(p) * two.Sides[y].Sign * sb < z.Second && z.Tube.Value(p) > 0);
                            // Past a corner a round goes on as the common part of those on its two sides.
                            return sa > 0 ? i.All(x => sb > 0 ? j.All(y => Filled(x, y)) : j.Any(y => Filled(x, y))) : i.Any(x => sb > 0 ? j.All(y => Filled(x, y)) : j.Any(y => Filled(x, y)));
                        },
                    });
                }
            if (!any || parts.Count == 0) throw new Refused("junction-round-apart", "The two volumes do not meet in an edge of this region.");
            return parts.Count == 1 ? parts[0] : new RegionNode.Any(parts);
        }
    }

    private static bool Holds(RegionNode node, IReadOnlySet<RegionNode.Guide> some) => Leaves(node).Any(some.Contains);

    internal static IEnumerable<RegionNode.Guide> Leaves(RegionNode node) => node switch
    {
        RegionNode.Guide g => [g], RegionNode.Any any => any.Of.SelectMany(Leaves), RegionNode.All all => all.Of.SelectMany(Leaves),
        RegionNode.Except e => Leaves(e.From).Concat(e.Without.SelectMany(Leaves)), _ => [],
    };

    /// <summary>The sides of a volume that a point just outside or inside of it is next to.</summary>
    private static IReadOnlyList<int> Beside(RegionNode.Guide g, Point3D p, int way, double radius)
    {
        if (g.Beside is { } beside) return beside(p, way > 0);
        var values = g.Sides.Select(s => s.Carrier.Value(p) * s.Sign).ToArray();
        if (way > 0) return Enumerable.Range(0, values.Length).Where(i => values[i] > 0).ToArray();
        return values.Any(v => v > 0) ? [] : Enumerable.Range(0, values.Length).Where(i => values[i] > -2 * radius).ToArray();
    }

    /// <summary>Null when the ball leaves no surface of the kinds there are.</summary>
    private static Blend[]? Blends(Carrier a, int sa, Carrier b, int sb, double r, string name)
    {
        // A section in which both are lines or circles, and the ball is a circle that touches both.
        if (Frame(a, b) is not var (origin, axis, turned)) return null;
        var x = Carrier.Across(axis); var y = axis.Cross(x);
        if (Flat(a) is not { } one || Flat(b) is not { } two) return null;
        var found = new List<Blend>();
        foreach (var (u, v) in Centres(Moved(one, sa * r), Moved(two, sb * r)))
        {
            if (turned && u < -1e-9) continue;
            var on1 = Foot(one, (u, v)); var on2 = Foot(two, (u, v)); if (turned && (on1.U < 0 || on2.U < 0)) continue;
            var tube = !turned ? new Carrier(CarrierKind.Cylinder, origin + x * u + y * v, axis, r, 0, name)
                : u < 1e-9 ? new(CarrierKind.Sphere, origin + axis * v, default, r, 0, name) : new(CarrierKind.Torus, origin + axis * v, axis, u, r, name);
            if (tube.Kind == CarrierKind.Torus && u < r - 1e-9) continue;
            found.Add(new(tube, Value(one, on2) * sa, Value(two, on1) * sb));
        }
        return found.ToArray();

        // A line: normal and distance. A circle: centre and radius.
        (bool Line, double A, double B, double C)? Flat(Carrier c)
        {
            var at = c.Origin - origin; var h = at.Dot(axis);
            if (turned) return c.Kind switch
            {
                CarrierKind.Plane => (true, 0, c.Axis.Dot(axis), c.Axis.Dot(axis) * h), CarrierKind.Cylinder => (true, 1, 0, c.R),
                CarrierKind.Cone when double.Sign(c.Axis.Dot(axis)) is var way => (true, double.Cos(c.S), -way * double.Sin(c.S), -way * double.Sin(c.S) * h),
                CarrierKind.Sphere => (false, 0, h, c.R), _ => (false, c.R, h, c.S),
            };
            return c.Kind switch { CarrierKind.Plane => (true, c.Axis.Dot(x), c.Axis.Dot(y), c.Axis.Dot(at)), CarrierKind.Cylinder => (false, at.Dot(x), at.Dot(y), c.R), _ => null };
        }
    }

    private static (Point3D Origin, Vector3D Axis, bool Turned)? Frame(Carrier a, Carrier b)
    {
        const double turn = 1e-10, near = 1e-8; bool On(Point3D p, Point3D o, Vector3D z) => (p - o is var v ? v - z * v.Dot(z) : default).Length < near;
        foreach (var (c, d) in new[] { (a, b), (b, a) })
        {
            if (c.Kind is CarrierKind.Plane or CarrierKind.Sphere) continue; var z = c.Axis;
            if (d.Kind switch { CarrierKind.Plane => d.Axis.Cross(z).Length < turn, CarrierKind.Sphere => On(d.Origin, c.Origin, z), _ => d.Axis.Cross(z).Length < turn && On(d.Origin, c.Origin, z) }) return (c.Origin, z, true);
            if (c.Kind == CarrierKind.Cylinder && (d.Kind == CarrierKind.Plane && double.Abs(d.Axis.Dot(z)) < turn || d.Kind == CarrierKind.Cylinder && d.Axis.Cross(z).Length < turn)) return (c.Origin, z, false);
        }
        if (a.Kind == CarrierKind.Sphere && b.Kind == CarrierKind.Plane) return (a.Origin, b.Axis, true);
        if (b.Kind == CarrierKind.Sphere && a.Kind == CarrierKind.Plane) return (b.Origin, a.Axis, true);
        if (a.Kind == CarrierKind.Sphere && b.Kind == CarrierKind.Sphere && (b.Origin - a.Origin).Length > near) return (a.Origin, Carrier.Unit(b.Origin - a.Origin), true);
        if (a.Kind == CarrierKind.Plane && b.Kind == CarrierKind.Plane) return a.Axis.Cross(b.Axis) is { Length: > 1e-6 } along ? (a.Origin, Carrier.Unit(along), false) : (a.Origin, a.Axis, true);
        return null;
    }

    private static (bool Line, double A, double B, double C) Moved((bool Line, double A, double B, double C) c, double by) => c with { C = c.C + by };
    private static double Value((bool Line, double A, double B, double C) c, (double U, double V) p) => c.Line ? c.A * p.U + c.B * p.V - c.C : double.Hypot(p.U - c.A, p.V - c.B) - c.C;
    private static (double U, double V) Foot((bool Line, double A, double B, double C) c, (double U, double V) p)
    {
        var f = Value(c, p); if (c.Line) return (p.U - c.A * f, p.V - c.B * f);
        var d = double.Hypot(p.U - c.A, p.V - c.B); return (p.U - (p.U - c.A) / d * f, p.V - (p.V - c.B) / d * f);
    }

    private static IEnumerable<(double U, double V)> Centres((bool Line, double A, double B, double C) a, (bool Line, double A, double B, double C) b)
    {
        if (!a.Line && a.C <= 1e-9 || !b.Line && b.C <= 1e-9) yield break;
        if (a.Line && b.Line)
        {
            var det = a.A * b.B - a.B * b.A; if (double.Abs(det) < 1e-9) yield break;
            yield return ((a.C * b.B - a.B * b.C) / det, (a.A * b.C - a.C * b.A) / det); yield break;
        }
        // Two circles have a line in common, too.
        if (!a.Line && !b.Line)
        {
            var (dx, dy) = (b.A - a.A, b.B - a.B); var d = double.Hypot(dx, dy); if (d < 1e-9) yield break;
            a = (true, dx / d, dy / d, (dx * a.A + dy * a.B) / d + (d * d + a.C * a.C - b.C * b.C) / (2 * d));
        }
        else if (b.Line) (a, b) = (b, a);
        var off = a.C - a.A * b.A - a.B * b.B; var h = b.C * b.C - off * off; if (h < 1e-12) yield break; h = double.Sqrt(h);
        yield return (b.A + a.A * off - a.B * h, b.B + a.B * off + a.A * h); yield return (b.A + a.A * off + a.B * h, b.B + a.B * off - a.A * h);
    }
}
