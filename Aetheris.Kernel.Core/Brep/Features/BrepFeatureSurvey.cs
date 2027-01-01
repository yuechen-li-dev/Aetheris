using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

public enum SurveyedBoreShape { Cylinder, Cone, Round, Ball }

/// <summary>One coaxial length of a hole, measured from the mouth along the hole's direction.</summary>
public sealed record SurveyedBoreSegment(SurveyedBoreShape Shape, double From, double To, double FromDiameter, double ToDiameter, IReadOnlyList<FaceId> Faces)
{
    public double Length => To - From;
    /// <summary>A cone's full included angle.</summary>
    public double IncludedAngleDegrees => Shape == SurveyedBoreShape.Cone
        ? 2 * double.Atan(double.Abs(FromDiameter - ToDiameter) / 2 / double.Max(Length, 1e-12)) * 180 / double.Pi : 0;
}

/// <summary>A round opening: coaxial walls that close all the way round, from the mouth inwards.</summary>
public sealed record SurveyedHole(Point3D Mouth, Vector3D Direction, IReadOnlyList<SurveyedBoreSegment> Segments, bool Through, bool FlatMouth)
{
    public double Depth => Segments[^1].To;
    public Point3D End => Mouth + Direction * Depth;
    /// <summary>The narrowest straight wall: the drilled size. A hole of cones alone has its largest mouth.</summary>
    public double Diameter => Shaft?.FromDiameter ?? Segments.Max(s => double.Max(s.FromDiameter, s.ToDiameter));
    public SurveyedBoreSegment? Shaft => Segments.Where(s => s.Shape == SurveyedBoreShape.Cylinder).MinBy(s => s.FromDiameter);
    public double LargestDiameter => Segments.Max(s => double.Max(s.FromDiameter, s.ToDiameter));
    public IEnumerable<FaceId> Faces => Segments.SelectMany(s => s.Faces);
    /// <summary>Depth of full diameter: where the last straight wall of the drilled size ends.</summary>
    public double FullDiameterDepth => Segments.Where(s => s.Shape == SurveyedBoreShape.Cylinder).Select(s => s.To).DefaultIfEmpty(Depth).Max();
}

/// <summary>An inside or outside round that does not close: a pocket corner, a slot end, a plate corner.</summary>
public sealed record SurveyedRound(FaceId Face, bool Inside, double Radius, Point3D Center, Vector3D Axis, double From, double To, double SpanDegrees)
{
    public double Length => To - From;
}

/// <summary>Two inside half rounds joined by parallel walls.</summary>
public sealed record SurveyedSlot(SurveyedRound First, SurveyedRound Second, double Width, double CenterDistance, IReadOnlyList<FaceId> Faces)
{
    public double OverallLength => CenterDistance + Width;
}

public sealed record SurveyedBoss(FaceId Face, double Diameter, Point3D Center, Vector3D Axis, double From, double To);

/// <summary>A flat face: outward normal and the signed distance of its plane from the model origin along it.</summary>
public sealed record SurveyedPlane(FaceId Face, Vector3D Normal, double Offset, double Area, Point3D Inside);

/// <summary>
/// What a shop reads off a solid before quoting it: round holes with their steps, slots, pocket and outside rounds, round
/// bosses and flat faces, each with its size and place. Sizes and axes come from the exact surfaces. How far a wall
/// reaches along its axis, whether it closes, and whether its ends are open come from the trimmed face's mesh, whose
/// vertices lie on the face's own edges. Nothing is inferred about intent: a hole is a hole by shape alone.
/// </summary>
public sealed class BrepFeatureSurvey
{
    private sealed record Band(SurveyedBoreShape Shape, Vector3D Axis, Point3D Foot, double Low, double High, double LowRadius, double HighRadius,
        bool LowFlat, bool HighFlat, List<FaceId> Faces);

    private sealed record Turned(SurveyedBoreShape Shape, Vector3D Axis, Point3D Foot, double Low, double High, double LowRadius, double HighRadius,
        bool LowFlat, bool HighFlat, bool[] Turn, FaceId Face);

