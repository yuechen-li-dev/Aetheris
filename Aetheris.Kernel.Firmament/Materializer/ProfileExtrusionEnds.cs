using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Materializer;

/// <summary>An extrusion end on a plane that is not square to it: its depth rises by X and Y for each mm across the profile.</summary>
public readonly record struct ProfileEndSlope(double X, double Y)
{
    public double At((double X, double Y) point) => X * point.X + Y * point.Y;
    public double Steepness => Math.Sqrt(X * X + Y * Y);
}

/// <summary>An extrusion end on the near side of a cylinder, in the profile's own frame: a coped end.</summary>
public sealed record ProfileEndRound(Point3D Center, Direction3D Axis, double Radius)
{
    private Vector3D A => Axis.ToVector();
    /// <summary>Across both the extrusion and the cylinder. Along it, the cylinder is at most its radius wide.</summary>
    internal Vector3D Across { get { var n = A.Cross(new(0, 0, 1)); return n / n.Length; } }
    internal bool Meets => A.Cross(new(0, 0, 1)).Length > 1e-6;

    /// <summary>The same cylinder told from the point of its axis nearest the extrusion's, and in one of its two directions, so that equal ends are equal.</summary>
    internal ProfileEndRound Nearest()
    {
        double x = Axis.X, y = Axis.Y, flat = x * x + y * y; if (flat < 1e-12) return this;
        var sign = x > 1e-12 || Math.Abs(x) <= 1e-12 && y > 0 ? 1 : -1;
        return this with { Center = Center - A * ((Center.X * x + Center.Y * y) / flat), Axis = Direction3D.Create(A * sign) };
    }

    internal double Lateral((double X, double Y) point) => (new Point3D(point.X, point.Y, 0) - Center).Dot(Across);

    /// <summary>Where the wall at this point first meets the cylinder: from below for an end, from above for a start. NaN when it passes beside it.</summary>
    internal double Depth((double X, double Y) point, bool isEnd)
    {
        Vector3D k = new(0, 0, 1), across = k - A * A.Z, q = new Point3D(point.X, point.Y, 0) - Center; q -= A * A.Dot(q);
        double a = across.Dot(across), b = across.Dot(q), half = Radius * Radius - Math.Pow(Lateral(point), 2);
        // Touching the silhouette is still meeting it.
        if (half < 0) { if (half < -1e-9 * Radius * Radius) return double.NaN; half = 0; }
        return (-b + (isEnd ? -1 : 1) * Math.Sqrt(half * a)) / a;
    }

    /// <summary>How the depth changes along a direction across the profile.</summary>
    internal double Rise((double X, double Y) point, (double X, double Y) along, bool isEnd)
    {
        var p = new Point3D(point.X, point.Y, Depth(point, isEnd)) - Center; var out1 = p - A * A.Dot(p);
        return -(out1.X * along.X + out1.Y * along.Y) / out1.Z;
    }

    /// <summary>The plane that this side of an equal round wall ends in, or null. Two equal cylinders whose axes cross meet in two ellipses.</summary>
    internal (ProfileEndSlope Slope, double Depth)? EqualRound((double X, double Y) center, double radius, (double X, double Y) toward, bool isEnd)
    {
        if (Math.Abs(radius - Radius) > 1e-9 || Math.Abs(Lateral(center)) > 1e-9) return null;
        // The planes hold the point where the axes cross and the direction across both.
        var side = new Vector3D(toward.X, toward.Y, 0); side -= Across * side.Dot(Across);
        if (side.Length < 1e-9) return null;
        double axis = AxisDepth(center), rim = Depth((center.X + side.X / side.Length * radius, center.Y + side.Y / side.Length * radius), isEnd), steep = (rim - axis) / radius;
        var slope = new ProfileEndSlope(steep * side.X / side.Length, steep * side.Y / side.Length);
        return (slope, axis - slope.At(center));
    }

