using System.Globalization;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Step242;

/// <summary>What an edit meant for one source requirement on the edited feature. <c>Consequence</c> is
/// <c>governs-successor</c> (a size or geometric tolerance now applies to the new feature), <c>datum-moved</c> or
/// <c>location-unchanged</c>.</summary>
public sealed record Step242PmiConsequence(int EntityId, string Kind, string Name, string Consequence);

public sealed partial class Step242PmiTransfer
{
    private const double Same = 1e-6;
    // Source faces whose successor carries a new face identity, in addition to the source bindings the body still holds.
    private IReadOnlyDictionary<int, FaceId> replaced = new Dictionary<int, FaceId>();

    /// <summary>Requirements on the edited feature after <see cref="Rebind"/>; empty when none touched it.</summary>
    public IReadOnlyList<Step242PmiConsequence> Consequences { get; private init; } = [];

    /// <summary>Carries the source annotations across an edit. Requirements on untouched faces are kept by construction.
    /// Those on a changed face follow it to its successor. A size, angle or location that the edit changes contradicts its
    /// requirement, and so does removing a feature that one applies to: the edit is refused, with both values.</summary>
    /// <param name="successor">The edited body.</param>
    /// <param name="faces">Every source face that has a successor.</param>
    /// <param name="edited">The source faces the edit changed; without a successor they were removed.</param>
    public KernelResult<Step242PmiTransfer> Rebind(BrepBody successor, IReadOnlyDictionary<FaceId, FaceId> faces, IReadOnlyCollection<FaceId> edited)
    {
        ArgumentNullException.ThrowIfNull(successor);
        try
        {
            var source = witness;
            var moved = edited.ToHashSet();
            // The correspondence is a claim by the editor. Everything it calls unedited must have kept its surface.
            foreach (var face in source.Topology.Faces.Select(f => f.Id).Where(id => !moved.Contains(id)))
                if (!faces.TryGetValue(face, out var target) || source.GetFaceSurface(face) != successor.GetFaceSurface(target))
                    throw new PmiTransferException($"Face {face.Value} was not part of the edit, but its surface has no identical successor.");
            var entityOf = source.Bindings.FaceBindings.Where(b => b.SourceStepEntityId is not null).ToDictionary(b => b.FaceId, b => b.SourceStepEntityId!.Value);
            var faceOf = entityOf.ToDictionary(p => p.Value, p => p.Key);
            var editedFaces = moved.Where(entityOf.ContainsKey).Select(id => entityOf[id]).ToHashSet();
            HashSet<int> Geometry(IEnumerable<FaceId> of) => of.Select(id => entityOf.GetValueOrDefault(id)).Concat(of.SelectMany(id => source.Topology.GetFace(id).LoopIds)
                .SelectMany(id => source.Topology.GetLoop(id).CoedgeIds).Select(id => source.Bindings.GetEdgeBinding(source.Topology.GetCoedge(id).EdgeId).SourceStepEntityId ?? 0)).Where(id => id != 0).ToHashSet();
            var consequences = Consequence(source, successor, faces, faceOf, editedFaces, Geometry(moved), Geometry(moved.Where(id => !faces.ContainsKey(id)).ToArray()));
            return KernelResult<Step242PmiTransfer>.Success(new(this, successor)
            {
                Consequences = consequences,
                // A face that only moved still carries its source entity, and needs no second entry.
                replaced = moved.Where(id => entityOf.ContainsKey(id) && faces.ContainsKey(id)
                        && successor.Bindings.GetFaceBinding(faces[id]).SourceStepEntityId != entityOf[id])
                    .ToDictionary(id => entityOf[id], id => faces[id])
            });
        }
        catch (PmiTransferException error) { return Failure<Step242PmiTransfer>("pmi-edit-contradicts-source", error.Message); }
    }