    public required IReadOnlyList<SurveyedHole> Holes { get; init; }
    public required IReadOnlyList<SurveyedSlot> Slots { get; init; }
    public required IReadOnlyList<SurveyedRound> Rounds { get; init; }
    public required IReadOnlyList<SurveyedBoss> Bosses { get; init; }
    public required IReadOnlyList<SurveyedPlane> Planes { get; init; }
    public required IReadOnlyList<DisplayFaceMeshPatch> Patches { get; init; }
    public required BrepMeshRays Rays { get; init; }
    public required Point3D Minimum { get; init; }
    public required Point3D Maximum { get; init; }
    /// <summary>The largest gap between the mesh and the surfaces it samples.</summary>
    public required double ChordTolerance { get; init; }
    /// <summary>Faces that could not be meshed and so were not read.</summary>
    public required IReadOnlyList<FaceId> UnreadFaces { get; init; }
    /// <summary>+1 when the mesh's normals point out of the material, −1 when the imported shell is turned inside out.</summary>
    public required double Orientation { get; init; }
    public Vector3D Size => Maximum - Minimum;

    public static BrepFeatureSurvey? Read(BrepBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var vertices = body.Topology.Vertices.Select(v => body.TryGetVertexPoint(v.Id, out var p) ? (Point3D?)p : null).OfType<Point3D>().ToArray();
        var diagonal = vertices.Length < 2 ? 10 : new Vector3D(vertices.Max(p => p.X) - vertices.Min(p => p.X),
            vertices.Max(p => p.Y) - vertices.Min(p => p.Y), vertices.Max(p => p.Z) - vertices.Min(p => p.Z)).Length;
        var chord = double.Clamp(diagonal / 4000d, 0.002d, 0.05d);
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.Default with { ChordTolerance = chord, AngularToleranceRadians = double.Pi / 36d, MaximumSegments = 1024 });
        if (!mesh.IsSuccess) return null;
        var patches = mesh.Value.FacePatches.Where(p => p.TriangleIndices.Count > 0).ToArray();
        if (patches.Length == 0) return null;
        var minimum = new Point3D(patches.Min(p => p.Positions.Min(q => q.X)), patches.Min(p => p.Positions.Min(q => q.Y)), patches.Min(p => p.Positions.Min(q => q.Z)));
        var maximum = new Point3D(patches.Max(p => p.Positions.Max(q => q.X)), patches.Max(p => p.Positions.Max(q => q.Y)), patches.Max(p => p.Positions.Max(q => q.Z)));
        var size = (maximum - minimum).Length;
        var tolerance = double.Max(1e-4, size * 1e-7);
        var orientation = SignedVolume(patches) < 0 ? -1d : 1d;
        var rays = new BrepMeshRays(patches);