    /// <summary>The depth of the cylinder's own axis over a point that lies on it.</summary>
    private double AxisDepth((double X, double Y) point)
    {
        Vector3D across = new Vector3D(0, 0, 1) - A * A.Z, q = new Point3D(point.X, point.Y, 0) - Center; q -= A * A.Dot(q);
        return -across.Dot(q) / across.Dot(across);
    }
}

/// <summary>
/// The two end depths of an extrusion. A sloped end cuts the same walls by another plane, so lines stay lines and a circular
/// wall ends in an ellipse whose parameter is the circle's angle measured from the slope's direction. An end on a cylinder
/// cuts flat walls in lines and conics, and round walls in ellipses or a fitted curve.
/// </summary>
public sealed record ProfileExtrusionEnds(ProfileEndSlope Start, ProfileEndSlope End)
{
    /// <summary>How far a fitted end curve may lie from both surfaces.</summary>
    internal const double FitTolerance = 1e-7;
    internal static readonly ProfileExtrusionEnds Square = new(default, default);

    public ProfileEndRound? StartRound { get; init; }
    public ProfileEndRound? EndRound { get; init; }
    internal ProfileEndRound? Rounded(bool isEnd) => isEnd ? EndRound : StartRound;
    internal bool IsCoped => StartRound is not null || EndRound is not null;

    internal double Depth(double axisDepth, (double X, double Y) point, bool isEnd) => Rounded(isEnd) is { } round ? round.Depth(point, isEnd) : axisDepth + (isEnd ? End : Start).At(point);

    /// <summary>The end of a flat wall, with its trim in the direction of travel.</summary>
    internal (CurveGeometry Curve, ParameterInterval Trim) Straight(ConstructionPlane frame, (double X, double Y) from, (double X, double Y) to, double axisDepth, bool isEnd)
    {
        Point3D World((double X, double Y) p) => frame.ToWorld(p, Depth(axisDepth, p, isEnd));
        Point3D a = World(from), b = World(to);
        (CurveGeometry, ParameterInterval) Line() => (CurveGeometry.FromLine(new Line3Curve(a, Direction3D.Create(b - a))), new(0, (b - a).Length));
        if (Rounded(isEnd) is not { } round) return Line();
        var axis = round.Axis.ToVector(); var normal = new Vector3D(to.Y - from.Y, from.X - to.X, 0); normal /= normal.Length;
        var pierce = axis.Dot(normal);
        if (Math.Abs(pierce) < 1e-9) return Line();
        var station = (new Point3D(from.X, from.Y, 0) - round.Center).Dot(normal) / pierce; var middle = round.Center + axis * station;
        var long1 = axis - normal * pierce; var square = long1.Length < 1e-9;
        long1 = square ? new Vector3D(0, 0, 1) : long1 / long1.Length; var major = round.Radius / Math.Abs(pierce);
        double Angle((double X, double Y) p, Vector3D minor)
        { var d = new Point3D(p.X, p.Y, round.Depth(p, isEnd)) - middle; return Math.Atan2(d.Dot(minor) / round.Radius, d.Dot(long1) / major); }
        // The turn is taken through the wall's own middle, so half a turn is not mistaken for the far half.
        double start = 0, turn = 0; var up = normal;
        foreach (var side in new[] { normal, -normal })
        {
            up = side; var minor = side.Cross(long1); start = Angle(from, minor); var half = Angle(((from.X + to.X) / 2, (from.Y + to.Y) / 2), minor);
            turn = Wrapped(half - start) + Wrapped(Angle(to, minor) - half);
            if (turn > 0) break;
        }
        var center = frame.ToWorld((middle.X, middle.Y), middle.Z); var facing = Direction3D.Create(frame.ToWorldDirection(up)); var reference = Direction3D.Create(frame.ToWorldDirection(long1));
        return (square ? CurveGeometry.FromCircle(new Circle3Curve(center, facing, round.Radius, reference)) : CurveGeometry.FromEllipse(new Ellipse3Curve(center, facing, major, round.Radius, reference)),
            new(start, start + turn));
        static double Wrapped(double angle) => angle - 2 * Math.PI * Math.Round(angle / (2 * Math.PI));
    }

