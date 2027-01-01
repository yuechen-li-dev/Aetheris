using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>Plane coordinates U,V follow the two remaining world axes in XYZ order.</summary>
public sealed record StepHolePattern(int Entity, int[] Faces, string Layout, int Count, int Axis, int Sign,
    double CenterU, double CenterV, double Station, int Columns, int Rows, double PitchU, double PitchV,
    double CircleDiameter, double Phase, double Diameter, double Depth, BoreProfile Profile);

internal sealed record HolePatternChange(double? CenterU, double? CenterV, int? Columns, int? Rows,
    double? PitchU, double? PitchV, int? Count, double? CircleDiameter, double? Phase,
    double? Diameter, double? MouthDiameter, double? CounterboreDepth, double? IncludedAngle,
    double? BlindDepth, double Clearance);

public static partial class BrepThroughHoleRevision
{
    private sealed record HoleGroup(StepHolePattern Pattern, ImportedBore[] Members, bool Generated);
    private const double PatternEpsilon = 1e-7;
    private const int MaxPatternMembers = 128;

    public static StepHolePattern[] HolePatterns(BrepBody body, double tolerance) =>
        PatternGroups(body, tolerance).Select(g => g.Pattern).OrderBy(p => p.Entity).ToArray();

    // Take the entire family on one pair of supports. Do not cherry-pick
    // subsets of an irregular array or infer a circle from any three holes.
    private static IEnumerable<HoleGroup> PatternGroups(BrepBody body, double tolerance)
    {
        static double? Key(double? n) => n.HasValue ? double.Round(n.Value, 7) : null;
        var holes = DiscoverBores(body, tolerance, includePlain: true);
        int? Seed(ImportedBore bore) => bore.Faces.Select(id => body.Bindings.GetFaceBinding(id).PatternSeed)
            .FirstOrDefault(s => s.HasValue);
        foreach (var family in holes.GroupBy(b => new { b.Entry, b.Exit, b.Axis, b.Sign, Seed = Seed(b),
            Diameter = Key(b.Diameter), Depth = Key(b.Depth), Mouth = Key(b.Profile.MouthDiameter),
            Shoulder = Key(b.Profile.CounterboreDepth), Angle = Key(b.Profile.IncludedAngle) }))
        {
            var members = family.ToArray();
            var n = members.Length;
            if (n is < 3 or > MaxPatternMembers) continue;
            var ids = members.SelectMany(b => b.Faces).ToArray();
            var entities = ids.Select(id => body.Bindings.GetFaceBinding(id).SourceStepEntityId).ToArray();
            if (family.Key.Seed == null && entities.Any(e => e == null)) continue;
            var first = members[0];
            var (u, v) = PlaneAxes(first.Axis);
            var points = members.Select(m => (U: Coordinate(m.Center, u), V: Coordinate(m.Center, v))).ToArray();
            var grid = MeasureGrid(points);
            var (x,y,columns,rows,du,dv) = grid;
            var pattern = new StepHolePattern(family.Key.Seed ?? entities.Min()!.Value, ids.Select(i => i.Value).ToArray(),
                columns == 1 || rows == 1 ? "Row" : "Grid", n, first.Axis, first.Sign,
                x, y, Coordinate(first.Center, first.Axis), columns, rows, du, dv, 0, 0, first.Diameter, first.Depth, first.Profile);
            if (!IsCompleteGrid(grid, points))
            {
                if (n < 4) continue;
                var radius = double.Hypot(points[0].U - x, points[0].V - y);
                var phase = double.Atan2(points[0].V - y, points[0].U - x) * 180 / double.Pi;
                var step = 360d / n;
                phase -= step * double.Floor((phase + PatternEpsilon) / step);
                pattern = pattern with { Layout = "Circle", Rows = 0, Columns = 0, PitchU = 0, PitchV = 0,
                    CircleDiameter = 2 * radius, Phase = double.Abs(phase) < PatternEpsilon ? 0 : phase };
                if (!Matches(pattern)) continue;
            }
            yield return new(pattern, members, family.Key.Seed.HasValue);

            bool Matches(StepHolePattern candidate)
            {
                var actual = members.Select(m => m.Center).ToList();
                foreach (var expected in PatternPoints(candidate))
                {
                    int index = actual.FindIndex(p => (p - expected).Length < PatternEpsilon);
                    if (index < 0) return false;
                    actual.RemoveAt(index);
                }
                return actual.Count == 0;
            }
        }
    }

    internal sealed record Grid(double X, double Y, int Columns, int Rows, double PitchX, double PitchY);

    internal static Grid MeasureGrid((double U, double V)[] points)
    {
        var columns = points.Select(p => double.Round(p.U, 7)).Distinct().Count();
        var rows = points.Select(p => double.Round(p.V, 7)).Distinct().Count();
        return new(points.Average(p => p.U), points.Average(p => p.V), columns, rows,
            columns == 1 ? 0 : (points.Max(p => p.U) - points.Min(p => p.U)) / (columns - 1),
            rows == 1 ? 0 : (points.Max(p => p.V) - points.Min(p => p.V)) / (rows - 1));
    }

