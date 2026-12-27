using System.Globalization;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>A Corner has one point, where its two legs would meet. A Follow has two, the ends of the stretch that the path keeps to.</summary>
internal sealed record Path3Step(string Name, Point3D At, Point3D? Until, double? RadiusMm);

/// <summary>One turn of a finished path. The straight comes before it.</summary>
/// <param name="RotateDegrees">From the plane of the bend before to the plane of this one, right-handed about the direction of travel.</param>
public sealed record Path3Bend(string Name, double StraightMm, double RotateDegrees, double AngleDegrees, double RadiusMm);

/// <summary>A path in millimetres, as <c>Path3 { from ... Corner ... Follow ... to }</c> states it, before its corners are rounded.</summary>
internal sealed record Path3Geometry(Point3D From, IReadOnlyList<Path3Step> Steps, Point3D To)
{
    private const double Tolerance = 1e-6;

    /// <summary>The form that a Template takes as an argument: <c>Path3(from: Point3(...), Nut: Corner(Point3(...), 4mm), to: Point3(...))</c>.</summary>
    internal string Write()
    {
        static string N(double value) => (Math.Round(value, 9) + 0.0).ToString("0.#########", CultureInfo.InvariantCulture) + "mm";
        static string P(Point3D p) => $"Point3({N(p.X)}, {N(p.Y)}, {N(p.Z)})";
        return $"Path3(from: {P(From)}, " + string.Concat(Steps.Select(s => s.Until is { } until ? $"{s.Name}: Follow({P(s.At)}, {P(until)}), " : $"{s.Name}: Corner({P(s.At)}{(s.RadiusMm is { } r ? ", " + N(r) : "")}), ")) + $"to: {P(To)})";
    }

    internal static Path3Geometry? Read(ExpressionSyntax? value)
    {
        if (value is not CallSyntax { Target: ReferenceSyntax { Name.Text: "Path3" }, Arguments: { Count: >= 2 } arguments }) return null;
        if (arguments[0].Name?.Text != "from" || arguments[^1].Name?.Text != "to" || Point(arguments[0].Value) is not { } from || Point(arguments[^1].Value) is not { } to) return null;
        var steps = new List<Path3Step>();
        foreach (var argument in arguments.Skip(1).SkipLast(1))
        {
            if (argument.Name is null || argument.Value is not CallSyntax { Target: ReferenceSyntax kind, Arguments: { Count: 1 or 2 } parts } || Point(parts[0].Value) is not { } at) return null;
            if (kind.Name.Text == "Follow" && parts.Count == 2 && Point(parts[1].Value) is { } until) steps.Add(new(argument.Name.Text, at, until, null));
            else if (kind.Name.Text == "Corner" && parts.Count == 1) steps.Add(new(argument.Name.Text, at, null, null));
            else if (kind.Name.Text == "Corner" && FirmamentSyntaxValues.TryMeasure(parts[1].Value, "mm", out var radius)) steps.Add(new(argument.Name.Text, at, null, radius));
            else return null;
        }
        return new(from, steps, to);

        static Point3D? Point(ExpressionSyntax e) => FirmamentSyntaxValues.Vector(e, "mm", out var v) && v.Length == 3 && v.All(double.IsFinite) ? new(v[0], v[1], v[2]) : null;
    }

    private IEnumerable<Point3D> Stated => Steps.SelectMany(s => s.Until is { } until ? new[] { s.At, until } : [s.At]).Append(To);

    /// <summary>The path in axes of its own: it starts at the origin, heads for its next point along +Z and first turns toward +X. Paths that are alike then read alike, wherever they lie.</summary>
    internal (Path3Geometry Local, Point3D Origin, Vector3D Z, Vector3D Y) InOwnAxes()
    {
        var z = Stated.Select(p => p - From).FirstOrDefault(d => d.Length > Tolerance);
        z = z.Length > 0 ? z / z.Length : new(0, 0, 1);
        Vector3D Aside(Vector3D d) => d - z * d.Dot(z);
        var x = Stated.Select(p => Aside(p - From)).FirstOrDefault(d => d.Length > Tolerance);
        if (x.Length == 0) x = Aside(new[] { new Vector3D(1, 0, 0), new Vector3D(0, 1, 0), new Vector3D(0, 0, 1) }.OrderBy(v => Math.Abs(v.Dot(z))).First());
        x /= x.Length; var y = z.Cross(x);
        Point3D L(Point3D p) { var d = p - From; return new(R(d.Dot(x)), R(d.Dot(y)), R(d.Dot(z))); }
        static double R(double v) => Math.Round(v, 9) + 0.0;
        return (new(L(From), Steps.Select(s => s with { At = L(s.At), Until = s.Until is { } u ? L(u) : null }).ToArray(), L(To)), From, z, y);
    }