        var bands = new List<Band>();
        var turned = new List<Turned>();
        var open = new List<SurveyedRound>();
        var convex = new List<SurveyedBoss>();
        var planes = new List<SurveyedPlane>();
        var cylinders = new List<(FaceId Face, Vector3D Axis, Point3D Foot, double Radius, double Low, double High, bool LowFlat, bool HighFlat, bool Inside, bool[] Turn)>();
        foreach (var patch in patches)
        {
            if (!body.TryGetFaceSurfaceGeometry(patch.FaceId, out var surface) || surface is null) continue;
            if (surface.Plane is { } plane)
            {
                var normal = MeanNormal(patch) * orientation;
                var n = plane.Normal.ToVector();
                if (n.Dot(normal) < 0) n = -n;
                var (area, inside) = Largest(patch);
                planes.Add(new(patch.FaceId, n, (plane.Origin - Point3D.Origin).Dot(n), area, inside));
                continue;
            }
            var (axis, origin) = surface.Cylinder is { } c ? (c.Axis.ToVector(), c.Origin)
                : surface.Cone is { } k ? (k.Axis.ToVector(), k.Apex)
                : surface.Torus is { } t ? (t.Axis.ToVector(), t.Center) : (default, default);
            if (axis.LengthSquared < .5) continue;
            axis = Canonical(axis);
            // The axis line's own name: its point nearest the model origin.
            var foot = origin - axis * (origin - Point3D.Origin).Dot(axis);
            double Station(Point3D p) => (p - Point3D.Origin).Dot(axis);
            double Radial(Point3D p) { var d = p - foot; return (d - axis * d.Dot(axis)).Length; }
            var low = patch.Positions.Min(Station); var high = patch.Positions.Max(Station);
            var turn = Turn(patch, axis, foot);
            // Inside when the material's outward normal points at the axis.
            var towards = 0d;
            for (var i = 0; i < patch.Positions.Count; i++)
            {
                var d = patch.Positions[i] - foot; var r = d - axis * d.Dot(axis);
                if (r.Length > 1e-9 && i < patch.Normals.Count) towards += r.Dot(patch.Normals[i]) * orientation / r.Length;
            }
            var inside2 = towards < 0;
            var (lowFlat, highFlat) = FlatEnds(body, patch.FaceId, axis, low, high, tolerance);
            if (surface.Cylinder is { } cylinder)
                cylinders.Add((patch.FaceId, axis, foot, cylinder.Radius, low, high, lowFlat, highFlat, inside2, turn));
            else if (surface.Torus is not null || inside2)
                turned.Add(new(surface.Cone is not null ? SurveyedBoreShape.Cone : SurveyedBoreShape.Round, axis, foot, low, high,
                    patch.Positions.Where(p => Station(p) <= low + tolerance).Average(Radial), patch.Positions.Where(p => Station(p) >= high - tolerance).Average(Radial), lowFlat, highFlat, turn, patch.FaceId));
        }

        // Cones and rounds split into halves are one turn as well.
        foreach (var group in turned.GroupBy(t => (t.Shape, Key(t.Axis, t.Foot, tolerance), Near(t.Low), Near(t.High), Near(t.LowRadius), Near(t.HighRadius))))
        {
            var turn = new bool[TurnBins]; foreach (var part in group) for (var b = 0; b < TurnBins; b++) turn[b] |= part.Turn[b];
            var t = group.First();
            if (Closed(turn)) bands.Add(new(t.Shape, t.Axis, t.Foot, t.Low, t.High, t.LowRadius, t.HighRadius, group.All(p => p.LowFlat), group.All(p => p.HighFlat), group.Select(p => p.Face).ToList()));
        }
        long Near(double v) => (long)double.Round(v / (tolerance * 10) + .37);

        // A wall split into half or quarter faces is one wall.
        foreach (var group in cylinders.GroupBy(c => (c.Inside, Key(c.Axis, c.Foot, tolerance), (long)double.Round(c.Radius / tolerance + .37))))
        {
            var rest = group.OrderBy(c => c.Low).ToList();
            while (rest.Count > 0)
            {
                var members = new List<int> { 0 }; var high = rest[0].High;
                for (var i = 1; i < rest.Count; i++) if (rest[i].Low < high - tolerance) { members.Add(i); high = double.Max(high, rest[i].High); }
                var parts = members.Select(i => rest[i]).ToArray();
                for (var i = members.Count - 1; i >= 0; i--) rest.RemoveAt(members[i]);
                var turn = new bool[TurnBins];
                foreach (var part in parts) for (var b = 0; b < TurnBins; b++) turn[b] |= part.Turn[b];
                var first = parts[0]; var low = parts.Min(p => p.Low);
                if (Closed(turn) && first.Inside)
                    bands.Add(new(SurveyedBoreShape.Cylinder, first.Axis, first.Foot, low, high, first.Radius, first.Radius,
                        parts.All(p => p.LowFlat && double.Abs(p.Low - low) < tolerance), parts.All(p => p.HighFlat && double.Abs(p.High - high) < tolerance), parts.Select(p => p.Face).ToList()));
                else if (Closed(turn))
                    convex.Add(new(first.Face, 2 * first.Radius, first.Foot, first.Axis, low, high));
                else
                    open.AddRange(parts.Select(p => new SurveyedRound(p.Face, p.Inside, p.Radius, p.Foot + p.Axis * ((p.Low + p.High) / 2), p.Axis, p.Low, p.High,
                        360d * p.Turn.Count(x => x) / TurnBins)));
            }
        }

