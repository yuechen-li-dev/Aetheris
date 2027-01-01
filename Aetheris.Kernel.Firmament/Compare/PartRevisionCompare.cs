using System.Globalization;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Firmament.Drawing;

namespace Aetheris.Kernel.Firmament.Compare;

public enum RevisionChangeKind { Added, Removed, Changed }

public enum RevisionSubject { Size, Hole, Slot, Boss, Flat, Round, Surface, Datum, Dimension, Tolerance, Note }

/// <summary>One difference, as a line taken out and a line put in. Either is empty when the feature is only in one file.</summary>
public sealed record RevisionChange(string Id, RevisionSubject Subject, RevisionChangeKind Kind, string Feature, string? Before, string? After, string Summary,
    IReadOnlyList<int> FacesBefore, IReadOnlyList<int> FacesAfter, double[]? At);

public sealed record RevisionCompareReport(string Before, string After, bool Same, IReadOnlyList<RevisionChange> Changes,
    int UnchangedFaces, int RetrimmedFaces, IReadOnlyList<int> RetrimmedBefore, IReadOnlyList<int> RetrimmedAfter,
    int UnchangedRequirements, double[]? Shift, double Tolerance, IReadOnlyList<string> Notes);

/// <summary>One file of the pair: its solid and the requirements it states.</summary>
public sealed record RevisionSide(string Name, BrepBody Body, IReadOnlyList<Step242SemanticPmiInspectionItem> Requirements);

/// <summary>
/// What changed between two STEP files of one part, in the terms the part is made in: holes, flats, rounds, datums and
/// tolerances rather than triangles. Faces are paired by their exact surfaces, so a file rewritten by another system
/// with other entity numbers, face splits or order compares as the same part. A face whose surface is the same but whose
/// edges moved because its neighbour changed is counted as retrimmed, not listed as a change.
/// </summary>
public static class PartRevisionCompare
{
    public const double DefaultTolerance = 0.002;

    private sealed record Shape(FaceId Id, SurfaceGeometry Surface, Vector3D Normal, Point3D Min, Point3D Max, double Area, double Slack);

    public static RevisionCompareReport? Compare(RevisionSide before, RevisionSide after, double tolerance = DefaultTolerance)
    {
        ArgumentNullException.ThrowIfNull(before); ArgumentNullException.ThrowIfNull(after);
        if (!double.IsFinite(tolerance) || tolerance <= 0) throw new ArgumentOutOfRangeException(nameof(tolerance));
        if (PartFeatureNames.Read(before.Body, before.Requirements) is not { } a || PartFeatureNames.Read(after.Body, after.Requirements) is not { } b) return null;
        var notes = new List<string>(); var changes = new List<RevisionChange>();
        var (sa, sb) = (a.Survey, b.Survey);

        // The same part drawn somewhere else in space is one change, not hundreds.
        var shift = new Vector3D(0, 0, 0); double[]? moved = null;
        var origin = sb.Minimum - sa.Minimum;
        var facesA = Shapes(before.Body, sa, default); var facesB = Shapes(after.Body, sb, default);
        if ((sb.Size - sa.Size).Length < tolerance * 4 && origin.Length > tolerance * 4)
        {
            var shifted = Shapes(after.Body, sb, -origin);
            if (Pairs(facesA, shifted, tolerance).Same.Count > 2 * Pairs(facesA, facesB, tolerance).Same.Count)
            {
                shift = -origin; facesB = shifted; moved = [origin.X, origin.Y, origin.Z];
                notes.Add($"The whole part is {Vector(origin)} from where it was. Everything else is compared after undoing that move.");
            }
        }
        var (same, trimmed) = Pairs(facesA, facesB, tolerance);
        var mate = same.Concat(trimmed).ToDictionary(p => p.A, p => p.B);
        var settledA = mate.Keys.ToHashSet(); var settledB = mate.Values.ToHashSet();

        Add(RevisionSubject.Size, Sizes(sa, sb, tolerance));
        void Add(RevisionSubject subject, (string Feature, string? Before, string? After, string Summary, FaceId[] A, FaceId[] B, Point3D? At)? change)
        {
            if (change is not { } c) return;
            changes.Add(new("", subject, c.Before is null ? RevisionChangeKind.Added : c.After is null ? RevisionChangeKind.Removed : RevisionChangeKind.Changed,
                c.Feature, c.Before, c.After, c.Summary, c.A.Select(f => f.Value).ToArray(), c.B.Select(f => f.Value).ToArray(), c.At is { } p ? [p.X, p.Y, p.Z] : null));
        }

        // Holes first: a hole is one thing even when its walls are many faces.
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (x, y) in MatchHoles(a, b, shift, tolerance))
        {
            if (x is not null) settledA.UnionWith(x.Value.Hole.Faces);
            if (y is not null) settledB.UnionWith(y.Value.Hole.Faces);
            if (x is { } p && y is { } q)
            {
                foreach (var (f, g) in p.Hole.Faces.Zip(q.Hole.Faces)) mate[f] = g;
                tags[q.Tag] = p.Tag;
                var (was, now) = (Describe(p.Hole), Describe(q.Hole)); var place = Apart(p.Hole, q.Hole, shift);
                if (was == now && place < tolerance * 2) continue;
                var what = new List<string>();
                if (place >= tolerance * 2) what.Add($"moved {Number(place)} mm");
                if (Math.Abs(p.Hole.Diameter - q.Hole.Diameter) >= tolerance) what.Add($"diameter {Signed(q.Hole.Diameter - p.Hole.Diameter)} mm");
                else if (was != now) what.Add("its steps changed");
                Add(RevisionSubject.Hole, (Both(p.Tag, q.Tag), $"{was} at {a.Place(p.Hole.Mouth, 3)}", $"{now} at {b.Place(q.Hole.Mouth, 3)}", string.Join(", ", what), p.Hole.Faces.ToArray(), q.Hole.Faces.ToArray(), q.Hole.Mouth));
            }
            else if (x is { } gone) Add(RevisionSubject.Hole, (gone.Tag, $"{Describe(gone.Hole)} at {a.Place(gone.Hole.Mouth, 3)}", null, "hole removed", gone.Hole.Faces.ToArray(), [], gone.Hole.Mouth));
            else if (y is { } made) Add(RevisionSubject.Hole, (made.Tag, null, $"{Describe(made.Hole)} at {b.Place(made.Hole.Mouth, 3)}", "hole added", [], made.Hole.Faces.ToArray(), made.Hole.Mouth));
        }