    /// <summary>The path as straights and tangent arcs, or why it cannot be bent. A Follow's bends lie outside its stretch and end where it starts.</summary>
    /// <param name="bend">The centreline radius of a turn that states none.</param>
    internal IReadOnlyList<WireFormOperationAir>? Round(double? bend, out string? why)
    {
        why = null;
        var turns = new List<(string Name, Point3D At, double Radius)>(); var last = From;
        // Where a leg lies that a Follow names: from the end of its entry bend to the start of its exit bend.
        var follows = new Dictionary<int, string>();
        for (var i = 0; i < Steps.Count; i++)
        {
            var step = Steps[i];
            if ((step.RadiusMm ?? bend) is not { } radius) { why = $"'{step.Name}' needs a radius. Give the corner one, or the Sweep a bend."; return null; }
            if (radius <= Tolerance) { why = $"the bend radius at '{step.Name}' must be above zero."; return null; }
            if (step.Until is not { } until) { turns.Add((step.Name, step.At, radius)); last = step.At; continue; }
            if (i > 0 && Steps[i - 1].Until is not null) { why = $"'{Steps[i - 1].Name}' and '{step.Name}' follow two lines one after the other. Put a Corner between them, to say how the path gets across."; return null; }
            var along = until - step.At;
            if (along.Length <= Tolerance) { why = $"'{step.Name}' follows its line for no length."; return null; }
            along /= along.Length; var next = i + 1 < Steps.Count ? Steps[i + 1].At : To;
            if (Meet(last, step.At, along, radius, out var into) is { } early) { why = $"the path cannot turn onto '{step.Name}' before it starts: {early}"; return null; }
            if (Meet(next, until, -along, radius, out var outOf) is { } late) { why = $"the path cannot turn off '{step.Name}' after it ends: {late}"; return null; }
            if (into is { } first) turns.Add((step.Name + "Entry", first, radius));
            follows[turns.Count] = step.Name;
            if (outOf is { } second) turns.Add((step.Name + "Exit", second, radius));
            last = outOf ?? until;
        }

        var points = turns.Select(t => t.At).Prepend(From).Append(To).ToArray(); var names = turns.Select(t => t.Name).Prepend("from").Append("to").ToArray();
        var legs = new (Vector3D Direction, double Length)[points.Length - 1];
        for (var i = 0; i < legs.Length; i++)
        {
            var leg = points[i + 1] - points[i];
            if (leg.Length <= Tolerance) { why = $"'{names[i]}' and '{names[i + 1]}' are the same point."; return null; }
            legs[i] = (leg / leg.Length, leg.Length);
        }
        var angles = new double[points.Length]; var setbacks = new double[points.Length];
        for (var i = 1; i < points.Length - 1; i++)
        {
            Vector3D a = legs[i - 1].Direction, b = legs[i].Direction;
            angles[i] = Math.Atan2(a.Cross(b).Length, a.Dot(b));
            if (Math.PI - angles[i] < 1e-6) { why = $"the path turns straight back at '{names[i]}'."; return null; }
            // A corner on a straight line is no bend.
            if (angles[i] < 1e-9) angles[i] = 0;
            setbacks[i] = turns[i - 1].Radius * Math.Tan(angles[i] / 2);
        }
        for (var i = 0; i < legs.Length; i++)
            if (legs[i].Length - setbacks[i] - setbacks[i + 1] < -Tolerance)
            {
                why = FormattableString.Invariant($"from '{names[i]}' to '{names[i + 1]}' is {legs[i].Length:0.###} mm, and the bends there take {setbacks[i] + setbacks[i + 1]:0.###} mm of it. Move the corners apart or bend tighter.");
                return null;
            }

        // The seam keeps to one side of the wire: it turns with each bend and never twists.
        var firstTurn = Enumerable.Range(1, points.Length - 2).Where(i => angles[i] > 0).Select(i => legs[i - 1].Direction.Cross(legs[i].Direction)).FirstOrDefault();
        var up = firstTurn.Length > 0 ? firstTurn / firstTurn.Length : Square(legs[0].Direction);
        var state = new WireState(From, Direction3D.Create(legs[0].Direction), Direction3D.Create(up), 0); var operations = new List<WireFormOperationAir>(); var straight = 0;
        var pending = 0d; string? kept = null;
        for (var i = 0; i < legs.Length; i++)
        {
            pending += legs[i].Length - setbacks[i] - setbacks[i + 1]; kept ??= follows.GetValueOrDefault(i);
            if (i < legs.Length - 1 && angles[i + 1] == 0) continue;
            if (pending > Tolerance)
            {
                var output = state with { Position = state.Position + legs[i].Direction * pending, AccumulatedLengthMm = state.AccumulatedLengthMm + pending };
                operations.Add(new WireStraightAir(kept ?? "Straight" + ++straight, operations.Count + 1, pending, state, output)); state = output;
            }
            (pending, kept) = (0, null);
            if (i == legs.Length - 1) break;
            Vector3D a = legs[i].Direction, b = legs[i + 1].Direction, normal = a.Cross(b); normal /= normal.Length; var radius = turns[i].Radius; var angle = angles[i + 1];
            var radial = a.Cross(normal); var center = points[i + 1] - a * setbacks[i + 1] - radial * radius;
            var turned = WireFormAuthoring.Rotate(state.Up.ToVector(), normal, angle);
            var after = new WireState(points[i + 1] + b * setbacks[i + 1], Direction3D.Create(b), Direction3D.Create(turned), state.AccumulatedLengthMm + radius * angle);
            operations.Add(new WireBendAir(turns[i].Name, operations.Count + 1, radius, angle, "Path", Direction3D.Create(normal), center, Direction3D.Create(radial), state, after)); state = after;
        }
        return operations;

        static Vector3D Square(Vector3D d) { var v = new[] { new Vector3D(0, 0, 1), new Vector3D(0, 1, 0), new Vector3D(1, 0, 0) }.OrderBy(u => Math.Abs(u.Dot(d))).First(); v -= d * v.Dot(d); return v / v.Length; }
    }

