using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>
/// A Profile as a volume of a region: drawn out along its normal, or turned once about an axis in its plane. A volume with recesses is
/// no intersection of half spaces, so it answers by itself whether a point is inside. Its surfaces are the same planes, cylinders,
/// cones, spheres and tori as those of the other volumes.
/// </summary>
internal static class RegionSweep
{
    /// <summary>The outline of a profile as pieces that never turn back in y, so that a point is judged by counting crossings.</summary>
    private sealed class Outline
    {
        private readonly List<(double X0, double Y0, double X1, double Y1, double Cx, double Cy, double R, int Bulge)> pieces = []; private readonly List<int> of = [];

        /// <summary>The nearest curves, by their order in the profile, and how far they are. Next to a corner there are two.</summary>
        internal (IReadOnlyList<int> Curves, double Distance) Nearest(double x, double y)
        {
            var best = double.MaxValue; var far = new double[pieces.Count];
            for (var i = 0; i < pieces.Count; i++)
            {
                var p = pieces[i]; var ends = double.Min(double.Hypot(x - p.X0, y - p.Y0), double.Hypot(x - p.X1, y - p.Y1));
                if (p.R == 0) { var (dx, dy) = (p.X1 - p.X0, p.Y1 - p.Y0); var t = double.Clamp(((x - p.X0) * dx + (y - p.Y0) * dy) / (dx * dx + dy * dy), 0, 1); far[i] = double.Hypot(x - p.X0 - t * dx, y - p.Y0 - t * dy); }
                else
                {
                    // A piece never turns back in y, so its foot lies on it when the foot is on its side and between its ends in y.
                    var d = double.Hypot(x - p.Cx, y - p.Cy); var fy = p.Cy + (y - p.Cy) / d * p.R; var on = d > 1e-12 && double.Sign(x - p.Cx) * p.Bulge >= 0 && fy >= double.Min(p.Y0, p.Y1) && fy <= double.Max(p.Y0, p.Y1);
                    far[i] = on ? double.Abs(d - p.R) : ends;
                }
                best = double.Min(best, far[i]);
            }
            return (Enumerable.Range(0, pieces.Count).Where(i => far[i] < best + 1e-9).Select(i => of[i]).Distinct().ToArray(), best);
        }

        internal Outline(IEnumerable<IReadOnlyList<LineArcProfileCurve2D>> loops)
        {
            var curve = 0;
            foreach (var loop in loops)
            {
                // Neighbours share their corner to the last bit. Otherwise a ray through it might count it twice or not at all.
                var starts = loop.Select(c => Ends(c).Start).ToArray();
                for (var i = 0; i < loop.Count; i++)
                {
                    var (p, q) = (starts[i], starts[(i + 1) % loop.Count]);
                    if (loop[i] is LineArcLineSegment2D) { pieces.Add((p.X, p.Y, q.X, q.Y, 0, 0, 0, 0)); of.Add(curve++); continue; }
                    var (c, r, from, sweep) = loop[i] switch
                    {
                        LineArcCircularArc2D a => (a.Center, a.Radius, a.StartAngleRadians, a.SweepAngleRadians),
                        LineArcFullCircle2D f => (f.Center, f.Radius, 0d, double.Tau),
                        _ => throw new NotSupportedException($"A volume of a region is made of lines and arcs, and '{loop[i].GetType().Name}' is neither."),
                    };
                    if (loop[i] is LineArcFullCircle2D) p = q = (c.X + r, c.Y);
                    var turns = new List<double>();
                    for (var k = -9; k <= 9; k++) { var t = (double.Pi / 2 + k * double.Pi - from) / sweep; if (t > 1e-12 && t < 1 - 1e-12) turns.Add(t); }
                    turns.Sort(); turns.Add(1); var (at, last) = (p, 0d);
                    foreach (var t in turns)
                    {
                        var next = t == 1 ? q : (c.X + r * double.Cos(from + sweep * t), c.Y + r * double.Sin(from + sweep * t));
                        pieces.Add((at.X, at.Y, next.Item1, next.Item2, c.X, c.Y, r, double.Cos(from + sweep * (last + t) / 2) > 0 ? 1 : -1)); of.Add(curve); (at, last) = (next, t);
                    }
                    curve++;
                }
            }
        }

        internal bool Contains(double x, double y)
        {
            var inside = false;
            foreach (var p in pieces)
            {
                if (p.Y0 > y == p.Y1 > y) continue;
                var at = p.R == 0 ? p.X0 + (p.X1 - p.X0) * ((y - p.Y0) / (p.Y1 - p.Y0)) : p.Cx + p.Bulge * double.Sqrt(double.Max(0, p.R * p.R - (y - p.Cy) * (y - p.Cy)));
                if (at > x) inside = !inside;
            }
            return inside;
        }
    }