    private IReadOnlyList<Step242PmiConsequence> Consequence(BrepBody source, BrepBody successor, IReadOnlyDictionary<FaceId, FaceId> faces,
        Dictionary<int, FaceId> faceOf, HashSet<int> editedFaces, HashSet<int> editedGeometry, HashSet<int> removedGeometry)
    {
        // Which aspects of the part does each geometric item belong to?
        var items = new Dictionary<int, HashSet<int>>();
        var usages = new HashSet<int>();
        foreach (var id in selected)
        {
            var entity = entities[id];
            if (entity.Name is not ("GEOMETRIC_ITEM_SPECIFIC_USAGE" or "ITEM_IDENTIFIED_REPRESENTATION_USAGE")) continue;
            usages.Add(id);
            if (entity.Arguments.ElementAtOrDefault(2) is not Step242EntityReference aspect) continue;
            if (!items.TryGetValue(aspect.TargetId, out var set)) items[aspect.TargetId] = set = [];
            foreach (var argument in entity.Arguments.Skip(4)) set.UnionWith(References(argument));
        }
        var owners = selected.FirstOrDefault(id => !usages.Contains(id) && !solidGeometry.Contains(id) && !IsBoundary(entities[id])
            && References(entities[id].Instance).Any(editedGeometry.Contains));
        if (owners != 0) throw new PmiTransferException($"{Describe(entities[owners])} refers to the edited feature in a way that cannot be carried across.");

        var links = selected.Select(id => entities[id]).Where(e => e.Name is "SHAPE_ASPECT_RELATIONSHIP" or "SHAPE_ASPECT_DERIVING_RELATIONSHIP" or "FEATURE_FOR_DATUM_TARGET_RELATIONSHIP")
            .Select(e => References(e.Instance).Where(entities.ContainsKey).ToArray()).Where(r => r.Length == 2).ToArray();
        bool Groups(int id) => entities[id].Name is var name && name != "SHAPE_ASPECT" && name.EndsWith("SHAPE_ASPECT", StringComparison.Ordinal);
        HashSet<int> Affected(HashSet<int> geometry)
        {
            var found = items.Where(p => p.Value.Overlaps(geometry)).Select(p => p.Key).ToHashSet();
            for (var grew = found.Count > 0; grew;)
            {
                grew = false;
                foreach (var link in links)
                {
                    // The relating aspect is the group, derived aspect or datum feature; some exporters write groups the other way round.
                    if (found.Contains(link[1]) && !Has(entities[link[1]], "DATUM")) grew |= found.Add(link[0]);
                    if (found.Contains(link[0]) && Groups(link[1])) grew |= found.Add(link[1]);
                }
            }
            return found;
        }
        var affected = Affected(editedGeometry);
        var orphaned = Affected(removedGeometry);
        IEnumerable<int> Faces(int aspect) => (items.TryGetValue(aspect, out var direct) ? direct : [])
            .Concat(links.Where(l => l[0] == aspect && !Has(entities[l[1]], "DATUM")).SelectMany(l => items.TryGetValue(l[1], out var part) ? part : [])).Distinct();
        foreach (var aspect in affected)
            if (Faces(aspect).FirstOrDefault(id => !faceOf.ContainsKey(id) && !editedGeometry.Contains(id) && !solidGeometry.Contains(id)) is var auxiliary && auxiliary != 0)
                throw new PmiTransferException($"{Describe(entities[aspect])} uses construction geometry #{auxiliary}, which the edit does not move.");

        var result = new List<Step242PmiConsequence>();
        void Add(Step242ParsedEntity entity, string consequence) => result.Add(new(entity.Id, KindOf(entity), NameOf(entity), consequence));
        foreach (var entity in selected.Order().Select(id => entities[id]).Where(IsSemanticRoot))
        {
            var ends = References(entity.Instance).Where(affected.Contains).ToArray();
            if (orphaned.Contains(entity.Id) || ends.Any(orphaned.Contains)) throw new PmiTransferException($"{Describe(entity)} applies to the feature being removed.");
            var native = entity.Name == "PROPERTY_DEFINITION" ? NameOf(entity) : "";
            var size = Has(entity, "DIMENSIONAL_SIZE") || Has(entity, "ANGULAR_SIZE") || native.StartsWith("diameter:", StringComparison.Ordinal) || native.StartsWith("dimension:", StringComparison.Ordinal);
            // A face that kept its surface can still be a different size: a countersink whose mouth plane moved, a hole made deeper.
            if (size) foreach (var aspect in References(entity.Instance).Append(entity.Id).Where(entities.ContainsKey).Distinct()) SameSize(entity, aspect);
            if (ends.Length == 0 && !affected.Contains(entity.Id)) continue;
            if (Has(entity, "DATUM_FEATURE")) Add(entity, "datum-moved");
            // Also covers size dimensions that are datum features.
            if (GeometricTolerance(entity) is not null || size || native.Length > 0 || entity.Name == "SHAPE_ASPECT") Add(entity, "governs-successor");
            else if (Has(entity, "DIMENSIONAL_LOCATION") || Has(entity, "ANGULAR_LOCATION") || entity.Name == "DIRECTED_DIMENSIONAL_LOCATION")
            {
                var both = References(entity.Instance).Where(id => items.ContainsKey(id) || links.Any(l => l[0] == id)).Distinct().ToArray();
                if (both.Length != 2) throw new PmiTransferException($"{Describe(entity)} does not name two measured features.");
                Unmoved(entity, Faces(both[0]).ToArray(), Faces(both[1]).ToArray());
                Add(entity, "location-unchanged");
            }
            // What only names a datum by its letter goes wherever the datum goes.
            else if (!Has(entity, "DATUM_FEATURE") && !Has(entity, "DATUM") && entity.Name is not ("DATUM_SYSTEM" or "DATUM_REFERENCE" or "DATUM_REFERENCE_COMPARTMENT" or "DATUM_REFERENCE_ELEMENT"))
                throw new PmiTransferException($"{Describe(entity)} applies to the edited feature and cannot be carried across.");
        }
        return result;

        void SameSize(Step242ParsedEntity entity, int aspect)
        {
            var measured = Faces(aspect).Where(id => faceOf.TryGetValue(id, out var face) && faces.ContainsKey(face)).Select(id => faceOf[id]).ToArray();
            if (measured.Length == 0) return;
            var depth = NameOf(entity).Contains("depth", StringComparison.OrdinalIgnoreCase) || NameOf(entity).Contains("length", StringComparison.OrdinalIgnoreCase)
                || selected.Any(id => entities[id].Name == "PROPERTY_DEFINITION" && NameOf(entities[id]).StartsWith("depth:", StringComparison.Ordinal) && References(entities[id].Instance).Contains(aspect));
            void Compare(IReadOnlyList<double> before, IReadOnlyList<double> after, string unit)
            {
                for (var i = 0; i < before.Count; i++)
                    if (i >= after.Count || !(System.Math.Abs(before[i] - after[i]) <= Same))
                        throw new PmiTransferException($"{Describe(entity)} states a size that the edit changes: it was {Number(before[i])} {unit} and would become {(i < after.Count ? Number(after[i]) + " " + unit : "undefined")}.");
            }
            foreach (var face in measured)
            {
                Compare(Form(source, face, depth), Form(successor, faces[face], depth), "mm");
                if (source.GetFaceSurface(face).Cone is { } cone)
                    Compare([cone.SemiAngleRadians * 360 / System.Math.PI], successor.GetFaceSurface(faces[face]).Cone is { } next ? [next.SemiAngleRadians * 360 / System.Math.PI] : [], "degrees");
            }
            for (var i = 0; i < measured.Length; i++)
                for (var j = 0; j < i; j++)
                    if (source.GetFaceSurface(measured[i]).Plane is not null && source.GetFaceSurface(measured[j]).Plane is not null
                        && Distance(source.GetFaceSurface(measured[i]), source.GetFaceSurface(measured[j])) is { } apart)
                        Compare([apart], Distance(successor.GetFaceSurface(faces[measured[i]]), successor.GetFaceSurface(faces[measured[j]])) is { } now ? [now] : [], "mm");
        }

        void Unmoved(Step242ParsedEntity entity, int[] first, int[] second)
        {
            foreach (var a in first)
                foreach (var b in second)
                {
                    if (!editedFaces.Contains(a) && !editedFaces.Contains(b)) continue;
                    if (Has(entity, "ANGULAR_LOCATION"))
                    {
                        if (!faceOf.TryGetValue(a, out var one) || !faceOf.TryGetValue(b, out var two)
                            || Angle(source.GetFaceSurface(one), source.GetFaceSurface(two)) is not { } was || Angle(successor.GetFaceSurface(faces[one]), successor.GetFaceSurface(faces[two])) is not { } turned)
                            throw new PmiTransferException($"{Describe(entity)} measures to the edited feature, and that angle cannot be checked.");
                        if (System.Math.Abs(was - turned) > Same)
                            throw new PmiTransferException($"{Describe(entity)} measures to the edited feature: it was {Number(was)} degrees and would become {Number(turned)} degrees.");
                        continue;
                    }
                    if (!faceOf.TryGetValue(a, out var faceA) || !faceOf.TryGetValue(b, out var faceB)
                        || Distance(source.GetFaceSurface(faceA), source.GetFaceSurface(faceB)) is not { } before
                        || Distance(successor.GetFaceSurface(faces[faceA]), successor.GetFaceSurface(faces[faceB])) is not { } after)
                        throw new PmiTransferException($"{Describe(entity)} measures to the edited feature, and that distance cannot be checked.");
                    if (System.Math.Abs(before - after) > Same)
                        throw new PmiTransferException($"{Describe(entity)} measures to the edited feature: it was {Number(before)} mm and would become {Number(after)} mm.");
                }
        }
    }