        // Then what is left, each kind against its own.
        var shapeA = facesA.ToDictionary(f => f.Id); var shapeB = facesB.ToDictionary(f => f.Id);
        void Rest<T>(RevisionSubject subject, IEnumerable<(FaceId[] Faces, T Item)> left, IEnumerable<(FaceId[] Faces, T Item)> right, Func<T, T, double?> cost,
            Func<PartFeatureNames, T, string> text, Func<T, T, string> summary, string noun, Func<T, Point3D> at)
        {
            var (l, r) = (left.Where(x => !x.Faces.All(settledA.Contains)).ToList(), right.Where(x => !x.Faces.All(settledB.Contains)).ToList());
            foreach (var (x, y) in Greedy(l, r, (p, q) => cost(p.Item, q.Item)))
            {
                foreach (var (f, g) in x.Faces.Zip(y.Faces)) mate.TryAdd(f, g);
                settledA.UnionWith(x.Faces); settledB.UnionWith(y.Faces); l.Remove(x); r.Remove(y);
                var (was, now) = (text(a, x.Item), text(b, y.Item)); var note = summary(x.Item, y.Item);
                if (note.Length > 0) Add(subject, (Both(a.Of(x.Faces), b.Of(y.Faces)), was, now, note, x.Faces, y.Faces, at(y.Item)));
            }
            foreach (var x in l) { settledA.UnionWith(x.Faces); Add(subject, (a.Of(x.Faces), text(a, x.Item), null, noun + " removed", x.Faces, [], at(x.Item))); }
            foreach (var y in r) { settledB.UnionWith(y.Faces); Add(subject, (b.Of(y.Faces), null, text(b, y.Item), noun + " added", [], y.Faces, at(y.Item))); }
        }
        Rest(RevisionSubject.Slot, sa.Slots.Select(s => (s.Faces.ToArray(), s)), sb.Slots.Select(s => (s.Faces.ToArray(), s)),
            (x, y) => Math.Abs(x.First.Axis.Dot(y.First.Axis)) < .999 ? null : Within((Middle(x) - (Middle(y) + shift)).Length, 3 * x.OverallLength),
            (n, s) => $"{Number(s.Width)} × {Number(s.OverallLength)} × {Number(s.First.Length)} deep at {n.Place(Middle(s), 3)}",
            (x, y) => Differences(tolerance, ("width", x.Width, y.Width), ("length", x.OverallLength, y.OverallLength), ("moved", 0, (Middle(x) - (Middle(y) + shift)).Length)), "slot", Middle);
        Rest(RevisionSubject.Boss, sa.Bosses.Select(s => (new[] { s.Face }, s)), sb.Bosses.Select(s => (new[] { s.Face }, s)),
            (x, y) => Math.Abs(x.Axis.Dot(y.Axis)) < .999 ? null : Within(Line(x.Center, y.Center + shift, x.Axis) + Math.Abs(x.Diameter - y.Diameter), x.Diameter * 2),
            (n, s) => $"Ø{Number(s.Diameter)} × {Number(s.To - s.From)} long at {n.Place(s.Center + s.Axis * ((s.From + s.To) / 2), 3)}",
            (x, y) => Differences(tolerance, ("diameter", x.Diameter, y.Diameter), ("moved", 0, Line(x.Center, y.Center + shift, x.Axis)), ("length", x.To - x.From, y.To - y.From)), "boss", s => s.Center + s.Axis * ((s.From + s.To) / 2));
        Rest(RevisionSubject.Flat, sa.Planes.Select(s => (new[] { s.Face }, s)), sb.Planes.Select(s => (new[] { s.Face }, s)),
            (x, y) => x.Normal.Dot(y.Normal) < .9999 ? null : Overlap(shapeA[x.Face], shapeB[y.Face], x.Normal) < .3 ? null : Math.Abs(x.Offset - (y.Offset + shift.Dot(y.Normal))),
            (n, s) => $"{n.Of(s.Face)}, facing {Facing(s.Normal)}, {Number(s.Area)} mm²",
            (x, y) => Differences(tolerance, ("moved", 0, y.Offset + shift.Dot(y.Normal) - x.Offset)), "flat face", s => s.Inside);
        Rest(RevisionSubject.Round, sa.Rounds.Select(s => (new[] { s.Face }, s)), sb.Rounds.Select(s => (new[] { s.Face }, s)),
            (x, y) => x.Inside != y.Inside || Math.Abs(x.Axis.Dot(y.Axis)) < .999 ? null : Within((x.Center - (y.Center + shift)).Length + Math.Abs(x.Radius - y.Radius), 4 * Math.Max(x.Radius, y.Radius) + .5 * x.Length),
            (n, s) => $"{(s.Inside ? "inside" : "outside")} R{Number(s.Radius)} at {n.Place(s.Center, 3)}",
            (x, y) => Differences(tolerance, ("radius", x.Radius, y.Radius), ("moved", 0, Line(x.Center, y.Center + shift, x.Axis))), "round", s => s.Center);
        Rest(RevisionSubject.Surface, facesA.Where(f => !settledA.Contains(f.Id)).Select(f => (new[] { f.Id }, f)).ToArray(), facesB.Where(f => !settledB.Contains(f.Id)).Select(f => (new[] { f.Id }, f)).ToArray(),
            (x, y) => x.Surface.Kind != y.Surface.Kind ? null : Within((x.Min - y.Min).Length + (x.Max - y.Max).Length, 2 * (x.Max - x.Min).Length + 1),
            (n, s) => $"{n.Of(s.Id)}, {Number(s.Area)} mm²", (x, y) => Curved(x, y, tolerance), "surface", s => s.Min + (s.Max - s.Min) * .5);