    internal (CurveGeometry Curve, ParameterInterval Trim) Round(ConstructionPlane frame, (double X, double Y) center, double radius, double axisDepth, bool isEnd, ParameterInterval angles)
    {
        var slope = isEnd ? End : Start;
        if (Rounded(isEnd) is { } round)
        {
            var mid = (angles.Start + angles.End) / 2;
            if (round.EqualRound(center, radius, (Math.Cos(mid), Math.Sin(mid)), isEnd) is not { } flat) return Fitted(round);
            (slope, axisDepth) = flat;
        }
        var steep = slope.Steepness;
        var middle = frame.ToWorld(center, axisDepth + slope.At(center));
        if (steep == 0d) return (CurveGeometry.FromCircle(new Circle3Curve(middle, frame.AxisZ, radius, frame.AxisX)), angles);
        var toward = Math.Atan2(slope.Y, slope.X);
        return (CurveGeometry.FromEllipse(new Ellipse3Curve(middle, Direction3D.Create(frame.ToWorldDirection(new Vector3D(-slope.X, -slope.Y, 1))),
                radius * Math.Sqrt(1 + steep * steep), radius, Direction3D.Create(frame.ToWorldDirection(new Vector3D(slope.X / steep, slope.Y / steep, steep))))),
            // A whole turn keeps its span exactly; the seam vertex is found from the curve's own start.
            new(angles.Start - toward, angles.End - toward));

        // Two unequal cylinders meet in a curve of the fourth order. The parameter is the wall's own angle.
        (CurveGeometry, ParameterInterval) Fitted(ProfileEndRound against)
        {
            (Point3D Point, Vector3D Tangent) At(double angle)
            {
                double c = Math.Cos(angle), s = Math.Sin(angle); (double X, double Y) p = (center.X + radius * c, center.Y + radius * s), d = (-radius * s, radius * c);
                return (frame.ToWorld(p, against.Depth(p, isEnd)), frame.ToWorldDirection(new Vector3D(d.X, d.Y, against.Rise(p, d, isEnd))));
            }
            return (CurveGeometry.FromBSpline(BoundaryComposePlanner.FitBoundaryTrim(Knots(At, angles)!, At(angles.Start).Point, At(angles.End).Point, At)), angles);
        }
    }

    /// <summary>Knots close enough together that the cubic between them stays within tolerance, or null when no reasonable number does.</summary>
    private static IReadOnlyList<double>? Knots(Func<double, (Point3D Point, Vector3D Tangent)> at, ParameterInterval angles)
    {
        var knots = new List<double> { angles.Start }; var open = new Stack<(double From, double To)>();
        for (var i = 8; i > 0; i--) open.Push((angles.Start + (angles.End - angles.Start) * (i - 1) / 8, i == 8 ? angles.End : angles.Start + (angles.End - angles.Start) * i / 8));
        while (open.Count > 0)
        {
            var (from, to) = open.Pop(); var (a, ta) = at(from); var (b, tb) = at(to); var width = to - from;
            var worst = new[] { .25, .5, .75 }.Max(t =>
            {
                double u = 1 - t; var on = Point3D.Origin + (a - Point3D.Origin) * (u * u * u) + (a + ta * (width / 3) - Point3D.Origin) * (3 * u * u * t) + (b - tb * (width / 3) - Point3D.Origin) * (3 * u * t * t) + (b - Point3D.Origin) * (t * t * t);
                return (on - at(from + width * t).Point).Length;
            });
            if (!double.IsFinite(worst) || knots.Count > 1024) return null;
            if (worst <= FitTolerance / 2) knots.Add(to);
            else { open.Push(((from + to) / 2, to)); open.Push((from, (from + to) / 2)); }
        }
        return knots;
    }