    /// <summary>The sizes a face has of its own: a radius, the smallest and largest rim of a cone and, when asked, its length along its axis.</summary>
    private static double[] Form(BrepBody body, FaceId id, bool depth)
    {
        var surface = body.GetFaceSurface(id);
        if (surface.Sphere is { } sphere) return [sphere.Radius * 2];
        if (surface.Torus is { } torus) return [torus.MinorRadius, torus.MajorRadius];
        if (AxisOf(surface) is not { } axis) return [];
        var rim = body.Topology.GetFace(id).LoopIds.SelectMany(loop => body.Topology.GetLoop(loop).CoedgeIds).Select(c => body.Topology.GetEdge(body.Topology.GetCoedge(c).EdgeId))
            .SelectMany(e => new[] { e.StartVertexId, e.EndVertexId }).Distinct().Select(v => body.TryGetVertexPoint(v, out var p) ? p : axis.Point).ToArray();
        var along = rim.Select(p => (p - axis.Point).Dot(axis.Direction)).DefaultIfEmpty(0).ToArray();
        var across = rim.Select(p => (p - axis.Point).Cross(axis.Direction).Length).DefaultIfEmpty(0).ToArray();
        return [.. surface.Cylinder is { } c ? [c.Radius * 2] : new[] { across.Min() * 2, across.Max() * 2 }, .. depth ? [along.Max() - along.Min()] : Array.Empty<double>()];
    }