    /// <summary>
    /// Where a leg from <paramref name="point"/> meets a line, so that the bend between them ends exactly at <paramref name="start"/>.
    /// Null, with no reason, when the point is on the line behind it and there is nothing to bend.
    /// </summary>
    private static string? Meet(Point3D point, Point3D start, Vector3D along, double radius, out Point3D? corner)
    {
        corner = null;
        var to = point - start; double x = to.Dot(along); var aside = to - along * x; var y = aside.Length;
        if (y <= Tolerance) return x < -Tolerance ? null : "the point before it lies on the line, past that end.";
        // In the plane of the point and the line, the arc is part of the circle that touches the line at its start.
        double dx = x, dy = y - radius, distance = Math.Sqrt(dx * dx + dy * dy);
        if (distance < radius - Tolerance) return FormattableString.Invariant($"the nearest point is too close for a bend of {radius:0.###} mm.");
        var turn = Math.Acos(Math.Min(1, radius / Math.Max(distance, radius))); double ux = dx / distance, uy = dy / distance;
        double tx = ux * Math.Cos(turn) - uy * Math.Sin(turn), ty = ux * Math.Sin(turn) + uy * Math.Cos(turn);
        // From the touching point round to the foot of the circle, the way the path travels.
        var angle = Math.Atan2(-tx, -ty); if (angle < 0) angle += 2 * Math.PI;
        if (angle > Math.PI - 1e-3) return "the path would have to turn back on itself. Put a Corner before it.";
        corner = start - along * (radius * Math.Tan(angle / 2)); return null;
    }

    internal static IReadOnlyList<Path3Bend> Bends(IReadOnlyList<WireFormOperationAir> operations, out double lastStraight)
    {
        var bends = new List<Path3Bend>(); lastStraight = 0; Vector3D? plane = null;
        foreach (var operation in operations)
        {
            if (operation is WireStraightAir straight) { lastStraight += straight.LengthMm; continue; }
            var bend = (WireBendAir)operation; var normal = bend.PlaneNormal.ToVector(); var travel = bend.Input.Tangent.ToVector();
            var rotate = plane is { } before ? Math.Atan2(before.Cross(normal).Dot(travel), before.Dot(normal)) * 180 / Math.PI : 0;
            bends.Add(new(bend.Name, R(lastStraight), R(rotate <= -180 + 1e-7 ? 180 : rotate), R(bend.AngleRadians * 180 / Math.PI), R(bend.RadiusMm)));
            // The plane of a bend turns with it only about its own normal, which stays.
            plane = normal; lastStraight = 0;
        }
        lastStraight = R(lastStraight); return bends;
        static double R(double v) => Math.Round(v, 6) + 0.0;
    }
}
