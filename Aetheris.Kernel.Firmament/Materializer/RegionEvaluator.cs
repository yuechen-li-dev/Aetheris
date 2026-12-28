using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>A solid as a set of points: a guide, or AnyOf, AllOf and Except over others.</summary>
internal abstract record RegionNode
{
    /// <param name="Bounds">Balls around the guide. Null when it has no end.</param>
    internal sealed record Guide(string Name, IReadOnlyList<(Carrier Carrier, int Sign)> Sides, IReadOnlyList<(Point3D Centre, double Radius)>? Bounds) : RegionNode
    {
        /// <summary>For a volume that is not just the common inside of its sides.</summary>
        internal Func<Point3D, bool>? Within { get; init; }
        /// <summary>For the same volume, the sides that a point close to it is next to, from outside or from inside.</summary>
        internal Func<Point3D, bool, IReadOnlyList<int>>? Beside { get; init; }
    }
    internal sealed record Any(IReadOnlyList<RegionNode> Of) : RegionNode;
    internal sealed record All(IReadOnlyList<RegionNode> Of) : RegionNode;
    internal sealed record Except(RegionNode From, IReadOnlyList<RegionNode> Without) : RegionNode;

    internal static Guide Half(string name, Point3D origin, Vector3D normal) => new(name, [(new(CarrierKind.Plane, origin, normal, 0, 0, name), 1)], null);

    internal static Guide Ball(string name, BoundarySphere s) => new(name, [(new(CarrierKind.Sphere, s.Center, default, s.Radius, 0, name), 1)], [(s.Center, s.Radius)]);

    internal static Guide Block(string name, BoundaryBox b)
    {
        Carrier Side(string side, Point3D at, double x, double y, double z) => new(CarrierKind.Plane, at, new(x, y, z), 0, 0, name + "." + side);
        return new(name, [(Side("Bottom", b.Min, 0, 0, -1), 1), (Side("Top", b.Max, 0, 0, 1), 1), (Side("Left", b.Min, -1, 0, 0), 1), (Side("Right", b.Max, 1, 0, 0), 1), (Side("Front", b.Min, 0, -1, 0), 1), (Side("Back", b.Max, 0, 1, 0), 1)],
            [(b.Min + (b.Max - b.Min) * 0.5, (b.Max - b.Min).Length / 2)]);
    }

    internal static Guide Ring(string name, BoundaryTorus t) => new(name, [(new(CarrierKind.Torus, t.Center, t.Axis.ToVector(), t.MajorRadius, t.MinorRadius, name), 1)], [(t.Center, t.MajorRadius + t.MinorRadius)]);

    internal static Guide Shaft(string name, BoundaryCylinder c)
    {
        var a = c.Axis.ToVector(); var wall = (new Carrier(CarrierKind.Cylinder, c.Origin, a, c.Radius, 0, name + ".Wall"), 1);
        return c.IsFinite ? new(name, [wall, .. Ends(name, c.Origin, a, c.From, c.To)], Ball(c.Origin, a, c.From, c.To, c.Radius)) : new(name, [wall], null);
    }

    internal static Guide Taper(string name, Point3D origin, Vector3D a, double from, double to, double low, double high)
    {
        if (double.Abs(low - high) < 1e-12) return Shaft(name, new(origin, Direction3D.Create(a), low, from, to));
        var up = high > low; var slope = double.Abs(high - low) / (to - from); var apex = origin + a * (up ? from - low / slope : to + high / slope);
        var wall = (new Carrier(CarrierKind.Cone, apex, up ? a : -a, 0, double.Atan(slope), name + ".Wall"), 1); var ends = Ends(name, origin, a, from, to);
        return new(name, [wall, .. low < 1e-12 ? [ends[1]] : high < 1e-12 ? [ends[0]] : ends], Ball(origin, a, from, to, double.Max(low, high)));
    }

    private static (Carrier, int)[] Ends(string name, Point3D o, Vector3D a, double from, double to) =>
        [(new(CarrierKind.Plane, o + a * from, -a, 0, 0, name + ".Start"), 1), (new(CarrierKind.Plane, o + a * to, a, 0, 0, name + ".End"), 1)];

    private static (Point3D, double)[] Ball(Point3D o, Vector3D a, double from, double to, double radius) => [(o + a * ((from + to) / 2), double.Hypot((to - from) / 2, radius))];
}

/// <summary>
/// Builds the boundary of any region of Concept volumes. The volumes are not combined two by two. Every curve in which two of their
/// surfaces meet is cut where a third one crosses it, and for each piece the region itself is asked which of the surfaces go on
/// from there as its boundary. Two of them make an edge, none make nothing. Faces that lie in one surface are one surface from the
/// start, so parts may be flush, tangent or inside each other. What cannot be decided is refused.
/// </summary>
internal static class RegionEvaluator
{
    private const double Tolerance = 1e-7;

    private sealed class Refusal(string code, string message) : Exception(message) { public string Code { get; } = code; }