    private static (Point3D Point, Vector3D Direction)? AxisOf(SurfaceGeometry s) =>
        s.Cylinder is { } c ? (c.Origin, c.Axis.ToVector()) : s.Cone is { } k ? (k.Apex, k.Axis.ToVector()) : s.Torus is { } t ? (t.Center, t.Axis.ToVector()) : null;

    private static double? Angle(SurfaceGeometry a, SurfaceGeometry b)
    {
        static Vector3D? Direction(SurfaceGeometry s) => s.Plane is { } p ? p.Normal.ToVector() : AxisOf(s)?.Direction;
        return Direction(a) is { } first && Direction(b) is { } second ? System.Math.Atan2(first.Cross(second).Length, System.Math.Abs(first.Dot(second))) * 180 / System.Math.PI : null;
    }

    /// <summary>Distance between axes and planes that a location dimension measures, or null when they are not parallel.
    /// An axis square to a plane has no distance that a move within the plane could change.</summary>
    private static double? Distance(SurfaceGeometry a, SurfaceGeometry b)
    {
        static (Point3D Point, Vector3D Direction)? Axis(SurfaceGeometry s) => AxisOf(s);
        static (Point3D Point, Vector3D Direction)? Plane(SurfaceGeometry s) => s.Plane is { } p ? (p.Origin, p.Normal.ToVector()) : null;
        if (Axis(a) is { } first && Axis(b) is { } second)
        {
            if (first.Direction.Cross(second.Direction).Length > 1e-9) return null;
            return (second.Point - first.Point).Cross(first.Direction).Length;
        }
        if (Plane(a) is { } low && Plane(b) is { } high)
            return low.Direction.Cross(high.Direction).Length > 1e-9 ? null : System.Math.Abs((high.Point - low.Point).Dot(low.Direction));
        if ((Axis(a) ?? Axis(b)) is not { } axis || (Plane(a) ?? Plane(b)) is not { } plane) return null;
        var cosine = System.Math.Abs(axis.Direction.Dot(plane.Direction));
        return cosine < 1e-9 ? System.Math.Abs((axis.Point - plane.Point).Dot(plane.Direction)) : cosine > 1 - 1e-12 ? 0 : null;
    }

    private static string KindOf(Step242ParsedEntity entity) => entity.Instance is Step242ComplexEntityInstance complex
        ? complex.Constructors.Select(c => c.Name).FirstOrDefault(n => n.EndsWith("_TOLERANCE", StringComparison.Ordinal) && n is not ("GEOMETRIC_TOLERANCE" or "MODIFIED_GEOMETRIC_TOLERANCE" or "UNEQUALLY_DISPOSED_GEOMETRIC_TOLERANCE"))
            ?? complex.Constructors.Select(c => c.Name).FirstOrDefault(n => n.StartsWith("DIMENSIONAL_", StringComparison.Ordinal) || n == "DATUM_FEATURE") ?? complex.Constructors[0].Name
        : entity.Name;
    private static string NameOf(Step242ParsedEntity entity) => ((GeometricTolerance(entity) ?? Step242SubsetDecoder.TryGetConstructor(entity.Instance, "SHAPE_ASPECT")
        ?? entity.Instance.PrimaryConstructor).Arguments.OfType<Step242StringValue>().FirstOrDefault()?.Value) ?? "";
    private static string Describe(Step242ParsedEntity entity) => $"Source {KindOf(entity).ToLowerInvariant().Replace('_', ' ')} #{entity.Id}{(NameOf(entity) is { Length: > 0 } name ? $" '{name}'" : "")}";
    private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