    internal static bool IsCompleteGrid(Grid g, (double U, double V)[] points)
    {
        if ((long)g.Columns * g.Rows != points.Length) return false;
        var occupied = new HashSet<(int, int)>();
        foreach (var (x,y) in points)
        {
            var i = g.Columns == 1 ? 0 : (int)double.Round((x - g.X) / g.PitchX + (g.Columns - 1) / 2d);
            var j = g.Rows == 1 ? 0 : (int)double.Round((y - g.Y) / g.PitchY + (g.Rows - 1) / 2d);
            if (i < 0 || i >= g.Columns || j < 0 || j >= g.Rows || !occupied.Add((i,j)) ||
                double.Abs(x - g.X - (i - (g.Columns - 1) / 2d) * g.PitchX) > PatternEpsilon ||
                double.Abs(y - g.Y - (j - (g.Rows - 1) / 2d) * g.PitchY) > PatternEpsilon) return false;
        }
        return true;
    }

    private static (int U, int V) PlaneAxes(int axis) => (axis == 0 ? 1 : 0, axis == 2 ? 1 : 2);

    private static IEnumerable<Point3D> PatternPoints(StepHolePattern p)
    {
        var (u, v) = PlaneAxes(p.Axis);
        var center = WithCoordinate(WithCoordinate(WithCoordinate(Point3D.Origin, p.Axis, p.Station), u, p.CenterU), v, p.CenterV);
        if (p.Layout == "Circle")
        {
            for (int i = 0; i < p.Count; i++)
            {
                var theta = (p.Phase + i * 360d / p.Count) * double.Pi / 180;
                yield return center + (AxisVector(u) * double.Cos(theta) + AxisVector(v) * double.Sin(theta)) * (p.CircleDiameter / 2);
            }
            yield break;
        }
        for (int row = 0; row < p.Rows; row++)
            for (int col = 0; col < p.Columns; col++)
                yield return center + AxisVector(u) * ((col - (p.Columns - 1) / 2d) * p.PitchU)
                                    + AxisVector(v) * ((row - (p.Rows - 1) / 2d) * p.PitchV);
    }

    private static StepHolePattern ChangePattern(StepHolePattern p, HolePatternChange edit, double tolerance)
    {
        var circle = p.Layout == "Circle";
        if (circle && (edit.Rows ?? edit.Columns) != null || circle && (edit.PitchU ?? edit.PitchV) != null ||
            !circle && (edit.Count ?? edit.CircleDiameter ?? edit.Phase) != null)
            throw new ArgumentException("Use rows, columns and pitches for a grid or row. Use count, circleDiameter and phase for a bolt circle.");
        var rows = edit.Rows ?? p.Rows;
        var cols = edit.Columns ?? p.Columns;
        var count = circle ? edit.Count ?? p.Count : (long)cols * rows;
        if (!circle && (cols < 1 || rows < 1) || count < (circle ? 4 : 3) || count > MaxPatternMembers)
            throw new ArgumentException($"Choose positive counts for 3 to {MaxPatternMembers} holes (at least 4 for a bolt circle).");
        var current = p.Profile;
        if (edit.MouthDiameter.HasValue && !current.MouthDiameter.HasValue ||
            edit.CounterboreDepth.HasValue && !current.CounterboreDepth.HasValue ||
            edit.IncludedAngle.HasValue && !current.IncludedAngle.HasValue ||
            edit.BlindDepth.HasValue && !current.BlindDepth.HasValue)
            throw new ArgumentException("Keep the original hole family. Set only dimensions present on the selected holes.");
        var profile = new BoreProfile(edit.BlindDepth ?? current.BlindDepth, edit.MouthDiameter ?? current.MouthDiameter,
            edit.CounterboreDepth ?? current.CounterboreDepth, edit.IncludedAngle ?? current.IncludedAngle);
        var next = p with
        {
            CenterU = edit.CenterU ?? p.CenterU, CenterV = edit.CenterV ?? p.CenterV,
            Columns = cols, Rows = rows, Count = (int)count, PitchU = edit.PitchU ?? p.PitchU, PitchV = edit.PitchV ?? p.PitchV,
            CircleDiameter = edit.CircleDiameter ?? p.CircleDiameter, Phase = edit.Phase ?? p.Phase,
            Diameter = edit.Diameter ?? p.Diameter, Profile = profile
        };
        if (next == p) throw new ArgumentException("Change a position, spacing, count or hole dimension.");
        if (next.Diameter <= 2 * tolerance || edit.Clearance <= tolerance)
            throw new ArgumentException("Increase the shaft radius and clearance above the import tolerance.");
        if (!circle && (cols == 1 && edit.PitchU.HasValue || rows == 1 && edit.PitchV.HasValue))
            throw new ArgumentException("Set pitch only on an axis with multiple holes.");
        var pitch = circle ? next.CircleDiameter * double.Sin(double.Pi / next.Count)
            : double.Min(cols == 1 ? double.PositiveInfinity : next.PitchU, rows == 1 ? double.PositiveInfinity : next.PitchV);
        if (pitch <= (profile.MouthDiameter ?? next.Diameter) + edit.Clearance + tolerance)
            throw new ArgumentException("The openings would overlap or lose clearance. Increase the spacing or reduce the mouth diameter.");
        return next;
    }