    internal SurfaceGeometry Cap(ConstructionPlane frame, double axisDepth, bool isEnd)
    {
        if (Rounded(isEnd) is { } round)
        {
            // The seam runs along the far side, away from the part.
            var axis = round.Axis.ToVector(); var far = new Vector3D(0, 0, 1) - axis * axis.Z;
            return SurfaceGeometry.FromCylinder(new CylinderSurface(frame.ToWorld((round.Center.X, round.Center.Y), round.Center.Z), Direction3D.Create(frame.ToWorldDirection(axis)), round.Radius,
                Direction3D.Create(frame.ToWorldDirection(isEnd ? far : -far))));
        }
        var slope = isEnd ? End : Start; var out1 = isEnd ? 1d : -1d;
        return SurfaceGeometry.FromPlane(slope.Steepness == 0d
            ? new(frame.ToWorld((0, 0), axisDepth), isEnd ? frame.AxisZ : Direction3D.Create(-frame.AxisZ.ToVector()), frame.AxisX)
            : new(frame.ToWorld((0, 0), axisDepth), Direction3D.Create(frame.ToWorldDirection(new Vector3D(-slope.X * out1, -slope.Y * out1, out1))),
                Direction3D.Create(frame.ToWorldDirection(new Vector3D(1, 0, slope.X)))));
    }

    /// <summary>
    /// The profile with its circles and arcs split where the end cylinder is widest. An equal round wall has a corner there, and no
    /// other end curve is left closed.
    /// </summary>
    internal ResolvedProfile2D Split(ResolvedProfile2D profile)
    {
        if (!IsCoped) return profile;
        var turns = new[] { StartRound, EndRound }.OfType<ProfileEndRound>().Select(r => Math.Atan2(r.Across.Y, r.Across.X)).SelectMany(a => new[] { a, a + Math.PI }).ToArray();
        return profile with { Loops = profile.Loops.Select(loop => loop with { Segments = loop.Segments.SelectMany(Pieces).ToArray() }).ToArray() };

        IEnumerable<ResolvedProfileSegment2D> Pieces(ResolvedProfileSegment2D segment)
        {
            var (center, radius, start, sweep, whole) = segment.Geometry switch
            {
                LineArcFullCircle2D c => (c.Center, c.Radius, Math.Min(turns[0], turns[1]), 2 * Math.PI, true),
                LineArcCircularArc2D a => (a.Center, a.Radius, a.StartAngleRadians, a.SweepAngleRadians, false),
                _ => default,
            };
            if (radius == 0) return [segment];
            var cuts = turns.Select(t => { var d = (t - start) * Math.Sign(sweep) % (2 * Math.PI); return d < 0 ? d + 2 * Math.PI : d; }).Where(d => d > 1e-9 && d < Math.Abs(sweep) - 1e-9).Order().ToList();
            for (var i = cuts.Count - 1; i > 0; i--) if (cuts[i] - cuts[i - 1] < 1e-9) cuts.RemoveAt(i);
            if (cuts.Count == 0) return [segment];
            var stops = new[] { 0d }.Concat(cuts).Append(Math.Abs(sweep)).ToArray();
            return stops.Zip(stops.Skip(1)).Select((piece, i) => new ResolvedProfileSegment2D($"{segment.Name}_{i + 1}",
                new LineArcCircularArc2D(center, radius, start + piece.First * Math.Sign(sweep), (piece.Second - piece.First) * Math.Sign(sweep)),
                segment.Provenance with { StableId = $"{segment.Provenance.StableId}_{i + 1}" }));
        }
    }