        var unchangedRequirements = Requirements(a, b, before, after, mate, tags, Add);
        if (before.Requirements.Count > 0 && after.Requirements.Count == 0) notes.Add("The newer file states no tolerances. Everything the older file required is listed as removed.");
        if (sa.UnreadFaces.Count + sb.UnreadFaces.Count > 0) notes.Add($"{sa.UnreadFaces.Count} faces of the older file and {sb.UnreadFaces.Count} of the newer could not be read and were not compared.");
        var numbered = Gather(changes).OrderBy(c => c.Subject).ThenBy(c => c.Feature, StringComparer.Ordinal).Select((c, i) => c with { Id = $"C{i + 1}" }).ToArray();
        return new(before.Name, after.Name, numbered.Length == 0, numbered, same.Count, trimmed.Count, trimmed.Select(p => p.A.Value).ToArray(), trimmed.Select(p => p.B.Value).ToArray(),
            unchangedRequirements, moved, tolerance, notes);
    }

    /// <summary>The same change made to several like features is one change: four corners from R4 to R3.5.</summary>
    private static IEnumerable<RevisionChange> Gather(IEnumerable<RevisionChange> changes)
    {
        static (string Size, string Place) Split(string? text) => text is null ? ("", "") : text.LastIndexOf(" at ", StringComparison.Ordinal) is var i and > 0 ? (text[..i], text[(i + 4)..]) : (text, "");
        foreach (var group in changes.GroupBy(c => c.Subject is RevisionSubject.Hole or RevisionSubject.Round or RevisionSubject.Slot or RevisionSubject.Boss
            ? (c.Subject, c.Kind, c.Summary, Split(c.Before).Size, Split(c.After).Size, 0) : (c.Subject, c.Kind, c.Summary, c.Before ?? "", c.After ?? "", c.GetHashCode())))
        {
            var all = group.ToArray();
            if (all.Length == 1) { yield return all[0]; continue; }
            string? Line(Func<RevisionChange, string?> side) => side(all[0]) is null ? null : $"{all.Length}X {Split(side(all[0])).Size} at {string.Join(", ", all.Select(c => Split(side(c)).Place))}";
            yield return all[0] with { Feature = all[0].Subject == RevisionSubject.Hole ? string.Join(", ", all.Select(c => c.Feature)) : $"{all.Length} {all[0].Subject.ToString().ToLowerInvariant()}s", Before = Line(c => c.Before), After = Line(c => c.After),
                FacesBefore = all.SelectMany(c => c.FacesBefore).ToArray(), FacesAfter = all.SelectMany(c => c.FacesAfter).ToArray() };
        }
    }

    // ---- faces ----------------------------------------------------------------------------------------------------

    private static Shape[] Shapes(BrepBody body, BrepFeatureSurvey survey, Vector3D shift) => survey.Patches.GroupBy(p => p.FaceId).Select(g =>
    {
        body.TryGetFaceSurfaceGeometry(g.Key, out var surface); var points = g.SelectMany(p => p.Positions).ToArray(); double area = 0; var normal = new Vector3D(0, 0, 0);
        foreach (var p in g)
        {
            for (var i = 0; i + 2 < p.TriangleIndices.Count; i += 3)
                area += (p.Positions[p.TriangleIndices[i + 1]] - p.Positions[p.TriangleIndices[i]]).Cross(p.Positions[p.TriangleIndices[i + 2]] - p.Positions[p.TriangleIndices[i]]).Length / 2;
            foreach (var n in p.Normals) normal += n * survey.Orientation;
        }
        var radius = surface?.Cylinder?.Radius ?? surface?.Sphere?.Radius ?? (surface?.Torus is { } t ? t.MajorRadius + t.MinorRadius : 0);
        return new Shape(g.Key, surface is null ? default! : Moved(surface, shift), normal.Length > 1e-9 ? normal / normal.Length : normal,
            new Point3D(points.Min(p => p.X), points.Min(p => p.Y), points.Min(p => p.Z)) + shift, new Point3D(points.Max(p => p.X), points.Max(p => p.Y), points.Max(p => p.Z)) + shift, area,
            // A curved outline's box is known to its chords; a radius of 50 mm sampled at 5 degrees sags 0.05 mm.
            survey.ChordTolerance * 2 + radius * .004);
    }).Where(s => s.Surface is not null).ToArray();

    private static SurfaceGeometry Moved(SurfaceGeometry s, Vector3D by) => by.LengthSquared == 0 ? s
        : s.Plane is { } p ? SurfaceGeometry.FromPlane(new(p.Origin + by, p.Normal, p.UAxis)) : s.Cylinder is { } c ? SurfaceGeometry.FromCylinder(new(c.Origin + by, c.Axis, c.Radius, c.XAxis))
        : s.Cone is { } k ? SurfaceGeometry.FromCone(new(k.PlacementOrigin + by, k.Axis, k.PlacementRadius, k.SemiAngleRadians, k.ReferenceAxis)) : s.Torus is { } t ? SurfaceGeometry.FromTorus(new(t.Center + by, t.Axis, t.MajorRadius, t.MinorRadius, t.XAxis))
        : s;

    private static (List<(FaceId A, FaceId B)> Same, List<(FaceId A, FaceId B)> Trimmed) Pairs(Shape[] a, Shape[] b, double tolerance)
    {
        var same = new List<(FaceId, FaceId)>(); var trimmed = new List<(FaceId, FaceId)>(); var left = b.ToList(); var later = new List<Shape>();
        foreach (var x in a)
        {
            var at = left.FindIndex(y => SameSurface(x, y, tolerance) && SameTrim(x, y, tolerance));
            if (at < 0) { later.Add(x); continue; }
            same.Add((x.Id, left[at].Id)); left.RemoveAt(at);
        }
        foreach (var x in later)
        {
            // The same surface between other edges, where the two patches still meet. Splines are compared whole.
            var best = left.Where(y => SameSurface(x, y, tolerance) && Touch(x, y, tolerance) && x.Surface.BSplineSurfaceWithKnots is null).MinBy(y => (x.Min - y.Min).Length + (x.Max - y.Max).Length);
            if (best is null) continue;
            trimmed.Add((x.Id, best.Id)); left.Remove(best);
        }
        return (same, trimmed);
    }

    private static bool SameSurface(Shape x, Shape y, double tolerance)
    {
        if (x.Surface.Kind != y.Surface.Kind) return false;
        static double Side(Vector3D a, Vector3D b) => a.Cross(b).Length;
        // Directions agree when they drift apart by less than the tolerance across the face.
        var reach = Math.Max(1, (x.Max - x.Min).Length); bool Along(Direction3D p, Direction3D q) => Side(p.ToVector(), q.ToVector()) * reach < tolerance;
        bool OnLine(Point3D p, Point3D q, Direction3D axis) => Line(p, q, axis.ToVector()) < tolerance;
        if (x.Surface.Plane is { } a && y.Surface.Plane is { } b) return x.Normal.Dot(y.Normal) > 0 && Along(a.Normal, b.Normal) && Math.Abs((a.Origin - Near(x, y)).Dot(a.Normal.ToVector()) - (b.Origin - Near(x, y)).Dot(b.Normal.ToVector()) * Math.Sign(a.Normal.ToVector().Dot(b.Normal.ToVector()))) < tolerance;
        if (x.Surface.Cylinder is { } c && y.Surface.Cylinder is { } d) return Along(c.Axis, d.Axis) && Math.Abs(c.Radius - d.Radius) < tolerance && OnLine(c.Origin, d.Origin, c.Axis);
        if (x.Surface.Cone is { } e && y.Surface.Cone is { } f) return Along(e.Axis, f.Axis) && Math.Abs(e.SemiAngleRadians - f.SemiAngleRadians) * reach < tolerance && (e.Apex - f.Apex).Length < tolerance * 4;
        if (x.Surface.Torus is { } g && y.Surface.Torus is { } h) return Along(g.Axis, h.Axis) && Math.Abs(g.MajorRadius - h.MajorRadius) < tolerance && Math.Abs(g.MinorRadius - h.MinorRadius) < tolerance && (g.Center - h.Center).Length < tolerance;
        // A sphere or a fitted surface: the same place, size and facing.
        return SameTrim(x, y, tolerance) && x.Normal.Dot(y.Normal) > .9999;
    }

    private static Point3D Near(Shape x, Shape y) => x.Min + (x.Max - x.Min) * .5;
    private static bool SameTrim(Shape x, Shape y, double tolerance)
    {
        var slack = tolerance * 2 + Math.Max(x.Slack, y.Slack); if (x.Surface.Plane is not null) slack = tolerance * 2 + Math.Min(.02, slack);
        return Math.Abs(x.Min.X - y.Min.X) < slack && Math.Abs(x.Min.Y - y.Min.Y) < slack && Math.Abs(x.Min.Z - y.Min.Z) < slack
            && Math.Abs(x.Max.X - y.Max.X) < slack && Math.Abs(x.Max.Y - y.Max.Y) < slack && Math.Abs(x.Max.Z - y.Max.Z) < slack && Math.Abs(x.Area - y.Area) < .002 * Math.Max(x.Area, y.Area) + .01;
    }

    private static bool Touch(Shape x, Shape y, double t) => x.Min.X < y.Max.X + t && y.Min.X < x.Max.X + t && x.Min.Y < y.Max.Y + t && y.Min.Y < x.Max.Y + t && x.Min.Z < y.Max.Z + t && y.Min.Z < x.Max.Z + t;

    /// <summary>How much of the smaller face's outline box lies over the other's, seen along the normal.</summary>
    private static double Overlap(Shape x, Shape y, Vector3D normal)
    {
        var skip = Math.Abs(normal.X) > .9 ? 0 : Math.Abs(normal.Y) > .9 ? 1 : Math.Abs(normal.Z) > .9 ? 2 : -1; double shared = 1, smallA = 1, smallB = 1;
        for (var axis = 0; axis < 3; axis++)
        {
            if (axis == skip) continue;
            var (lo, hi) = (Math.Max(C(x.Min, axis), C(y.Min, axis)), Math.Min(C(x.Max, axis), C(y.Max, axis)));
            shared *= Math.Max(0, hi - lo + 1e-6); smallA *= C(x.Max, axis) - C(x.Min, axis) + 1e-6; smallB *= C(y.Max, axis) - C(y.Min, axis) + 1e-6;
        }
        return shared / Math.Min(smallA, smallB);
    }

    private static double C(Point3D p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
    private static double Line(Point3D p, Point3D q, Vector3D axis) { var d = q - p; return (d - axis * d.Dot(axis)).Length; }

    // ---- features -------------------------------------------------------------------------------------------------

    private readonly record struct Tagged(string Tag, SurveyedHole Hole);

    private static IEnumerable<(Tagged? A, Tagged? B)> MatchHoles(PartFeatureNames a, PartFeatureNames b, Vector3D shift, double tolerance)
    {
        var left = a.Holes.Select(h => new Tagged(h.Tag, h.Hole)).ToList(); var right = b.Holes.Select(h => new Tagged(h.Tag, h.Hole)).ToList();
        static bool Parallel(SurveyedHole x, SurveyedHole y) => Math.Abs(x.Direction.Dot(y.Direction)) > .9999;
        // On the same axis first, whatever its size; then the same size nearest by; then any hole close enough to be the same one.
        Func<Tagged, Tagged, double?>[] rounds =
        [
            (x, y) => Parallel(x.Hole, y.Hole) && Apart(x.Hole, y.Hole, shift) < tolerance * 2 && Reach(x.Hole, y.Hole, shift) ? Math.Abs(x.Hole.Diameter - y.Hole.Diameter) : null,
            (x, y) => Parallel(x.Hole, y.Hole) && Describe(x.Hole) == Describe(y.Hole) ? Apart(x.Hole, y.Hole, shift) : null,
            (x, y) => Parallel(x.Hole, y.Hole) ? Within(Apart(x.Hole, y.Hole, shift) + Math.Abs(x.Hole.Diameter - y.Hole.Diameter), 3 * Math.Max(x.Hole.LargestDiameter, y.Hole.LargestDiameter)) : null,
        ];
        foreach (var round in rounds)
            foreach (var (x, y) in Greedy(left, right, round)) { left.Remove(x); right.Remove(y); yield return (x, y); }
        foreach (var x in left) yield return (x, null);
        foreach (var y in right) yield return (null, y);

        // Two holes on one line through different lugs are two holes.
        static bool Reach(SurveyedHole x, SurveyedHole y, Vector3D shift)
        {
            double At(Point3D p) => (p - x.Mouth).Dot(x.Direction); var (p, q) = (At(y.Mouth + shift), At(y.End + shift)); var (lo, hi) = (Math.Min(p, q), Math.Max(p, q));
            return lo < x.Depth + 1e-6 && hi > -1e-6;
        }
    }

    private static double Apart(SurveyedHole x, SurveyedHole y, Vector3D shift) => Line(x.Mouth, y.Mouth + shift, x.Direction);

    /// <summary>A hole as it is made. A through hole's length is the stock's, not its own.</summary>
    private static string Describe(SurveyedHole hole)
    {
        var text = new StringBuilder(); var shaft = hole.Shaft;
        if (shaft is null) return $"cone Ø{Number(hole.LargestDiameter)}";
        text.Append('Ø').Append(Number(shaft.FromDiameter)).Append(hole.Through ? " through" : $" × {Number(hole.FullDiameterDepth)} deep");
        foreach (var s in hole.Segments.Where(s => s != shaft))
            text.Append(s.Shape switch
            {
                SurveyedBoreShape.Cylinder when Math.Abs(s.FromDiameter - shaft.FromDiameter) < 1e-3 => "",
                SurveyedBoreShape.Cylinder => $", Ø{Number(s.FromDiameter)} × {Number(s.Length)}",
                SurveyedBoreShape.Cone when s.ToDiameter < 1e-2 => $", {Number(Math.Round(s.IncludedAngleDegrees, 1))}° point",
                SurveyedBoreShape.Cone => $", cone Ø{Number(Math.Max(s.FromDiameter, s.ToDiameter))} × {Number(Math.Round(s.IncludedAngleDegrees, 1))}°",
                _ => ""
            });
        return text.ToString();
    }

    private static Point3D Middle(SurveyedSlot s) => s.First.Center + (s.Second.Center - s.First.Center) * .5;
    private static double? Within(double cost, double limit) => cost <= limit ? cost : null;

    private static List<(T A, T B)> Greedy<T>(IReadOnlyList<T> left, IReadOnlyList<T> right, Func<T, T, double?> cost)
    {
        var all = left.SelectMany((x, i) => right.Select((y, j) => (i, j, Cost: cost(x, y)))).Where(c => c.Cost is not null).OrderBy(c => Math.Round(c.Cost!.Value, 6)).ThenBy(c => c.i).ThenBy(c => c.j).ToArray();
        var (usedA, usedB) = (new HashSet<int>(), new HashSet<int>()); var result = new List<(T, T)>();
        foreach (var (i, j, _) in all) if (!usedA.Contains(i) && !usedB.Contains(j)) { usedA.Add(i); usedB.Add(j); result.Add((left[i], right[j])); }
        return result;
    }

    private static (string, string?, string?, string, FaceId[], FaceId[], Point3D?)? Sizes(BrepFeatureSurvey a, BrepFeatureSurvey b, double tolerance)
    {
        var d = b.Size - a.Size; var slack = tolerance * 2 + Math.Max(a.ChordTolerance, b.ChordTolerance);
        if (Math.Abs(d.X) < slack && Math.Abs(d.Y) < slack && Math.Abs(d.Z) < slack) return null;
        static string Text(Vector3D s) => $"{Number(s.X)} × {Number(s.Y)} × {Number(s.Z)} mm";
        return ("Overall size", Text(a.Size), Text(b.Size), string.Join(", ", new[] { ("X", d.X), ("Y", d.Y), ("Z", d.Z) }.Where(x => Math.Abs(x.Item2) >= slack).Select(x => $"{x.Item1} {Signed(x.Item2)} mm")), [], [], null);
    }

    private static string Curved(Shape x, Shape y, double tolerance)
    {
        if (x.Surface.Torus is { } a && y.Surface.Torus is { } b && Math.Abs(a.MinorRadius - b.MinorRadius) >= tolerance) return $"round R{Number(a.MinorRadius)} to R{Number(b.MinorRadius)}";
        if (x.Surface.Cone is { } c && y.Surface.Cone is { } d && Math.Abs(c.SemiAngleRadians - d.SemiAngleRadians) > 1e-5) return $"cone angle {Signed((d.SemiAngleRadians - c.SemiAngleRadians) * 360 / Math.PI)}°";
        var moved = ((x.Min - y.Min).Length + (x.Max - y.Max).Length) / 2; return moved < tolerance * 2 && Math.Abs(x.Area - y.Area) < .002 * x.Area ? "" : "shape or place changed";
    }

    private static string Differences(double tolerance, params (string Name, double Before, double After)[] values) =>
        string.Join(", ", values.Where(v => Math.Abs(v.After - v.Before) >= tolerance).Select(v => v.Name == "moved" ? $"moved {Number(Math.Abs(v.After))} mm" : $"{v.Name} {Signed(v.After - v.Before)} mm"));

    // ---- requirements ---------------------------------------------------------------------------------------------

    private static int Requirements(PartFeatureNames a, PartFeatureNames b, RevisionSide before, RevisionSide after, IReadOnlyDictionary<FaceId, FaceId> mate, IReadOnlyDictionary<string, string> tags,
        Action<RevisionSubject, (string, string?, string?, string, FaceId[], FaceId[], Point3D?)?> add)
    {
        var (mapA, mapB) = (PartFeatureNames.FaceMap(before.Body), PartFeatureNames.FaceMap(after.Body));
        var left = before.Requirements.Select(i => (Item: i, Faces: i.GeometricFaceEntityIds.Where(mapA.ContainsKey).Select(f => mapA[f]).Distinct().ToArray())).ToList();
        var right = after.Requirements.Select(i => (Item: i, Faces: i.GeometricFaceEntityIds.Where(mapB.ContainsKey).Select(f => mapB[f]).Distinct().ToArray())).ToList();
        static RevisionSubject Subject(Step242SemanticPmiInspectionItem i) => i.Kind switch { "Datum" => RevisionSubject.Datum, "Annotation" => i.Role is null ? RevisionSubject.Note : RevisionSubject.Tolerance, "Dimension" or "Diameter" => RevisionSubject.Dimension, _ => RevisionSubject.Tolerance };
        static string Text(Step242SemanticPmiInspectionItem i)
        {
            if (i.Kind == "Datum") return "datum " + i.Name; if (i.Kind == "Annotation") return (i.Role switch { "finish" => "surface finish ", "weld" => "weld ", _ => "" }) + (i.Text?.Trim() ?? "");
            var row = FirmamentDrawingCompiler.ScheduleRow("", i with { Name = "", Quantity = null }, null);
            return $"{row[1].ToLowerInvariant()} {row[2]}{(row[3] == "-" ? "" : " | " + row[3])}";
        }
        // The same kind of requirement on the same feature. Names and entity numbers belong to the file, not the part.
        double? Cost((Step242SemanticPmiInspectionItem Item, FaceId[] Faces) x, (Step242SemanticPmiInspectionItem Item, FaceId[] Faces) y)
        {
            if (x.Item.Role != y.Item.Role) return null;
            if (x.Item.Kind != y.Item.Kind && !(Subject(x.Item) == RevisionSubject.Dimension && Subject(y.Item) == RevisionSubject.Dimension)) return null;
            if (x.Item.Kind == "Datum") return x.Item.Name == y.Item.Name ? 0 : null;
            var mapped = x.Faces.Where(mate.ContainsKey).Select(f => mate[f]).ToHashSet();
            var shared = x.Faces.Length == 0 && y.Faces.Length == 0 ? 1 : mapped.Count(y.Faces.Contains) / (double)Math.Max(1, Math.Max(x.Faces.Length, y.Faces.Length));
            if (shared == 0) return null;
            return (1 - shared) * 4 + (Text(x.Item) == Text(y.Item) ? 0 : 1) + (x.Item.DimensionKind == y.Item.DimensionKind ? 0 : 2);
        }
        var same = 0;
        foreach (var (x, y) in Greedy(left, right, Cost))
        {
            left.Remove(x); right.Remove(y);
            var (was, now) = (Text(x.Item), Text(y.Item));
            var onA = x.Faces.Length == 0 ? "whole part" : a.Of(x.Faces); var onB = y.Faces.Length == 0 ? "whole part" : b.Of(y.Faces);
            var relocated = x.Faces.Length > 0 && y.Faces.Length > 0 && !x.Faces.Any(f => mate.TryGetValue(f, out var g) && y.Faces.Contains(g));
            if (was == now && !relocated) { same++; continue; }
            add(Subject(x.Item), (Both(onA, onB), relocated ? $"{was} on {onA}" : was, relocated ? $"{now} on {onB}" : now, relocated ? "applies to another feature" : Change(x.Item, y.Item), x.Faces, y.Faces, null));
        }
        foreach (var (item, faces) in left) add(Subject(item), (faces.Length == 0 ? "whole part" : a.Of(faces), Text(item), null, Word(item) + " removed", faces, [], null));
        foreach (var (item, faces) in right) add(Subject(item), (faces.Length == 0 ? "whole part" : b.Of(faces), null, Text(item), Word(item) + " added", [], faces, null));
        return same;

        static string Word(Step242SemanticPmiInspectionItem i) => Subject(i).ToString().ToLowerInvariant();
        static string Change(Step242SemanticPmiInspectionItem x, Step242SemanticPmiInspectionItem y)
        {
            var what = new List<string>();
            double? Band(Step242SemanticPmiInspectionItem i) => i.Kind is "Dimension" or "Diameter" ? i.TolerancePlus + i.ToleranceMinus : i.Value;
            if (i(x) && x.Value is { } p && y.Value is { } q && Math.Abs(p - q) > 1e-9) what.Add($"nominal {Signed(x.ValueUnit == "rad" ? (q - p) * 180 / Math.PI : q - p)}");
            if (Band(x) is { } s && Band(y) is { } t && Math.Abs(s - t) > 1e-9) what.Add($"{(t < s ? "tighter" : "looser")}: {Number(s)} to {Number(t)} wide");
            else if (Band(x) is null != Band(y) is null) what.Add(Band(y) is null ? "its limits were dropped" : "limits were added");
            var (da, db) = (Frame(x), Frame(y)); if (da != db) what.Add($"datums {da} to {db}");
            return what.Count > 0 ? string.Join(", ", what) : "wording or modifiers changed";
            static bool i(Step242SemanticPmiInspectionItem item) => item.Kind is "Dimension" or "Diameter";
            static string Frame(Step242SemanticPmiInspectionItem item) => item.DatumReferenceFrames.Count > 0 ? string.Join(" ", item.DatumReferenceFrames.Select(f => string.Join("|", f.Labels))) : item.DatumReferences.Count > 0 ? string.Join("|", item.DatumReferences) : "none";
        }
    }

    // ---- words ----------------------------------------------------------------------------------------------------

    private static string Both(string a, string b) => a == b ? a : $"{a} (now {b})";
    private static string Number(double v) { var r = Math.Round(v, 3); return (r == 0 ? 0 : r).ToString("0.###", CultureInfo.InvariantCulture); }
    private static string Signed(double v) => (v > 0 ? "+" : "") + Number(v);
    private static string Vector(Vector3D v) => $"({Number(v.X)}, {Number(v.Y)}, {Number(v.Z)}) mm";
    private static string Facing(Vector3D n) => n.X > .9999 ? "+X" : n.X < -.9999 ? "-X" : n.Y > .9999 ? "+Y" : n.Y < -.9999 ? "-Y" : n.Z > .9999 ? "+Z" : n.Z < -.9999 ? "-Z" : $"({Number(n.X)}, {Number(n.Y)}, {Number(n.Z)})";

    /// <summary>The report in the form of a source diff: one hunk a feature, what was with a minus and what is with a plus.</summary>
    public static string Patch(RevisionCompareReport report)
    {
        var text = new StringBuilder().Append("--- ").Append(report.Before).Append("\n+++ ").Append(report.After).Append('\n');
        foreach (var c in report.Changes)
        {
            text.Append("@@ ").Append(c.Id).Append(' ').Append(c.Subject.ToString().ToLowerInvariant()).Append(' ').Append(c.Feature).Append(" @@ ").Append(c.Summary).Append('\n');
            if (c.Before is not null) text.Append("- ").Append(c.Before).Append('\n');
            if (c.After is not null) text.Append("+ ").Append(c.After).Append('\n');
        }
        text.Append(report.Same ? "No change in geometry or stated requirements.\n" : "").Append($"# {report.UnchangedFaces} faces unchanged, {report.RetrimmedFaces} retrimmed by a neighbour, {report.UnchangedRequirements} requirements unchanged; tolerance {Number(report.Tolerance)} mm\n");
        foreach (var note in report.Notes) text.Append("# ").Append(note).Append('\n');
        return text.ToString();
    }
}