    internal static KernelResult<BoundaryComposePlan> Plan(string name, RegionNode region)
    {
        try { return KernelResult<BoundaryComposePlan>.Success(new Session(name, region).Plan()); }
        catch (Refusal r) { return KernelResult<BoundaryComposePlan>.Failure([new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error, r.Message, r.Code)]); }
    }

    /// <summary>The surfaces that meet in the edges of a region, with a point of each edge, and whether it is an inside corner of the solid.</summary>
    internal static IReadOnlyList<(Carrier First, Carrier Second, Point3D At, bool Inner)> Junctions(RegionNode region)
    {
        try { return new Session("Junctions", region).Edges(); }
        catch (Refusal r) { throw new RegionRounds.Refused(r.Code, r.Message); }
    }

    /// <summary>Which side of a piece of a curve a surface goes on to, and whether its normal points out of the material there.</summary>
    private readonly record struct Half(int On, int Side, bool Out);

    private sealed record Arc(RegionCurve Curve, double From, double To, int Start, int End, List<int> On, IReadOnlyList<Half> Halves, BoundaryEdge Edge)
    {
        internal bool Ring => Start < 0;
        internal Point3D At(double s) => Curve.At(From + (To - From) * s);
        internal Vector3D Heading(double s) => Carrier.Unit(Curve.Tangent(From + (To - From) * s));
    }

    private sealed class Session
    {
        private readonly string name; private readonly RegionNode region; private readonly List<Carrier> carriers = []; private readonly Dictionary<RegionNode.Guide, (int On, int Sign)[]> sides = [];
        private readonly Point3D centre; private readonly double reach, small; private readonly List<Point3D> nodes = []; private readonly double[] values;
        private readonly Dictionary<int, Vector3D?> poles = [];
        /// <summary>Between two surfaces that are tangent along a line or a circle, the surface across them through it.</summary>
        private readonly Dictionary<(int, int), List<Carrier>> takeovers = [];
        private List<Carrier> Known(int i, int j) => takeovers.TryGetValue((i, j), out var known) ? known : takeovers[(i, j)] = [];

        internal Session(string name, RegionNode region)
        {
            this.name = name; this.region = region; Collect(region); values = new double[carriers.Count];
            var balls = Bounds(region) ?? throw new Refusal("region-unbounded", "The region has no end. Give its cylinders from and to stations, or keep it within something that ends.");
            if (balls.Count == 0) throw new Refusal("region-empty", "Nothing is left of the region.");
            var (low, high) = (new Vector3D(double.MaxValue, double.MaxValue, double.MaxValue), new Vector3D(double.MinValue, double.MinValue, double.MinValue));
            foreach (var (c, r) in balls) { low = new(double.Min(low.X, c.X - r), double.Min(low.Y, c.Y - r), double.Min(low.Z, c.Z - r)); high = new(double.Max(high.X, c.X + r), double.Max(high.Y, c.Y + r), double.Max(high.Z, c.Z + r)); }
            centre = Point3D.Origin + (low + high) * 0.5; reach = (high - low).Length / 2 * 1.05 + 1e-3; small = double.Min(reach, carriers.Min(c => c.Size));
        }

        private void Collect(RegionNode node)
        {
            switch (node)
            {
                case RegionNode.Guide g when !sides.ContainsKey(g):
                    sides[g] = g.Sides.Select(s =>
                    {
                        for (var i = 0; i < carriers.Count; i++) if (carriers[i].Same(s.Carrier) is var same and not 0) return (i, same * s.Sign);
                        carriers.Add(s.Carrier); return (carriers.Count - 1, s.Sign);
                    }).ToArray(); break;
                case RegionNode.Any any: foreach (var n in any.Of) Collect(n); break;
                case RegionNode.All all: foreach (var n in all.Of) Collect(n); break;
                case RegionNode.Except e: Collect(e.From); foreach (var n in e.Without) Collect(n); break;
            }
        }

        private static List<(Point3D, double)>? Bounds(RegionNode node)
        {
            switch (node)
            {
                case RegionNode.Guide g: return g.Bounds?.ToList();
                case RegionNode.Except e: return Bounds(e.From);
                case RegionNode.All all: return all.Of.Select(Bounds).Where(b => b is not null).MinBy(b => b!.Sum(x => x.Item2));
                default: var list = new List<(Point3D, double)>(); foreach (var n in ((RegionNode.Any)node).Of) { if (Bounds(n) is not { } b) return null; list.AddRange(b); } return list;
            }
        }

        private bool Inside(Point3D p)
        {
            System.Array.Fill(values, double.NaN);
            return In(region);
            bool In(RegionNode node) => node switch
            {
                RegionNode.Guide { Within: { } within } => within(p),
                RegionNode.Guide g => sides[g].All(s => (double.IsNaN(values[s.On]) ? values[s.On] = carriers[s.On].Value(p) : values[s.On]) * s.Sign < 0),
                RegionNode.Any any => any.Of.Any(In), RegionNode.All all => all.Of.All(In),
                RegionNode.Except e => In(e.From) && !e.Without.Any(In), _ => false,
            };
        }

        /// <summary>1 when the surface bounds the region at a point and its normal points out, -1 when it points in, 0 when it is no boundary.</summary>
        private int Bounding(int on, Point3D p, double off)
        {
            var n = carriers[on].Normal(p) * off; var (outer, inner) = (Inside(p + n), Inside(p - n)); return outer == inner ? 0 : inner ? 1 : -1;
        }

        internal IReadOnlyList<(Carrier, Carrier, Point3D, bool)> Edges() => Found().SelectMany(c => Pieces(c.Curve, c.On, [])).Where(a => a.Halves is [var g, var h] && g.On != h.On)
            .Select(a =>
            {
                // The way out of one surface leads into the solid where the corner is an inside one.
                var (g, h) = (a.Halves[0], a.Halves[1]); var m = a.At(0.4871); var away = Carrier.Unit(carriers[h.On].Normal(m).Cross(a.Heading(0.4871))) * h.Side;
                return (carriers[g.On], carriers[h.On], m, away.Dot(carriers[g.On].Normal(m) * (g.Out ? 1 : -1)) > 0);
            }).ToArray();

        /// <summary>Every curve in which two of the surfaces meet.</summary>
        private List<(RegionCurve Curve, List<int> On)> Found()
        {
            if (carriers.Count > 400) throw new Refusal("region-size", $"The region has {carriers.Count} different surfaces, and 400 is the most.");
            var curves = new List<(RegionCurve Curve, List<int> On)>();
            for (var i = 0; i < carriers.Count; i++) for (var j = i + 1; j < carriers.Count; j++)
                {
                    var touches = new List<Point3D>(); foreach (var c in Meet(carriers[i], carriers[j], touches)) { curves.Add((c, Holding(c, i, j))); if (Takeover(c, carriers[i], carriers[j]) is { } takes) { Known(i, j).Add(takes); Known(j, i).Add(takes); } }
                    foreach (var at in touches.Concat(Meetings(carriers[i], carriers[j])))
                        if (Beside(i, j, at) && Beside(j, i, at)) throw Pinched(at);
                }
            return curves;
        }

        internal BoundaryComposePlan Plan()
        {
            var curves = Found();
            var none = new List<(Carrier, int)>(); var arcs = curves.SelectMany(c => Pieces(c.Curve, c.On, none)).ToList(); arcs = Distinct(arcs);

            // A surface that goes round needs a chart. Where one chart does not do for all of its faces, planes through its axis split them.
            var cuts = new List<(Carrier Plane, int On)>();
            for (var i = 0; i < carriers.Count; i++)
            {
                if (carriers[i].Kind == CarrierKind.Plane || carriers[i].Kind != CarrierKind.Torus && !arcs.Any(a => a.Halves.Any(h => h.On == i)) || Charted(i, arcs)) continue;
                // The fewest that do. The last way always does, except where the faces are close to nothing.
                var mine = curves.Where(c => c.On.Contains(i)).ToList(); var ways = Cuts(i, arcs).ToList();
                for (var w = 0; w < ways.Count; w++)
                {
                    poles[i] = ways[w].Pole; var planes = ways[w].Planes.Select(p => (p, i)).ToList();
                    if (w == ways.Count - 1 || Charted(i, Joined(Cut(mine, planes), planes))) { cuts.AddRange(planes); break; }
                }
            }
            if (cuts.Count > 0) arcs = Cut(curves, cuts);
            arcs = Joined(arcs, cuts);

            var faces = new List<BoundaryComposeFace>();
            for (var i = 0; i < carriers.Count; i++) faces.AddRange(Faces(i, arcs));
            if (faces.Count == 0) throw new Refusal("region-empty", "Nothing is left of the region.");
            Rounds(arcs, faces);
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            faces = faces.Select(f => { var n = names[f.Name] = names.GetValueOrDefault(f.Name) + 1; return n == 1 ? f : f with { Name = f.Name + "." + n, AuthoredName = f.Name }; }).ToList();
            return new(name, faces) { FindShells = true };
        }

        private List<Arc> Cut(List<(RegionCurve Curve, List<int> On)> curves, List<(Carrier Plane, int On)> cuts)
        {
            var arcs = curves.SelectMany(c => Pieces(c.Curve, c.On, cuts.Where(x => c.On.Contains(x.On)).ToList())).ToList();
            foreach (var (plane, on) in cuts)
                foreach (var c in Meet(carriers[on], plane))
                    arcs.AddRange(Pieces(c, [on], cuts.Where(x => x.On == on && x.Plane != plane).ToList(), Holding(c, on, on).Skip(2).ToList()));
            return Distinct(arcs);
        }

        private static Refusal Pinched(Point3D at) => new("pinched-opt-in-required", $"The region touches itself at one point, at {At(at)}, so it is no solid there. Let the parts overlap, or keep them apart. For a benchmark, unsafe: Pinched builds some such regions.");

        /// <summary>Where a ball or an apex only just reaches the other surface.</summary>
        private static IEnumerable<Point3D> Meetings(Carrier a, Carrier b)
        {
            foreach (var (one, other) in new[] { (a, b), (b, a) })
            {
                if (one.Kind == CarrierKind.Cone && double.Abs(other.Value(one.Origin)) < 1e-9) yield return one.Origin;
                if (one.Kind != CarrierKind.Sphere || double.Abs(double.Abs(other.Value(one.Origin)) - one.R) > 1e-9) continue;
                // On the axis of a round surface the ball touches it all the way round.
                if (other.Kind == CarrierKind.Plane || other.Kind == CarrierKind.Sphere && (other.Origin - one.Origin).Length > 1e-6 || other.Kind is not (CarrierKind.Plane or CarrierKind.Sphere) && (one.Origin - other.Origin is var v && (v - other.Axis * v.Dot(other.Axis)).Length > 1e-6))
                    yield return one.Origin - other.Normal(one.Origin) * other.Value(one.Origin);
            }
        }

        /// <summary>Whether a surface bounds the region all round a point where another touches it.</summary>
        private bool Beside(int on, int other, Point3D at)
        {
            var c = carriers[on]; var apex = c.Kind == CarrierKind.Cone && (at - c.Origin).Length < 1e-7; var n = apex ? c.Axis : c.Normal(at); var x = Carrier.Across(n); var y = n.Cross(x); var step = small * 1e-3;
            return Enumerable.Range(0, 8).All(i =>
            {
                var (s, t) = double.SinCos(i * double.Pi / 4 + 0.3); var way = x * t + y * s; var p = c.Project(at + (apex ? c.Axis * double.Cos(c.S) + way * double.Sin(c.S) : way) * step);
                return Bounding(on, p, double.Min(step * 0.01, double.Abs(carriers[other].Value(p)) * 0.3)) != 0;
            });
        }

        /// <summary>The faces round a corner have to follow each other edge by edge. Where they form two rounds, the region only touches itself.</summary>
        private void Rounds(List<Arc> arcs, IEnumerable<BoundaryComposeFace> faces)
        {
            var by = new Dictionary<BoundaryEdge, int>(ReferenceEqualityComparer.Instance); for (var i = 0; i < arcs.Count; i++) by[arcs[i].Edge] = i;
            var next = new Dictionary<(int Node, int Arc, bool End), (int, int, bool)>();
            (int, int, bool) Root((int, int, bool) k) { while (next.TryGetValue(k, out var up) && !up.Equals(k)) k = up; return k; }
            foreach (var loop in faces.SelectMany(f => f.InnerTrims.Prepend(f.SecondTrim).Prepend(f.Trim)).OfType<IReadOnlyList<BoundaryUse>>())
                for (var i = 0; i < loop.Count; i++)
                {
                    var (come, go) = (loop[i], loop[(i + 1) % loop.Count]); var (a, b) = (arcs[by[come.Edge]], arcs[by[go.Edge]]); if (a.Ring || b.Ring) continue;
                    var one = (come.Reversed ? a.Start : a.End, by[come.Edge], !come.Reversed); var two = (go.Reversed ? b.End : b.Start, by[go.Edge], go.Reversed);
                    next.TryAdd(one, one); next.TryAdd(two, two); next[Root(one)] = Root(two);
                }
            if (next.Keys.GroupBy(k => k.Node).FirstOrDefault(g => g.Select(Root).Distinct().Count() > 1) is { } split) throw Pinched(nodes[split.Key]);
        }

        private List<RegionCurve> Meet(Carrier a, Carrier b, List<Point3D>? touches = null)
        {
            try { return CarrierIntersection.Curves(a, b, centre, reach, touches); }
            catch (CarrierIntersection.Unresolved why)
            {
                // It matters only where the boundary of the region has both of them.
                if (carriers.IndexOf(a) is var i and >= 0 && carriers.IndexOf(b) is var j and >= 0 && !CarrierIntersection.Places(a, b, centre, reach).Any(p => Shared(i, j, p))) return [];
                throw new Refusal("region-contact", $"'{a.Name}' and '{b.Name}' cannot be separated: {why.Message}. Move one of them a little, or leave out the one that does not matter.");
            }
        }

        private bool Shared(int i, int j, Point3D p)
        {
            var along = carriers[i].Normal(p).Cross(carriers[j].Normal(p)); if (along.Length < 1e-6) along = Carrier.Across(carriers[i].Normal(p)); along = Carrier.Unit(along); var step = small * 0.01;
            bool Bounds(int k) => new[] { step, -step }.Any(s =>
            {
                // Closer than any other surface, or that one would be found in its place.
                var q = carriers[k].Project(p + carriers[k].Normal(p).Cross(along) * s); var off = step * 0.02; for (var l = 0; l < carriers.Count; l++) if (l != k) off = double.Min(off, double.Abs(carriers[l].Value(q)) * 0.3);
                return off > 1e-12 && Bounding(k, q, off) != 0;
            });
            return Bounds(i) && Bounds(j);
        }

        private List<int> Holding(RegionCurve c, int i, int j)
        {
            var on = new List<int> { i, j };
            for (var k = 0; k < carriers.Count; k++) if (k != i && k != j && Enumerable.Range(0, 9).All(s => double.Abs(carriers[k].Value(c.At(c.From + (c.To - c.From) * (s + 0.31) / 9.5))) < Tolerance)) on.Add(k);
            return on;
        }

        private int Node(Point3D p)
        {
            for (var i = 0; i < nodes.Count; i++) if ((nodes[i] - p).Length < 2e-6) return i;
            nodes.Add(p); return nodes.Count - 1;
        }

        /// <summary>Where the curve meets a surface, found by halving. An interval that is shorter than the distance to the surface has none.</summary>
        private void Roots(RegionCurve c, Carrier k, List<double> into)
        {
            var least = 1e-3 / c.Speed; double F(double t) => k.Value(c.At(t)); var near = new List<(double, double)>(); var open = new Stack<(double From, double To)>(); open.Push((c.From, c.To));
            while (open.Count > 0)
            {
                var (a, b) = open.Pop(); var m = (a + b) / 2;
                if (double.Abs(F(m)) > (b - a) / 2 * c.Speed + Tolerance) continue;
                if (b - a < least) { if (near.Count > 0 && double.Abs(near[^1].Item2 - a) < least * 1e-6) near[^1] = (near[^1].Item1, b); else near.Add((a, b)); if (near.Count > 4000) throw new Refusal("region-contact", $"'{k.Name}' runs along an edge without lying on it. Move it a little."); }
                else { open.Push((m, b)); open.Push((a, m)); }
            }
            foreach (var (a, b) in near)
            {
                // The least distance first. On both sides of it there is at most one crossing.
                var (fa, fb) = (F(a), F(b));
                if (fa * fb < 0) { into.Add(Bisect(a, b, fa)); continue; }
                var sign = fa + fb < 0 ? -1 : 1; var (p, q) = (a, b); for (var i = 0; i < 60; i++) { var (u, v) = (p + (q - p) / 3, q - (q - p) / 3); if (F(u) * sign < F(v) * sign) q = v; else p = u; }
                var low = (p + q) / 2; var f = F(low);
                if (double.Abs(f) < Tolerance) into.Add(Contact(low, sign));
                else if (f * sign < 0) { into.Add(Bisect(a, low, fa)); into.Add(Bisect(low, b, f)); }
            }
            // A least distance is flat, and lies between the two points that are equally far from the surface much more exactly than where it seems to be least.
            double Contact(double low, int sign)
            {
                var w = 0.03 * small / c.Speed;
                if (!c.Closed || c.Fixed)
                {
                    if (low - c.From < w && double.Abs(F(c.From)) < Tolerance) return c.From; if (c.To - low < w && double.Abs(F(c.To)) < Tolerance) return c.To;
                    w = double.Min(w, double.Min(low - c.From, c.To - low));
                }
                var (m0, h0) = Between(w); var (m1, h1) = Between(w / 2); if (!(h1 > 0 && h0 > h1 * 1.2)) return low;
                var at = m1 - (m0 - m1) * h1 * h1 / (h0 * h0 - h1 * h1); return double.Abs(F(at)) < Tolerance && double.Abs(at - low) < w / 4 ? at : low;
                (double Middle, double Half) Between(double wide)
                {
                    var level = double.Min(F(low - wide) * sign, F(low + wide) * sign); if (level < Tolerance * 0.01) return (low, 0);
                    var ends = new double[2]; for (var e = 0; e < 2; e++) { var (n, o) = (low, low + (e == 0 ? -wide : wide)); for (var i = 0; i < 60; i++) { var m = (n + o) / 2; if (F(m) * sign < level) n = m; else o = m; } ends[e] = (n + o) / 2; }
                    return ((ends[0] + ends[1]) / 2, (ends[1] - ends[0]) / 2);
                }
            }
            double Bisect(double a, double b, double fa) { for (var i = 0; i < 70; i++) { var m = (a + b) / 2; var f = F(m); if (f == 0) return m; if (f * fa < 0) b = m; else (a, fa) = (m, f); } return (a + b) / 2; }
        }

        /// <summary>The normals along a line of contact lie in a plane, and those along a circle in a plane, a cylinder or a cone.</summary>
        private static Carrier? Takeover(RegionCurve c, Carrier a, Carrier b)
        {
            var p = c.At(c.From + (c.To - c.From) * 0.31); var n = a.Normal(p); if (n.Cross(b.Normal(p)).Length > 1e-7) return null;
            if (c.Geometry.Line3 is { } line) return new(CarrierKind.Plane, p, Carrier.Unit(n.Cross(line.Direction.ToVector())), 0, 0, a.Name);
            if (c.Geometry.Circle3 is not { } circle) return null;
            var z = circle.Normal.ToVector(); var out1 = Carrier.Unit(p - circle.Center); var (along, across) = (n.Dot(z), n.Dot(out1));
            if (double.Abs(along) < 1e-9) return new(CarrierKind.Plane, circle.Center, z, 0, 0, a.Name);
            if (double.Abs(across) < 1e-9) return new(CarrierKind.Cylinder, circle.Center, z, circle.Radius, 0, a.Name);
            var apex = p - n * (circle.Radius / across); var opens = circle.Center - apex; return new(CarrierKind.Cone, apex, Carrier.Unit(opens), 0, double.Atan(circle.Radius / opens.Length), a.Name);
        }

        /// <summary>
        /// Close to where a surface is tangent to one that the curve lies on, the way to it grows with the second power or the fourth, and
        /// the place where they meet is not to be found by looking for the least. But it is known: it lies across the two, on their contact.
        /// </summary>
        private void Stops(RegionCurve c, List<int> on, int k, List<double> into)
        {
            var known = new List<double>();
            foreach (var j in on) if (takeovers.TryGetValue((j, k), out var some)) foreach (var across in some) { var at = new List<double>(); Roots(c, across, at); known.AddRange(at.Where(t => double.Abs(carriers[k].Value(c.At(t))) < Tolerance)); }
            var found = new List<double>(); Roots(c, carriers[k], found); var width = 0.25 * small / c.Speed;
            into.AddRange(found.Where(t => !known.Any(x => double.Abs(x - t) < width))); into.AddRange(known);
        }

        /// <param name="along">Other surfaces that hold the curve of a cut.</param>
        private IEnumerable<Arc> Pieces(RegionCurve c, List<int> on, IReadOnlyList<(Carrier Plane, int On)> cuts, List<int>? along = null)
        {
            along ??= []; var at = c.Stops.ToList(); for (var k = 0; k < carriers.Count; k++) if (!on.Contains(k) && !along.Contains(k)) Stops(c, on, k, at);
            foreach (var (plane, _) in cuts) Roots(c, plane, at);
            var stops = at.Order().Select(t => (T: t, Node: Node(c.At(t)))).ToList();
            if (c.Fixed) { var start = Node(c.At(c.From)); stops.RemoveAll(s => s.Node == start && (s.T - c.From) * c.Speed < 1e-3 | (c.To - s.T) * c.Speed < 1e-3); stops.Insert(0, (c.From, start)); }
            for (var i = stops.Count - 1; i > 0; i--) if (stops[i].Node == stops[i - 1].Node && (stops[i].T - stops[i - 1].T) * c.Speed < 1e-3) stops.RemoveAt(c.Stops.Contains(stops[i].T) && !c.Stops.Contains(stops[i - 1].T) ? i - 1 : i); // An end of the curve itself is the exact one.
            if (c.Closed && !c.Fixed && stops.Count > 1 && stops[0].Node == stops[^1].Node && (stops[0].T + c.To - c.From - stops[^1].T) * c.Speed < 1e-3) stops.RemoveAt(stops.Count - 1);
            if (stops.Count == 0) { if (!c.Closed) yield break; var whole = Judge(c, c.From, c.To, on, along, out var undecided) ?? throw undecided!; if (whole.Count > 0) yield return new(c, c.From, c.To, -1, -1, on, whole, new(Junction(whole), c.Geometry, new(c.From, c.To), c.At(c.From), c.At(c.From))); yield break; }
            if (c.Closed) stops.Add((stops[0].T + (c.To - c.From), stops[0].Node));
            var judged = new IReadOnlyList<Half>?[stops.Count - 1]; for (var i = 0; i < judged.Length; i++) judged[i] = Judge(c, stops[i].T, stops[i + 1].T, on, along, out _);
            // Where two surfaces part too slowly to be told apart, the next piece tells, as long as nothing but the crossing of a surface that
            // is no boundary there lies between. Should that ever be wrong, the faces do not close, and the region is refused.
            for (var more = true; more;)
            {
                more = false;
                for (var i = 0; i < judged.Length; i++)
                {
                    if (judged[i] is not null) continue; var round = c.Closed && judged.Length > 1;
                    if ((i > 0 || round) && judged[(i + judged.Length - 1) % judged.Length] is { } before && Idle(c.At(stops[i].T))) { judged[i] = before; more = true; }
                    else if ((i + 1 < judged.Length || round) && judged[(i + 1) % judged.Length] is { } after && Idle(c.At(stops[i + 1].T))) { judged[i] = after; more = true; }
                    // Next to nothing between two that agree.
                    else if ((stops[i + 1].T - stops[i].T) * c.Speed < small * 1e-3 && (i > 0 || round) && (i + 1 < judged.Length || round) && judged[(i + judged.Length - 1) % judged.Length] is { } left
                        && judged[(i + 1) % judged.Length] is { } right && left.SequenceEqual(right)) { judged[i] = left; more = true; }
                }
            }
            for (var i = 0; i < judged.Length; i++)
            {
                if (judged[i] is null) { Judge(c, stops[i].T, stops[i + 1].T, on, along, out var why); throw why!; }
                if (judged[i]!.Count > 0) yield return Make(c, stops[i].T, stops[i + 1].T, stops[i].Node, stops[i + 1].Node, on, judged[i]!);
            }

            // Whether none of the other surfaces through a point bounds the region close to it.
            bool Idle(Point3D p) => Enumerable.Range(0, carriers.Count).Where(k => !on.Contains(k) && !along.Contains(k) && double.Abs(carriers[k].Value(p)) < 1e-6).All(k =>
            {
                var n = carriers[k].Normal(p); var x = Carrier.Across(n); var y = n.Cross(x); var step = small * 1e-3;
                return Enumerable.Range(0, 16).All(i =>
                {
                    var (s, t) = double.SinCos(i * double.Pi / 8 + 0.13); var q = carriers[k].Project(p + (x * t + y * s) * step); var off = step * 0.02;
                    for (var l = 0; l < carriers.Count; l++) if (l != k) off = double.Min(off, double.Abs(carriers[l].Value(q)) * 0.3);
                    return off < 1e-13 || Bounding(k, q, off) == 0;
                });
            });
        }

        /// <summary>An edge on which two volumes meet has a name. One that a volume has by itself does not.</summary>
        private string? Junction(IReadOnlyList<Half> halves) =>
            halves is [var g, var h] && g.On != h.On && !sides.Values.Any(s => s.Any(x => x.On == g.On) && s.Any(x => x.On == h.On)) ? name + ".Junction" : null;

        private Arc Make(RegionCurve c, double from, double to, int start, int end, List<int> on, IReadOnlyList<Half> halves) => new(c, from, to, start, end, on, halves, new(Junction(halves), c.Geometry, new(from, to), nodes[start], nodes[end]));

        /// <summary>Which surfaces go on as the boundary from the middle of a piece. Empty when it is no edge, and null, with the reason, when that cannot be told.</summary>
        private IReadOnlyList<Half>? Judge(RegionCurve c, double from, double to, List<int> on, List<int> along, out Refusal? why)
        {
            why = null;
            var length = (to - from) * c.Speed; if (length < 1e-9) return [];
            // Not quite the middle, where symmetric parts like to touch.
            var middle = from + (to - from) * 0.4871; var m = c.At(middle); var t = Carrier.Unit(c.Tangent(middle)); if ((m - centre).Length > reach) return [];
            var clear = double.MaxValue; for (var k = 0; k < carriers.Count; k++) if (!on.Contains(k) && !along.Contains(k)) clear = double.Min(clear, double.Abs(carriers[k].Value(m)));
            var step = double.Min(clear * 0.4, double.Min(small, length) * 0.02);
            for (var tries = 0; tries < 6; tries++, step *= 0.3)
            {
                if (step < 1e-9) break;
                var halves = new List<Half>(); var decided = true;
                foreach (var k in on)
                {
                    var beside = carriers[k].Normal(m).Cross(t);
                    foreach (var side in (ReadOnlySpan<int>)[1, -1])
                    {
                        var p = carriers[k].Project(m + beside * (side * step)); var off = step * 0.2;
                        foreach (var l in on) if (l != k) off = double.Min(off, double.Abs(carriers[l].Value(p)) * 0.3);
                        if (off < 2e-12) { decided = false; break; }
                        if (Bounding(k, p, off) is var b and not 0) halves.Add(new(k, side, b > 0));
                    }
                }
                if (!decided) { step = double.Max(step, 1e-6) * 10; if (step > clear * 0.4) break; continue; }
                // A cut that runs along a real edge adds nothing to it.
                if (halves.Count == 0 || on.Count == 1 && halves.Count == 1 || on.Count > 1 && halves is [var g, var h] && g.On == h.On) return [];
                if (halves.Count == 2) return halves;
                throw new Refusal("region-pinched", halves.Count == 4 ? $"The region touches itself along an edge at {At(m)}, so it is no solid there. Let the parts overlap, or keep them apart." : $"The boundary at {At(m)} cannot be decided. Two surfaces are too close to each other there.");
            }
            // Something that is no boundary itself may run close by, and keep the steps too short to tell two tangent surfaces apart. From
            // further away it can be told. The answer is only taken when it is the same from several distances.
            var seen = new List<List<Half>>();
            foreach (var wide in (ReadOnlySpan<double>)[0.002, 0.005, 0.012])
            {
                if (small * wide > length * 0.2) break;
                var halves = new List<Half>();
                foreach (var k in on) foreach (var side in (ReadOnlySpan<int>)[1, -1])
                    {
                        var p = carriers[k].Project(m + carriers[k].Normal(m).Cross(t) * (side * small * wide)); var off = small * wide * 0.2;
                        for (var l = 0; l < carriers.Count; l++) if (l != k) off = double.Min(off, double.Abs(carriers[l].Value(p)) * 0.3);
                        if (off > 1e-11 && Bounding(k, p, off) is var b and not 0) halves.Add(new(k, side, b > 0));
                    }
                seen.Add(halves);
            }
            if (seen.Count == 3 && seen.All(h => h.SequenceEqual(seen[0])))
            {
                if (seen[0] is [] || seen[0] is [var one, var two] && one.On == two.On) return [];
                if (seen[0].Count == 2) return seen[0];
            }
            // What runs together deep inside the solid, or outside of it, is no matter.
            var first = Inside(m + carriers[on[0]].Normal(m) * (small * 1e-3)); var n1 = Carrier.Across(t); var n2 = t.Cross(n1);
            if (((ReadOnlySpan<double>)[1e-3, 5e-3]).ToArray().All(w => Enumerable.Range(0, 24).All(i => double.SinCos(i * double.Tau / 24 + 0.05) is var (s, k) && Inside(m + (n1 * k + n2 * s) * (small * w)) == first))) return [];
            why = new Refusal("region-contact", $"{string.Join(" and ", on.Select(k => "'" + carriers[k].Name + "'"))} run too close together at {At(m)} to tell them apart. Make them flush, or move them further apart.");
            return null;
        }

        private static string At(Point3D p) => FormattableString.Invariant($"[{p.X + 0.0:0.###}, {p.Y + 0.0:0.###}, {p.Z + 0.0:0.###}] mm");

        /// <summary>A curve on three surfaces was found for each two of them.</summary>
        private static List<Arc> Distinct(List<Arc> arcs)
        {
            var kept = new List<Arc>(); var by = new Dictionary<(int, int), List<Arc>>();
            foreach (var a in arcs)
            {
                var key = (int.Min(a.Start, a.End), int.Max(a.Start, a.End)); if (!by.TryGetValue(key, out var known)) by[key] = known = [];
                if (known.Any(k => k.On.Intersect(a.On).Count() > 1 && Along(k, a))) continue;
                known.Add(a); kept.Add(a);
            }
            return kept;
            // Whether the middle of one lies on the other.
            static bool Along(Arc k, Arc a)
            {
                var m = a.At(0.5); var (low, high) = (0d, 1d); var best = Enumerable.Range(0, 65).MinBy(i => (k.At(i / 64d) - m).Length) / 64d; low = double.Max(0, best - 1 / 64d); high = double.Min(1, best + 1 / 64d);
                for (var i = 0; i < 60; i++) { var (u, v) = (low + (high - low) / 3, high - (high - low) / 3); if ((k.At(u) - m).Length < (k.At(v) - m).Length) high = v; else low = u; }
                return (k.At((low + high) / 2) - m).Length < 1e-5;
            }
        }

        /// <summary>Takes out the nodes at which an edge only goes on.</summary>
        private List<Arc> Joined(List<Arc> arcs, IReadOnlyList<(Carrier Plane, int On)> cuts)
        {
            for (var n = 0; n < nodes.Count; n++)
            {
                var ends = arcs.Where(a => a.Start == n || a.End == n).ToArray();
                if (ends is [{ } whole] && whole.Start == whole.End && whole.Curve is { Closed: true, Fixed: false } ring)
                { arcs[arcs.IndexOf(whole)] = new(ring, ring.From, ring.To, -1, -1, whole.On, whole.Halves, new(Junction(whole.Halves), ring.Geometry, new(ring.From, ring.To), ring.At(ring.From), ring.At(ring.From))); continue; }
                if (ends is not [var a1, var b1] || !ReferenceEquals(a1.Curve, b1.Curve)) continue;
                var (first, second) = a1.End == n && b1.Start == n ? (a1, b1) : b1.End == n && a1.Start == n ? (b1, a1) : (null, null); if (first is null || second is null) continue;
                var turn = first.Curve.To - first.Curve.From; var shift = double.Abs(first.To - second.From) < 1e-6 ? 0 : first.Curve is { Closed: true, Fixed: false } && double.Abs(first.To - turn - second.From) < 1e-6 ? turn : double.NaN;
                if (double.IsNaN(shift) || !first.Halves.ToHashSet().SetEquals(second.Halves)) continue;
                if (first.Start == second.End && first.Curve.Fixed) continue;
                arcs.Remove(first); arcs.Remove(second); arcs.Add(Make(first.Curve, first.From, second.To + shift, first.Start, second.End, first.On, first.Halves));
            }
            return arcs;
        }

        private (Arc Arc, bool Reversed, Half Half)[] Uses(int on, IEnumerable<Arc> arcs) => arcs.SelectMany(a => a.Halves.Where(h => h.On == on).Select(h =>
        {
            // The face lies to the left of its edge, seen from outside the material.
            var normal = carriers[on].Normal(a.At(0.4871)) * (h.Out ? 1 : -1); var into = carriers[on].Normal(a.At(0.4871)).Cross(a.Heading(0.4871)) * h.Side;
            return (a, normal.Cross(a.Heading(0.4871)).Dot(into) < 0, h);
        })).ToArray();

        private List<List<(Arc Arc, bool Reversed)>> Loops(int on, bool outward, IEnumerable<Arc> arcs)
        {
            var uses = Uses(on, arcs).Where(u => u.Half.Out == outward).Select(u => (u.Arc, u.Reversed)).ToList(); var loops = new List<List<(Arc, bool)>>();
            var from = uses.Where(u => !u.Arc.Ring).GroupBy(u => u.Reversed ? u.Arc.End : u.Arc.Start).ToDictionary(g => g.Key, g => g.ToList());
            loops.AddRange(uses.Where(u => u.Arc.Ring).Select(u => new List<(Arc, bool)> { u }));
            while (from.Values.FirstOrDefault(l => l.Count > 0) is { } some)
            {
                var use = some[0]; var first = use.Reversed ? use.Arc.End : use.Arc.Start; var loop = new List<(Arc, bool)>();
                while (true)
                {
                    loop.Add(use); from[use.Reversed ? use.Arc.End : use.Arc.Start].Remove(use); var node = use.Reversed ? use.Arc.Start : use.Arc.End;
                    if (node == first && Next(node, use) is null) break;
                    if (Next(node, use) is not { } next) throw new Refusal("region-open", $"The boundary does not close at {At(nodes[node])}.");
                    if (node == first && Turn(node, use, loop[0]) <= Turn(node, use, next)) break;
                    use = next;
                }
                loops.Add(loop);
            }
            return loops;

            (Arc Arc, bool Reversed)? Next(int node, (Arc Arc, bool Reversed) came) => from.TryGetValue(node, out var list) && list.Count > 0 ? list.MinBy(o => Turn(node, came, o)) : null;
            // How far clockwise the next edge is from the way back. The face fills that angle.
            double Turn(int node, (Arc Arc, bool Reversed) came, (Arc Arc, bool Reversed) goes)
            {
                var p = nodes[node]; var length = double.Min((came.Arc.To - came.Arc.From) * came.Arc.Curve.Speed, (goes.Arc.To - goes.Arc.From) * goes.Arc.Curve.Speed); var step = double.Min(length * 0.05, small * 0.02);
                var c = carriers[on]; var n = c.Normal(p) * (outward ? 1 : -1); var back = Way(came, true); var ahead = Way(goes, false);
                // An apex has no normal. Round it the edges go by their angle about the axis.
                if (c.Kind == CarrierKind.Cone && (p - c.Origin).Length < 2e-6) { n = c.Axis * (outward ? -1 : 1); back -= c.Axis * back.Dot(c.Axis); ahead -= c.Axis * ahead.Dot(c.Axis); }
                var angle = double.Atan2(back.Cross(ahead).Dot(n), back.Dot(ahead)); angle = -angle; return angle <= 1e-9 ? angle + double.Tau : angle;
                Vector3D Way((Arc Arc, bool Reversed) u, bool end) { var d = step / u.Arc.Curve.Speed; var t = u.Reversed == end ? u.Arc.From + d : u.Arc.To - d; return u.Arc.Curve.At(t) - p; }
            }
        }

        private const int Samples = 24;

        private static IEnumerable<Point3D> Sampled(List<(Arc Arc, bool Reversed)> loop) => loop.SelectMany(u => Enumerable.Range(0, Samples).Select(i => u.Arc.At(u.Reversed ? 1 - (i + 0.5) / Samples : (i + 0.5) / Samples)));

        /// <summary>Whether every loop is a whole circle about the axis, in one piece or more, so that the faces are bands and caps.</summary>
        private bool Banded(int on, List<Arc> arcs, out Vector3D axis, out List<(List<(Arc Arc, bool Reversed)> Loop, bool Out)> rings)
        {
            rings = []; var c = carriers[on]; axis = c.Kind == CarrierKind.Sphere ? default : c.Axis;
            foreach (var a in arcs.Where(a => a.Halves.Any(h => h.On == on)))
            {
                if (a.Curve.Geometry.Circle3 is not { } circle) return false;
                var n = circle.Normal.ToVector(); if (axis.Length == 0) axis = n;
                var v = circle.Center - c.Origin; if (n.Cross(axis).Length > 1e-9 || (v - axis * v.Dot(axis)).Length > 1e-7) return false;
            }
            foreach (var outward in new[] { true, false }) foreach (var loop in Loops(on, outward, arcs))
            {
                if (double.Abs(loop.Sum(u => u.Arc.To - u.Arc.From) - double.Tau) > 1e-6) return false;
                rings.Add((loop, outward));
            }
            return true;
        }

        private bool Charted(int on, List<Arc> arcs)
        {
            // A ring without an edge has no face that can be written, so it is split like the others.
            try { if (Banded(on, arcs, out _, out var rings)) return rings.Count > 0 || carriers[on].Kind != CarrierKind.Torus; foreach (var outward in (ReadOnlySpan<bool>)[true, false]) if (Loops(on, outward, arcs) is { Count: > 0 } loops && Patches(on, outward, loops) is null) return false; }
            catch (Refusal) { return false; }
            return true;
        }

        /// <summary>
        /// Axes for the chart of a sphere that leave it, on both ends, where it is no boundary: through an opening, or through two that lie more
        /// or less opposite. Or where only great circles meet, as at the tips of a slice. With such an axis a sphere is laid out like a cylinder.
        /// </summary>
        private IEnumerable<Vector3D> Poles(int on, Arc[] rims)
        {
            var c = carriers[on]; Vector3D Way(Point3D p) => Carrier.Unit(p - c.Origin);
            var points = rims.SelectMany(a => Enumerable.Range(0, 96).Select(i => Way(a.At((i + 0.5) / 96)))).ToArray(); var ways = new List<Vector3D>();
            foreach (var n in rims.Select(a => a.Curve.Geometry.Circle3).OfType<Circle3Curve>().Select(r => (r.Center - c.Origin).Length > 1e-6 ? Way(r.Center) : r.Normal.ToVector()))
                if (ways.Count < 40 && !ways.Any(w => (w - n).Length < 1e-6)) { ways.Add(n); ways.Add(n * -1); }
            Vector3D? best = null; var margin = 0.1;
            for (var i = 0; i < ways.Count; i++) for (var j = 0; j < i; j++)
            {
                if ((ways[i] - ways[j]).Length < 0.5) continue; var z = Carrier.Unit(ways[i] - ways[j]);
                var near = points.Select(p => double.Min((p - z).Length, (p + z).Length)).DefaultIfEmpty(0).Min(); if (near <= margin + 1e-9) continue;
                if (Bounding(on, c.Origin + z * c.R, near * c.R * 1e-4) != 0 || Bounding(on, c.Origin - z * c.R, near * c.R * 1e-4) != 0) continue;
                (best, margin) = (z, near);
            }
            if (best is { } through) yield return through;
            var ends = rims.Where(a => !a.Ring).SelectMany(a => new[] { a.Start, a.End }).Distinct().ToArray();
            foreach (var tip in ends)
            {
                var z = Way(nodes[tip]); if (ends.FirstOrDefault(e => (Way(nodes[e]) + z).Length < 1e-7, -1) is not (>= 0 and var other) || other < tip) continue;
                if (rims.All(a => a.Start == tip || a.End == tip || a.Start == other || a.End == other ? a.Curve.Geometry.Circle3 is { } great && (great.Center - c.Origin).Length < 1e-7
                    : Enumerable.Range(0, 96).All(i => Way(a.At((i + 0.5) / 96)) is var p && (p - z).Length > 0.1 && (p + z).Length > 0.1))) yield return z;
            }
        }

        /// <summary>Ways to split a surface into charts by planes, away from the nodes that are there, those with the fewest first.</summary>
        private IEnumerable<(Carrier[] Planes, Vector3D? Pole)> Cuts(int on, List<Arc> arcs)
        {
            var c = carriers[on]; var mine = arcs.Where(a => a.Halves.Any(h => h.On == on)).ToArray(); var points = mine.SelectMany(a => a.Ring ? [] : new[] { nodes[a.Start], nodes[a.End] }).ToArray();
            Carrier Through(Vector3D n) => new(CarrierKind.Plane, c.Origin, Carrier.Unit(n), 0, 0, c.Name);
            if (c.Kind == CarrierKind.Sphere)
            {
                foreach (var pole in Poles(on, mine))
                {
                    yield return ([], pole);
                    // The faces may be lopsided, so the plane that is clearest of the corners is not always the one that halves them.
                    foreach (var n in Turns(pole).Take(1).Concat(Enumerable.Range(0, 8).Select(i => Around(pole, i * double.Pi / 8 + 0.21)))) yield return ([Through(n)], pole);
                    var first = Turns(pole).First(); yield return ([Through(first), Through(pole.Cross(first))], pole);
                }
                // Three planes at right angles leave eight patches, each well inside a chart of its own.
                var best = Enumerable.Range(0, 24).Select(i => { var (s, t) = double.SinCos(0.37 + i * 0.21); var (p, q) = double.SinCos(0.29 + i * 0.13); var z = new Vector3D(p * t, p * s, q); var x = Carrier.Unit(new Vector3D(q * t, q * s, -p)); return new[] { z, x, z.Cross(x) }; })
                    .MaxBy(f => f.Min(n => points.Select(p => double.Abs((p - c.Origin).Dot(n))).DefaultIfEmpty(c.R).Min()))!;
                yield return (best.Select(Through).ToArray(), null); yield break;
            }
            var turn = Turns(c.Axis).First();
            if (c.Kind == CarrierKind.Torus) yield return ([Through(c.Axis)], null);
            yield return ([Through(turn)], null);
            if (c.Kind == CarrierKind.Torus) yield return ([Through(turn), Through(c.Axis)], null);
            // Past the apex the angle jumps, and from a half cone it could go either way round. A quarter leaves no doubt.
            if (c.Kind == CarrierKind.Cone) yield return ([Through(turn), Through(c.Axis.Cross(turn))], null);

            Vector3D Around(Vector3D axis, double u) { var a = Carrier.Across(axis); return axis.Cross(a) * double.Cos(u) - a * double.Sin(u); }
            IEnumerable<Vector3D> Turns(Vector3D axis)
            {
                // Corners on the axis lie on every plane through it.
                var off = points.Select(p => p - c.Origin).Where(v => (v - axis * v.Dot(axis)).Length > 1e-6).ToArray();
                return Enumerable.Range(0, 48).Select(i => Around(axis, i * double.Pi / 48 + 0.011))
                    .OrderByDescending(n => off.Select(v => double.Min(double.Abs(v.Dot(n)), c.Kind == CarrierKind.Cone ? double.Abs(v.Dot(axis.Cross(n))) : double.MaxValue)).DefaultIfEmpty(1).Min());
            }
        }

        private IEnumerable<BoundaryComposeFace> Faces(int on, List<Arc> arcs)
        {
            var c = carriers[on]; var faces = new List<BoundaryComposeFace>(); var mine = arcs.Where(a => a.Halves.Any(h => h.On == on)).ToList();
            if (c.Kind != CarrierKind.Plane && Banded(on, mine, out var axis, out var bands)) return Bands(on, bands, axis);
            foreach (var outward in (ReadOnlySpan<bool>)[true, false])
            {
                var loops = Loops(on, outward, mine); if (loops.Count == 0) continue;
                foreach (var (outer, holes, frame, reference) in Patches(on, outward, loops) ?? throw new Refusal("region-chart", $"The faces on '{c.Name}' cannot be laid out."))
                    faces.Add(new(c.Name, c.Name, c.Geometry(frame, reference, centre, reach), [], Trim(outer), !outward) { InnerTrims = holes.Select(Trim).ToArray() });
            }
            return faces;
        }

        private static BoundaryUse[] Trim(List<(Arc Arc, bool Reversed)> loop) => loop.Select(u => new BoundaryUse(u.Arc.Edge, u.Reversed)).ToArray();

        private IEnumerable<BoundaryComposeFace> Bands(int on, List<(List<(Arc Arc, bool Reversed)> Loop, bool Out)> loops, Vector3D axis)
        {
            var c = carriers[on]; var reference = Carrier.Across(axis.Length == 0 ? new(0, 0, 1) : axis);
            if (loops.Count == 0)
            {
                // No edge at all: the whole surface, or nothing of it.
                if (c.Kind is not (CarrierKind.Sphere or CarrierKind.Torus)) yield break;
                var up = c.Kind == CarrierKind.Sphere ? new(0, 0, 1) : axis; var side = up.Cross(reference);
                // Other surfaces may touch it, or run through a point that is chosen badly. The clearest of several is used.
                var (p, clear) = Enumerable.Range(0, 60).Select(i =>
                {
                    var (s, t) = double.SinCos(0.4 + i * 2.39996); var (q, r) = double.SinCos(0.7 + i * 1.71); var radial = reference * t + side * s;
                    var at = c.Kind == CarrierKind.Sphere ? c.Origin + (radial * r + up * q) * c.R : c.Origin + radial * (c.R + c.S * r) + up * (c.S * q);
                    return (at, carriers.Where((_, k) => k != on).Select(o => double.Abs(o.Value(at))).DefaultIfEmpty(1).Min());
                }).MaxBy(x => x.Item2);
                if (clear > 1e-9 && Bounding(on, p, double.Min(clear, small) * 0.3) is var b and not 0) yield return new(c.Name, c.Name, c.Geometry(up, reference, centre, reach), [], ReverseSurface: b < 0);
                yield break;
            }
            // Along the meridian, from one end or round the tube.
            double Station(Arc a) { var m = a.At(0) - c.Origin; var h = m.Dot(axis); return c.Kind == CarrierKind.Torus ? double.Atan2(h, (m - axis * h).Length - c.R) : h; }
            var rings = loops.Select(l =>
            {
                var u = l.Loop[0]; var m = u.Arc.At(0.4871); var into = c.Normal(m).Cross(u.Arc.Heading(0.4871)) * (l.Out == u.Reversed ? -1 : 1); var s = Station(u.Arc);
                var radial = m - c.Origin; radial -= axis * radial.Dot(axis); var up = c.Kind == CarrierKind.Torus ? axis * double.Cos(s) - Carrier.Unit(radial) * double.Sin(s) : axis;
                return (Trim: Trim(l.Loop), l.Out, Station: s, Up: into.Dot(up) > 0);
            }).OrderBy(r => r.Station).ThenBy(r => r.Up).ToList();
            var used = new HashSet<int>();
            for (var i = 0; i < rings.Count; i++)
            {
                if (!rings[i].Up) continue;
                var j = i + 1; if (j == rings.Count && c.Kind == CarrierKind.Torus) j = 0;
                var use = rings[i].Trim;
                if (j < rings.Count)
                {
                    if (rings[j].Up || rings[j].Out != rings[i].Out) throw new Refusal("region-open", $"The boundary on '{c.Name}' does not close.");
                    used.Add(j); yield return new(c.Name, c.Name, c.Geometry(axis, reference, centre, reach), [], use, !rings[i].Out, SecondTrim: rings[j].Trim);
                }
                else yield return Cap(use, rings[i].Out, axis, 1);
            }
            for (var i = 0; i < rings.Count; i++) if (!rings[i].Up && !used.Contains(i)) yield return Cap(rings[i].Trim, rings[i].Out, axis, -1);

            BoundaryComposeFace Cap(BoundaryUse[] use, bool outward, Vector3D along, int way)
            {
                // The pole or the apex is on the side that is kept.
                if (c.Kind is not (CarrierKind.Sphere or CarrierKind.Cone)) throw new Refusal("region-open", $"The boundary on '{c.Name}' does not close.");
                return new(c.Name, c.Name, c.Geometry(c.Kind == CarrierKind.Sphere ? along * way : c.Axis, reference, centre, reach), [], use, !outward);
            }
        }

        /// <summary>
        /// Sorts loops into faces in one chart, or gives null when a face goes round the surface or has a pole in it.
        /// </summary>
        private List<(List<(Arc, bool)> Outer, List<List<(Arc, bool)>> Holes, Vector3D Frame, Vector3D Reference)>? Patches(int on, bool outward, List<List<(Arc Arc, bool Reversed)>> loops)
        {
            var c = carriers[on]; if (c.Kind != CarrierKind.Sphere) return Sort(loops, c.Axis, null);
            if (poles.GetValueOrDefault(on) is { } pole)
            {
                // An edge may end in a pole, and may not run through it.
                bool Through(Arc a, Vector3D z) => Enumerable.Range(0, 97).Any(i => (a.At(i / 96d) - (c.Origin + z * c.R)).Length < 0.05 * c.R) && (a.Ring || (nodes[a.Start] - (c.Origin + z * c.R)).Length > 1e-6 && (nodes[a.End] - (c.Origin + z * c.R)).Length > 1e-6);
                return loops.SelectMany(l => l).Any(u => Through(u.Arc, pole) || Through(u.Arc, pole * -1)) ? null : Sort(loops, pole, null);
            }
            // Every loop of a sphere has to lie well within half of it, and then its pole is a quarter turn away.
            var faces = new List<(List<(Arc, bool)>, List<List<(Arc, bool)>>, Vector3D, Vector3D)>(); var left = loops.ToList();
            for (var next = 0; left.Count > 0; next++)
            {
                // An opening is laid out with the loop around it, which may come later.
                if (next == left.Count) return null;
                var some = left[next]; var points = Sampled(some).Select(p => Carrier.Unit(p - c.Origin)).ToArray(); var sum = points.Aggregate(new Vector3D(0, 0, 0), (s, p) => s + p); if (sum.Length < 1e-6 * points.Length) continue;
                var middle = Carrier.Unit(sum); if (points.Min(p => p.Dot(middle)) < 0.15) continue;
                // Loops of one face lie near each other, and the one around them all runs the way that keeps the near side.
                var mates = left.Where(l => Sampled(l).All(p => Carrier.Unit(p - c.Origin).Dot(middle) > 0.15)).ToList();
                if (Sort(mates, Carrier.Across(middle), middle) is not { Count: > 0 } sorted) continue;
                faces.AddRange(sorted); left.RemoveAll(l => sorted.Any(s => ReferenceEquals(s.Item1, l) || s.Item2.Any(h => ReferenceEquals(h, l)))); next = -1;
            }
            return faces;

            List<(List<(Arc, bool)>, List<List<(Arc, bool)>>, Vector3D, Vector3D)>? Sort(List<List<(Arc Arc, bool Reversed)>> of, Vector3D z, Vector3D? towards)
            {
                var x = towards ?? Carrier.Across(z); var y = z.Cross(x); var tube = c.Kind == CarrierKind.Torus; var flat = c.Kind == CarrierKind.Plane;
                var laid = new List<(List<(Arc, bool)> Loop, (double U, double V)[] Polygon, double Area)>();
                foreach (var loop in of)
                {
                    var polygon = new List<(double U, double V)>(); foreach (var p in Sampled(loop)) { var at = Chart(p); if (polygon.Count > 0 && !flat) at = (Near(at.U, polygon[^1].U), tube ? Near(at.V, polygon[^1].V) : at.V); polygon.Add(at); }
                    if (!flat)
                    {
                        // Past an apex or a pole the angle jumps. Close to half a turn it is not known which way.
                        for (var i = 0; i < polygon.Count; i++) if (double.Abs(double.Ieee754Remainder(polygon[(i + 1) % polygon.Count].U - polygon[i].U, double.Tau)) > 0.8 * double.Pi) return null;
                        // Back at its start it has to be where it began.
                        if (double.Abs(Near(polygon[0].U, polygon[^1].U) - polygon[0].U) > 1e-6 || tube && double.Abs(Near(polygon[0].V, polygon[^1].V) - polygon[0].V) > 1e-6) return null;
                        if (polygon.Max(p => p.U) - polygon.Min(p => p.U) > (c.Kind == CarrierKind.Sphere ? 1.25 : 1.9) * double.Pi || tube && polygon.Max(p => p.V) - polygon.Min(p => p.V) > 1.9 * double.Pi) return null;
                    }
                    var area = 0d; for (var i = 0; i < polygon.Count; i++) { var (a, b) = (polygon[i], polygon[(i + 1) % polygon.Count]); area += a.U * b.V - b.U * a.V; }
                    // u to v has the normal of the surface for all of them except a cone and a cylinder drawn against their axis, which are not made here.
                    laid.Add((loop, polygon.ToArray(), area * (outward ? 1 : -1)));
                }
                var outers = laid.Where(l => l.Area > 0).OrderBy(l => l.Area).Select(l => (l.Loop, l.Polygon, Holes: new List<List<(Arc, bool)>>())).ToList();
                foreach (var hole in laid.Where(l => l.Area <= 0))
                {
                    var host = outers.FirstOrDefault(o => Contains(o.Polygon, hole.Polygon)); if (host.Holes is not null) host.Holes.Add(hole.Loop); else if (towards is null) return null;
                }
                return outers.Select(o =>
                {
                    if (flat || towards is not null) return (o.Loop, o.Holes, z, x);
                    var mid = (o.Polygon.Min(p => p.U) + o.Polygon.Max(p => p.U)) / 2; return (o.Loop, o.Holes, z, x * double.Cos(mid) + y * double.Sin(mid));
                }).ToList();

                (double U, double V) Chart(Point3D p)
                {
                    var v = p - c.Origin; var h = v.Dot(z); if (flat) return (v.Dot(x), v.Dot(y)); var u = double.Atan2(v.Dot(y), v.Dot(x)); if (!tube) return (u, h);
                    return (u, double.Atan2(h, (v - z * h).Length - c.R));
                }
                static double Near(double angle, double to) => angle + double.Tau * double.Round((to - angle) / double.Tau);
                bool Contains((double U, double V)[] outer, (double U, double V)[] inner)
                {
                    var centre = (U: outer.Average(p => p.U), V: outer.Average(p => p.V)); var q = inner[0]; if (!flat) q = (Near(q.U, centre.U), tube ? Near(q.V, centre.V) : q.V);
                    var within = false; for (int i = 0, j = outer.Length - 1; i < outer.Length; j = i++) if (outer[i].V > q.V != outer[j].V > q.V && q.U < (outer[j].U - outer[i].U) * (q.V - outer[i].V) / (outer[j].V - outer[i].V) + outer[i].U) within = !within;
                    return within;
                }
            }
        }
    }
}