    /// <summary>Why these ends cannot bound the profile, or null. The shortest wall must still have length.</summary>
    internal string? Refusal(IReadOnlyList<LineArcProfileLoop2D> loops, double start, double end, ProfileExtrusionDraft? draft)
    {
        if (this == Square) return null;
        if (draft is not null) return "profile-extrusion-end-unsupported: a drafted Extrude ends square; remove draft or the sloped end.";
        double least = double.PositiveInfinity;
        double x = End.X - Start.X, y = End.Y - Start.Y, steep = Math.Sqrt(x * x + y * y);
        foreach (var curve in loops.SelectMany(l => l.Curves))
        {
            if (curve is not (LineArcLineSegment2D or LineArcCircularArc2D or LineArcFullCircle2D))
                return "profile-extrusion-end-unsupported: a sloped or coped end cuts straight and circular walls; this Profile has an ellipse or a spline.";
            if (IsCoped)
            {
                // Between samples the shortest wall is shorter by at most the bow of the end over one step.
                foreach (var point in Along(curve, 256))
                {
                    var length = Depth(end, point, true) - Depth(start, point, false);
                    if (double.IsNaN(length)) return "profile-extrusion-end-misses: part of the Profile passes beside the Cylinder that should end it. The Cylinder must be at least as wide as the Profile and cover it.";
                    least = Math.Min(least, length);
                }
                foreach (var isEnd in new[] { false, true })
                    if (Rounded(isEnd) is { } round && curve is LineArcCircularArc2D arc && round.EqualRound(arc.Center, arc.Radius, (1, 0.3), isEnd) is null && FitFails(round, arc, isEnd))
                        return FormattableString.Invariant($"profile-extrusion-end-near-equal: a round wall of radius {arc.Radius:0.######} mm grazes the side of a Cylinder of radius {round.Radius:0.######} mm. Make the two equal and their axes cross, or give them clearly different sizes.");
                continue;
            }
            // For a circle or an arc of it, the whole circle: a bound on the safe side.
            var low = curve switch
            {
                LineArcLineSegment2D line => Math.Min(x * line.Start.X + y * line.Start.Y, x * line.End.X + y * line.End.Y),
                LineArcCircularArc2D arc => x * arc.Center.X + y * arc.Center.Y - steep * arc.Radius,
                _ => x * ((LineArcFullCircle2D)curve).Center.X + y * ((LineArcFullCircle2D)curve).Center.Y - steep * ((LineArcFullCircle2D)curve).Radius,
            };
            least = Math.Min(least, end - start + low);
        }
        return least > 1e-6 ? null : "profile-extrusion-ends-cross: the two ends meet inside the Profile, so part of it would have no length. Make the Extrude longer or its ends less steep.";

        static bool FitFails(ProfileEndRound round, LineArcCircularArc2D arc, bool isEnd)
        {
            double a = arc.StartAngleRadians, b = a + arc.SweepAngleRadians;
            return Knots(angle =>
            {
                double c = Math.Cos(angle), s = Math.Sin(angle); (double X, double Y) p = (arc.Center.X + arc.Radius * c, arc.Center.Y + arc.Radius * s), d = (-arc.Radius * s, arc.Radius * c);
                return (new(p.X, p.Y, round.Depth(p, isEnd)), new(d.X, d.Y, round.Rise(p, d, isEnd)));
            }, new(Math.Min(a, b), Math.Max(a, b))) is null;
        }
    }

    internal static IEnumerable<(double X, double Y)> Along(LineArcProfileCurve2D curve, int steps)
    {
        for (var i = 0; i <= steps; i++)
        {
            var t = (double)i / steps;
            if (curve is LineArcLineSegment2D line) { yield return (line.Start.X + (line.End.X - line.Start.X) * t, line.Start.Y + (line.End.Y - line.Start.Y) * t); continue; }
            var (center, radius, from, sweep) = curve is LineArcCircularArc2D arc ? (arc.Center, arc.Radius, arc.StartAngleRadians, arc.SweepAngleRadians)
                : (((LineArcFullCircle2D)curve).Center, ((LineArcFullCircle2D)curve).Radius, 0d, 2 * Math.PI);
            yield return (center.X + radius * Math.Cos(from + sweep * t), center.Y + radius * Math.Sin(from + sweep * t));
        }
    }
}