    private static ((double X, double Y) Start, (double X, double Y) End) Ends(LineArcProfileCurve2D c) => c switch
    {
        LineArcLineSegment2D l => (l.Start, l.End),
        LineArcCircularArc2D a => ((a.Center.X + a.Radius * double.Cos(a.StartAngleRadians), a.Center.Y + a.Radius * double.Sin(a.StartAngleRadians)),
            (a.Center.X + a.Radius * double.Cos(a.StartAngleRadians + a.SweepAngleRadians), a.Center.Y + a.Radius * double.Sin(a.StartAngleRadians + a.SweepAngleRadians))),
        LineArcFullCircle2D f => ((f.Center.X + f.Radius, f.Center.Y), (f.Center.X + f.Radius, f.Center.Y)),
        _ => throw new NotSupportedException("A volume of a region is made of lines and circular arcs."),
    };

    private static (double X, double Y)[] Extremes(ResolvedProfile2D profile) => profile.Loops.SelectMany(l => l.Segments).SelectMany(s => s.Geometry switch
    {
        LineArcCircularArc2D a => Enumerable.Range(0, 33).Select(i => a.StartAngleRadians + a.SweepAngleRadians * i / 32).Select(t => (a.Center.X + a.Radius * 1.01 * double.Cos(t), a.Center.Y + a.Radius * 1.01 * double.Sin(t))),
        LineArcFullCircle2D f => [(f.Center.X - f.Radius, f.Center.Y - f.Radius), (f.Center.X + f.Radius, f.Center.Y + f.Radius)],
        var other => [Ends(other).Start, Ends(other).End],
    }).ToArray();