        var neighbours = Neighbours(body);
        var planeFaces = planes.ToDictionary(p => p.Face, p => p.Normal);
        var holes = new List<SurveyedHole>();
        foreach (var line in bands.GroupBy(b => Key(b.Axis, b.Foot, tolerance)))
            foreach (var chain in Chains([.. line.OrderBy(b => b.Low).ThenBy(b => b.High)], neighbours, planeFaces, tolerance))
                if (Hole(chain, rays, tolerance) is { } hole) holes.Add(hole);

        // A closed round or cone that no straight wall or open end claims is not a hole; its faces stay unread as such.
        var slots = FindSlots(open, neighbours, planeFaces, tolerance);
        var inSlots = slots.SelectMany(s => new[] { s.First.Face, s.Second.Face }).ToHashSet();
        return new BrepFeatureSurvey
        {
            Holes = holes.OrderBy(h => Major(h.Direction)).ThenBy(h => h.Diameter).ThenBy(h => h.Mouth.X).ThenBy(h => h.Mouth.Y).ThenBy(h => h.Mouth.Z).ToArray(),
            Slots = slots, Rounds = open.Where(r => !inSlots.Contains(r.Face)).ToArray(), Bosses = convex, Planes = planes, Patches = patches, Rays = rays,
            Minimum = minimum, Maximum = maximum, ChordTolerance = chord, Orientation = orientation,
            UnreadFaces = body.Topology.Faces.Select(f => f.Id).Where(f => patches.All(p => p.FaceId != f)).ToArray()
        };
    }

    private static int Major(Vector3D d) => double.Abs(d.Z) > .999 ? 0 : double.Abs(d.Y) > .999 ? 1 : double.Abs(d.X) > .999 ? 2 : 3;

    private static SurveyedHole? Hole(IReadOnlyList<Band> chain, BrepMeshRays rays, double tolerance)
    {
        if (chain.All(b => b.Shape == SurveyedBoreShape.Round)) return null;
        var axis = chain[0].Axis; var foot = chain[0].Foot;
        var low = chain.Min(b => b.Low); var high = chain.Max(b => b.High);
        var lowBand = chain.First(b => b.Low == low); var highBand = chain.Last(b => b.High == high);
        // An end is open when the axis just beyond it is outside the material.
        var step = double.Max(tolerance * 20, 1e-3);
        // A drill point closes its own end; the tip itself is too fine a target to probe.
        bool Open(double station, double radius) => radius > tolerance * 10 && !rays.Contains(foot + axis * station + new Vector3D(1.3e-5, -0.7e-5, 0.9e-5));
        var lowOpen = Open(low - step, lowBand.LowRadius); var highOpen = Open(high + step, highBand.HighRadius);
        if (!lowOpen && !highOpen) return null; // a closed cavity is not an opening
        bool fromHigh;
        if (lowOpen != highOpen) fromHigh = highOpen;
        else
        {
            // Both ends open: the wider one is where the tool enters; at equal width, the end facing + along the axis.
            fromHigh = highBand.HighRadius >= lowBand.LowRadius - tolerance;
        }
        var mouth = foot + axis * (fromHigh ? high : low);
        var direction = fromHigh ? -axis : axis;
        var segments = (fromHigh ? chain.OrderByDescending(b => b.High) : chain.OrderBy(b => b.Low)).Select(b => fromHigh
            ? new SurveyedBoreSegment(b.Shape, high - b.High, high - b.Low, 2 * b.HighRadius, 2 * b.LowRadius, b.Faces)
            : new SurveyedBoreSegment(b.Shape, b.Low - low, b.High - low, 2 * b.LowRadius, 2 * b.HighRadius, b.Faces)).ToArray();
        return new(mouth, direction, segments, lowOpen && highOpen, fromHigh ? highBand.HighFlat : lowBand.LowFlat);
    }

    /// <summary>Coaxial walls that meet: along an edge, or through the flat ring between a step's two diameters.</summary>
    private static IEnumerable<IReadOnlyList<Band>> Chains(IReadOnlyList<Band> bands, IReadOnlyDictionary<FaceId, HashSet<FaceId>> neighbours,
        IReadOnlyDictionary<FaceId, Vector3D> planes, double tolerance)
    {
        var left = bands.ToList();
        bool Meet(Band a, Band b)
        {
            if (b.Low > a.High + tolerance || a.Low > b.High + tolerance) return false;
            if (a.Low < b.High - tolerance && b.Low < a.High - tolerance) return false; // side by side: a groove around a hole
            var touchA = a.Faces.SelectMany(f => neighbours[f]).ToHashSet();
            if (b.Faces.Any(touchA.Contains)) return true;
            return b.Faces.SelectMany(f => neighbours[f]).Any(f => touchA.Contains(f) && planes.TryGetValue(f, out var n) && double.Abs(n.Dot(a.Axis)) > 1 - 1e-6);
        }
        while (left.Count > 0)
        {
            var chain = new List<Band> { left[0] }; left.RemoveAt(0);
            for (var grew = true; grew;)
            {
                grew = false;
                for (var i = 0; i < left.Count; i++)
                    if (chain.Any(b => Meet(b, left[i]))) { chain.Add(left[i]); left.RemoveAt(i); grew = true; break; }
            }
            yield return chain.OrderBy(b => b.Low).ThenBy(b => b.High).ToArray();
        }
    }

    private static IReadOnlyList<SurveyedSlot> FindSlots(IReadOnlyList<SurveyedRound> rounds, IReadOnlyDictionary<FaceId, HashSet<FaceId>> neighbours,
        IReadOnlyDictionary<FaceId, Vector3D> planes, double tolerance)
    {
        var halves = rounds.Where(r => r.Inside && double.Abs(r.SpanDegrees - 180) < 6).ToList();
        var slots = new List<SurveyedSlot>();
        while (halves.Count > 0)
        {
            var a = halves[0]; halves.RemoveAt(0);
            for (var i = 0; i < halves.Count; i++)
            {
                var b = halves[i];
                if (double.Abs(a.Radius - b.Radius) > tolerance || double.Abs(a.Axis.Dot(b.Axis)) < 1 - 1e-9) continue;
                var walls = neighbours[a.Face].Intersect(neighbours[b.Face]).Where(f => planes.TryGetValue(f, out var n) && double.Abs(n.Dot(a.Axis)) < 1e-6).ToArray();
                if (walls.Length != 2) continue;
                var apart = b.Center - a.Center; apart -= a.Axis * apart.Dot(a.Axis);
                slots.Add(new(a, b, 2 * a.Radius, apart.Length, [a.Face, b.Face, .. walls]));
                halves.RemoveAt(i);
                break;
            }
        }
        return slots;
    }

    private const int TurnBins = 72;
    private static bool Closed(bool[] turn) => turn.Count(x => x) >= TurnBins - 1;

    /// <summary>Which 5° sectors around the axis a face covers.</summary>
    private static bool[] Turn(DisplayFaceMeshPatch patch, Vector3D axis, Point3D foot)
    {
        var bins = new bool[TurnBins];
        var x = axis.Cross(double.Abs(axis.Z) < .9 ? new Vector3D(0, 0, 1) : new Vector3D(1, 0, 0)); x /= x.Length; var y = axis.Cross(x);
        double Angle(Point3D p) => double.Atan2((p - foot).Dot(y), (p - foot).Dot(x));
        for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
        {
            var a = Angle(patch.Positions[patch.TriangleIndices[i]]);
            double Near(double v) { v -= a; return a + v - 2 * double.Pi * double.Round(v / (2 * double.Pi)); }
            var b = Near(Angle(patch.Positions[patch.TriangleIndices[i + 1]])); var c = Near(Angle(patch.Positions[patch.TriangleIndices[i + 2]]));
            var low = double.Min(a, double.Min(b, c)); var high = double.Max(a, double.Max(b, c));
            if (high - low > double.Pi) continue; // a triangle at a cone's apex has no sector
            // A sector counts when its middle is covered, so a half round covers 180° and not its neighbours' edges too.
            for (var k = (int)double.Ceiling(low / (2 * double.Pi) * TurnBins - .5 - 1e-6); k + .5 <= high / (2 * double.Pi) * TurnBins + 1e-6; k++)
                bins[((k % TurnBins) + TurnBins) % TurnBins] = true;
        }
        return bins;
    }

    private static (bool Low, bool High) FlatEnds(BrepBody body, FaceId face, Vector3D axis, double low, double high, double tolerance)
    {
        // An end is flat when its edge is one circle square to the axis.
        bool lowFlat = false, highFlat = false;
        foreach (var coedge in body.Topology.GetFace(face).LoopIds.Select(body.Topology.GetLoop).SelectMany(l => l.CoedgeIds).Select(body.Topology.GetCoedge))
        {
            if (!body.TryGetEdgeCurve(coedge.EdgeId, out var curve) || curve?.Circle3 is not { } circle || double.Abs(circle.Normal.ToVector().Dot(axis)) < 1 - 1e-9) continue;
            var station = (circle.Center - Point3D.Origin).Dot(axis);
            lowFlat |= double.Abs(station - low) < tolerance * 10; highFlat |= double.Abs(station - high) < tolerance * 10;
        }
        return (lowFlat, highFlat);
    }

    /// <summary>The faces across each face's edges.</summary>
    public static IReadOnlyDictionary<FaceId, HashSet<FaceId>> Neighbours(BrepBody body)
    {
        var owner = body.Topology.Faces.SelectMany(f => f.LoopIds.Select(l => (l, f.Id))).ToDictionary(x => x.l, x => x.Id);
        var result = body.Topology.Faces.ToDictionary(f => f.Id, _ => new HashSet<FaceId>());
        foreach (var uses in body.Topology.Coedges.Where(c => owner.ContainsKey(c.LoopId)).GroupBy(c => c.EdgeId))
        {
            var faces = uses.Select(c => owner[c.LoopId]).Distinct().ToArray();
            foreach (var a in faces) foreach (var b in faces) if (a != b) result[a].Add(b);
        }
        return result;
    }

    private static Vector3D Canonical(Vector3D v) => v.Z > 1e-9 || double.Abs(v.Z) <= 1e-9 && (v.Y > 1e-9 || double.Abs(v.Y) <= 1e-9 && v.X > 0) ? v : -v;

    private static (long, long, long, long, long, long) Key(Vector3D axis, Point3D foot, double tolerance)
    {
        // Off-centre bins: nominal sizes are round numbers and must not sit on a bin's edge.
        static long Q(double v, double step) => (long)double.Round(v / step + .37);
        var step = tolerance * 10;
        return (Q(axis.X, 1e-5), Q(axis.Y, 1e-5), Q(axis.Z, 1e-5), Q(foot.X, step), Q(foot.Y, step), Q(foot.Z, step));
    }

    private static Vector3D MeanNormal(DisplayFaceMeshPatch patch) => patch.Normals.Aggregate(Vector3D.Zero, (a, n) => a + n);

    private static (double Area, Point3D Inside) Largest(DisplayFaceMeshPatch patch)
    {
        var total = 0d; var best = -1d; var at = patch.Positions[0];
        for (var i = 0; i + 2 < patch.TriangleIndices.Count; i += 3)
        {
            var (a, b, c) = (patch.Positions[patch.TriangleIndices[i]], patch.Positions[patch.TriangleIndices[i + 1]], patch.Positions[patch.TriangleIndices[i + 2]]);
            var area = (b - a).Cross(c - a).Length / 2; total += area;
            if (area > best) { best = area; at = new((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3, (a.Z + b.Z + c.Z) / 3); }
        }
        return (total, at);
    }

    private static double SignedVolume(IEnumerable<DisplayFaceMeshPatch> patches)
    {
        var volume = 0d;
        foreach (var p in patches)
            for (var i = 0; i + 2 < p.TriangleIndices.Count; i += 3)
            {
                var a = p.Positions[p.TriangleIndices[i]] - Point3D.Origin; var b = p.Positions[p.TriangleIndices[i + 1]] - Point3D.Origin; var c = p.Positions[p.TriangleIndices[i + 2]] - Point3D.Origin;
                volume += a.Dot(b.Cross(c));
            }
        return volume;
    }
}