    internal static (BrepBody Body, FaceId[] Removed, IReadOnlyDictionary<FaceId, FaceId> Successors) EditHolePattern(BrepBody original, BrepBody body,
        int entity, HolePatternChange change, double tolerance)
    {
        RequireQualified(body, tolerance);
        var source = PatternGroups(original, tolerance).SingleOrDefault(g => g.Pattern.Entity == entity)
            ?? throw new ArgumentException("Select the representative face of a complete hole pattern from imported-features inspect.");
        var group = body == original ? source : PatternGroups(body, tolerance).SingleOrDefault(g => g.Pattern.Entity == entity);
        if (group == null || !group.Generated && !group.Pattern.Faces.ToHashSet().SetEquals(source.Pattern.Faces))
            throw new ArgumentException("The original group changed. Undo individual hole edits or export and inspect the revised STEP.");
        var p = group.Pattern;
        var target = ChangePattern(p, change, tolerance);
        var reference = group.Members[0];
        var before = body;
        // Remove all old holes before testing any new position. A destination
        // may coincide with a retired opening. No partial edit is published.
        foreach (var bore in group.Members)
        {
            var span = (bore.Profile.MouthDiameter ?? bore.Diameter) / 2 + 2 * tolerance;
            var pad = new Vector3D(span, span, span);
            var end = p.Station - p.Sign * bore.Depth;
            var bounds = new ThroughHoleEditBounds(WithCoordinate(bore.Center - pad, p.Axis, double.Min(end, p.Station)),
                WithCoordinate(bore.Center + pad, p.Axis, double.Max(end, p.Station)));
            body = FillBore(body, bore, bounds, tolerance);
        }

        // The same arrangement with the same count: each hole becomes the one in its place. Otherwise the holes are new.
        var successors = new Dictionary<FaceId, FaceId>();
        var places = target.Count == p.Count && target.Layout == p.Layout && target.Columns == p.Columns
            ? PatternPoints(p).Select(at => group.Members.MinBy(m => (m.Center - at).Length)!).ToArray() : [];
        var member = 0;
        foreach (var point in PatternPoints(target))
        {
            member++;
            var cut = DrillThrough(body, reference.Entry, point, target.Diameter, tolerance, change.Clearance, target.Profile);
            if (!cut.IsSuccess || reference.Exit is { } exit && cut.Value.Region.Exit != exit)
            {
                var reason = cut.IsSuccess ? "The exit face changed." : cut.Diagnostics[0].Message;
                throw new ArgumentException(FormattableString.Invariant(
                    $"Hole {member} at ({point.X:G7}, {point.Y:G7}, {point.Z:G7}) mm: {reason} Adjust the center or spacing, or reduce the opening."));
            }
            body = cut.Value.Body;
            body.Bindings.SetPatternSeed(cut.Value.Wall, entity);
            if (places.Length == 0) continue;
            var made = DiscoverBores(body, tolerance, includePlain: true).Single(b => b.Faces.Contains(cut.Value.Wall)).Faces;
            foreach (var old in places[member - 1].Faces)
                if (Twin(old, made.Where(id => Surface(body, id).Kind == Surface(before, old).Kind).ToArray()) is { } twin) successors[old] = twin;

            // The face that plays the same part: the shaft for the shaft, the recess wall for the recess wall.
            FaceId? Twin(FaceId old, FaceId[] made) => Surface(before, old).Cylinder is { } c
                ? made.Cast<FaceId?>().FirstOrDefault(id => double.Abs(Surface(body, id!.Value).Cylinder!.Value.Radius * 2 - target.Diameter) < Tol == double.Abs(c.Radius * 2 - p.Diameter) < Tol)
                : made.Cast<FaceId?>().FirstOrDefault();
        }
        var result = PatternGroups(body, tolerance).SingleOrDefault(g => g.Generated && g.Pattern.Entity == entity);
        if (result == null || result.Members.Length != target.Count)
            throw new ArgumentException("The revised openings cannot be recovered as one complete pattern. Check the spacing and hole dimensions.");
        return (body, group.Members.SelectMany(b => b.Faces).ToArray(), successors);
    }
}