    internal static RegionNode.Guide Extrude(string name, ResolvedProfile2D profile, double from, double to, Vector3D shift, double round = 0)
    {
        var frame = profile.EffectiveConstructionPlane; var (x, y, z) = (frame.AxisX.ToVector(), frame.AxisY.ToVector(), frame.AxisZ.ToVector()); var origin = frame.Origin + shift;
        Point3D World(double u, double v, double w = 0) => origin + x * u + y * v + z * w;
        var sides = new List<(Carrier, int)>
        {
            (new(CarrierKind.Plane, World(0, 0, from), -z, 0, 0, name + ".Start"), 1), (new(CarrierKind.Plane, World(0, 0, to), z, 0, 0, name + ".End"), 1),
        };
        foreach (var segment in profile.Loops.SelectMany(l => l.Segments))
        {
            var label = name + "." + segment.Name;
            if (segment.Geometry is LineArcLineSegment2D l) { var (dx, dy) = (l.End.X - l.Start.X, l.End.Y - l.Start.Y); sides.Add((new(CarrierKind.Plane, World(l.Start.X, l.Start.Y), Carrier.Unit(x * dy - y * dx), 0, 0, label), 1)); }
            else { var (c, r) = Round(segment.Geometry); sides.Add((new(CarrierKind.Cylinder, World(c.X, c.Y), z, r, 0, label), 1)); }
        }
        var outline = new Outline(profile.Loops.Select(l => (IReadOnlyList<LineArcProfileCurve2D>)l.Segments.Select(s => s.Geometry).ToArray()));
        if (round > 0) Rim();
        var points = Extremes(profile); var (lowX, highX, lowY, highY) = (points.Min(p => p.X), points.Max(p => p.X), points.Min(p => p.Y), points.Max(p => p.Y));
        return new(name, sides, [(World((lowX + highX) / 2, (lowY + highY) / 2, (from + to) / 2), double.Hypot(double.Hypot(highX - lowX, highY - lowY), to - from) / 2)])
        {
            Within = p =>
            {
                var v = p - origin; var (s, t, w) = (v.Dot(x), v.Dot(y), v.Dot(z)); if (w <= from || w >= to || !outline.Contains(s, t)) return false;
                var deep = round - double.Min(w - from, to - w); return deep <= 0 || Rounded(s, t, deep);
            },
            Beside = (p, outside) =>
            {
                var v = p - origin; var (s, t, w) = (v.Dot(x), v.Dot(y), v.Dot(z)); var within = outline.Contains(s, t); if (!outside && (!within || w <= from || w >= to)) return [];
                var (curves, _) = outline.Nearest(s, t); var near = new List<int>(); if (outside ? w < from : w - from < to - w) near.Add(0); if (outside ? w > to : to - w <= w - from) near.Add(1);
                if (!outside || !within) near.AddRange(curves.Select(c => c + 2)); return near;
            },
        };

        // Within the round of an end the outline draws in, as a ball that rolls round the rim leaves it.
        bool Rounded(double s, double t, double deep) => outline.Nearest(s, t).Distance is var d && (d >= round || (round - d) * (round - d) + deep * deep < round * round);

        void Rim()
        {
            if (2 * round > to - from + 1e-9) throw new NotSupportedException($"The rounds of both ends take more than the whole height of '{name}'. The largest is half of it.");
            foreach (var (loop, segments) in profile.Loops.Select(l => (l, l.Segments)))
                for (var i = 0; i < segments.Count; i++)
                {
                    var g = segments[i].Geometry; var (a, b) = (Ends(g).Start, Ends(g).End); var middle = g switch { LineArcCircularArc2D m => (m.Center.X + m.Radius * double.Cos(m.StartAngleRadians + m.SweepAngleRadians / 2), m.Center.Y + m.Radius * double.Sin(m.StartAngleRadians + m.SweepAngleRadians / 2)), LineArcFullCircle2D => a, _ => ((a.X + b.X) / 2, (a.Y + b.Y) / 2) };
                    foreach (var w in new[] { from + round, to - round })
                    {
                        if (g is LineArcLineSegment2D)
                        {
                            var length = double.Hypot(b.X - a.X, b.Y - a.Y); var (nx, ny) = ((a.Y - b.Y) / length, (b.X - a.X) / length); if (!outline.Contains(middle.Item1 + nx * 1e-6, middle.Item2 + ny * 1e-6)) (nx, ny) = (-nx, -ny);
                            sides.Add((new(CarrierKind.Cylinder, World(a.X + nx * round, a.Y + ny * round, w), Carrier.Unit(x * (b.X - a.X) + y * (b.Y - a.Y)), round, 0, name + "." + segments[i].Name + "Round"), 1)); continue;
                        }
                        var (c, r) = Round(g); var bulges = outline.Contains(middle.Item1 + (c.X - middle.Item1) * 1e-6, middle.Item2 + (c.Y - middle.Item2) * 1e-6); var major = bulges ? r - round : r + round;
                        if (major < -1e-9 || major > 1e-9 && major < round) throw new NotSupportedException($"A round of {FormattableString.Invariant($"{round:0.###}")} mm is too large for the corner '{segments[i].Name}' of '{name}'.");
                        sides.Add((major < 1e-9 ? new(CarrierKind.Sphere, World(c.X, c.Y, w), default, round, 0, name + "." + segments[i].Name + "Round") : new(CarrierKind.Torus, World(c.X, c.Y, w), z, major, round, name + "." + segments[i].Name + "Round"), 1));
                    }
                    // Round a sharp inside corner the ball would turn on the spot.
                    var other = segments[(i + 1) % segments.Count].Geometry; if (segments.Count == 1) continue;
                    var (inX, inY) = Heading(g, true); var (outX, outY) = Heading(other, false); var turn = inX * outY - inY * outX; if (double.Abs(turn) < 1e-7) continue;
                    var (px, py) = (b.X + (outX - inX) * 1e-6, b.Y + (outY - inY) * 1e-6); if (!outline.Contains(px, py)) throw new NotSupportedException($"'{name}' has a sharp inside corner at the end of '{segments[i].Name}'. Round it in the Profile, and the ends can be rounded.");
                }
        }
        static (double X, double Y) Heading(LineArcProfileCurve2D c, bool end)
        {
            if (c is LineArcLineSegment2D l) { var d = double.Hypot(l.End.X - l.Start.X, l.End.Y - l.Start.Y); return ((l.End.X - l.Start.X) / d, (l.End.Y - l.Start.Y) / d); }
            if (c is not LineArcCircularArc2D a) return (0, 0); var at = a.StartAngleRadians + (end ? a.SweepAngleRadians : 0); var way = double.Sign(a.SweepAngleRadians); return (-double.Sin(at) * way, double.Cos(at) * way);
        }
    }

    /// <summary>Null, with the reason, when the axis is not in the plane of the profile or cuts through it.</summary>
    internal static RegionNode.Guide? Revolve(string name, ResolvedProfile2D profile, Point3D about, Vector3D axis, Vector3D shift, out string? why)
    {
        why = null; var frame = profile.EffectiveConstructionPlane; var normal = frame.AxisZ.ToVector();
        if (double.Abs(axis.Dot(normal)) > 1e-9 || double.Abs((about - frame.Origin).Dot(normal)) > 1e-7) { why = "The axis must lie in the plane of the Profile."; return null; }
        // Distance from the axis and station along it, with the profile on the positive side.
        var radial = normal.Cross(axis); (double R, double H) Turned((double X, double Y) p) { var v = frame.ToWorld(p) - about; return (v.Dot(radial), v.Dot(axis)); }
        var extremes = Extremes(profile).Select(Turned).ToArray(); if (extremes.Sum(e => e.R) < 0) { radial = -radial; extremes = extremes.Select(e => (-e.R, e.H)).ToArray(); }
        if (profile.Loops.SelectMany(l => l.Segments).Any(s => { var (a, b) = Ends(s.Geometry); return Turned(a).R < -1e-7 || Turned(b).R < -1e-7; })) { why = "The Profile must lie on one side of the axis."; return null; }
        var origin = about + shift; var handed = Turned((1, 0)) is var i && Turned((0, 1)) is var j && Turned((0, 0)) is var o && (i.R - o.R) * (j.H - o.H) - (i.H - o.H) * (j.R - o.R) > 0;
        var turned = profile.Loops.Select(l => l.Segments.Select(s => (s.Name, Geometry: Turn(s.Geometry))).ToArray()).ToArray(); var sides = new List<(Carrier, int)>(); var side = new List<int>();
        foreach (var (label, geometry) in turned.SelectMany(l => l))
        {
            Point3D At(double h) => origin + axis * h; var face = name + "." + label; side.Add(sides.Count);
            if (geometry is LineArcLineSegment2D l)
            {
                var ((r0, h0), (r1, h1)) = (l.Start, l.End); if (double.Abs(r0) < 1e-9 && double.Abs(r1) < 1e-9) { side[^1] = -1; continue; }
                if (double.Abs(h1 - h0) < 1e-9) sides.Add((new(CarrierKind.Plane, At(h0), axis, 0, 0, face), 1));
                else if (double.Abs(r1 - r0) < 1e-9) sides.Add((new(CarrierKind.Cylinder, origin, axis, r0, 0, face), 1));
                else { var slope = (r1 - r0) / (h1 - h0); sides.Add((new(CarrierKind.Cone, At(h0 - r0 / slope), slope > 0 ? axis : -axis, 0, double.Atan(double.Abs(slope)), face), 1)); }
            }
            else
            {
                var (c, r) = Round(geometry);
                sides.Add((double.Abs(c.X) < 1e-9 ? new(CarrierKind.Sphere, At(c.Y), default, r, 0, face) : new(CarrierKind.Torus, At(c.Y), axis, c.X, r, face), 1));
            }
        }
        var outline = new Outline(turned.Select(l => (IReadOnlyList<LineArcProfileCurve2D>)l.Select(s => s.Geometry).ToArray()));
        var (low, high, wide) = (extremes.Min(e => e.H), extremes.Max(e => e.H), extremes.Max(e => e.R));
        return new(name, sides, [(origin + axis * ((low + high) / 2), double.Hypot(wide, (high - low) / 2))])
        {
            Within = p => { var v = p - origin; var h = v.Dot(axis); return outline.Contains((v - axis * h).Length, h); },
            Beside = (p, outside) => { var v = p - origin; var h = v.Dot(axis); var r = (v - axis * h).Length; return outline.Contains(r, h) == outside ? [] : outline.Nearest(r, h).Curves.Select(c => side[c]).Where(c => c >= 0).ToArray(); },
        };

        LineArcProfileCurve2D Turn(LineArcProfileCurve2D c)
        {
            if (c is LineArcLineSegment2D line) { var (a, b) = (Turned(line.Start), Turned(line.End)); return new LineArcLineSegment2D((double.Max(0, a.R), a.H), (double.Max(0, b.R), b.H)); }
            var (centre, r) = Round(c); var m = Turned(centre); if (c is LineArcFullCircle2D) return new LineArcFullCircle2D((m.R, m.H), r);
            var arc = (LineArcCircularArc2D)c; var start = Turned(Ends(arc).Start); return new LineArcCircularArc2D((m.R, m.H), r, double.Atan2(start.H - m.H, start.R - m.R), handed ? arc.SweepAngleRadians : -arc.SweepAngleRadians);
        }
    }

    private static ((double X, double Y) Centre, double R) Round(LineArcProfileCurve2D c) => c switch
    {
        LineArcCircularArc2D a => (a.Center, a.Radius), LineArcFullCircle2D f => (f.Center, f.Radius),
        _ => throw new NotSupportedException("A volume of a region is made of lines and circular arcs."),
    };
}
