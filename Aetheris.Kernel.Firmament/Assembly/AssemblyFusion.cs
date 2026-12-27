using Aetheris.Kernel.Core.Math;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>How two fused parts meet. Null when only their surfaces touch.</summary>
/// <param name="DepthMm">A point lies at least this deep in both.</param>
/// <param name="Owner">The occurrence whose material fills the shared space.</param>
public sealed record AssemblyFusedEvidence(double? DepthMm, string? Owner);

/// <summary>
/// <c>Interface&lt;Contact&gt; Scarf { a: Neck; b: Headstock; kind: Fused }</c> between whole parts: one physical piece drawn as
/// several solids. They must meet, and may run into each other by any amount, because the shape of the piece is their union. The
/// solids stay as they are, and what they share belongs to one of them.
/// </summary>
internal sealed class AssemblyFusion
{
    private const string Prefix = "assembly-contact-";
    private sealed record Declared(AssemblyContactSource Source, string Name, IReadOnlyList<AssemblyInstanceIr> A, IReadOnlyList<AssemblyInstanceIr> B, string? Primary, AssemblyPath Scope)
    {
        internal string Local(AssemblyInstanceIr part) => string.Join('.', part.Path.Segments.Skip(Scope.Segments.Count));
    }

    private readonly AssemblyIr ir;
    private readonly List<Declared> declared = [];
    private readonly Dictionary<string, string> piece = new(StringComparer.Ordinal);

    internal AssemblyFusion(AssemblyIr ir)
    {
        this.ir = ir;
        var definitions = (ir.AssemblyDefinitions ?? []).Where(d => d.LocalContacts.Any(c => c.WholeParts)).ToDictionary(d => d.SpecializationIdentity, StringComparer.Ordinal);
        if (definitions.Count == 0 && !ir.ContactSources.Any(c => c.WholeParts)) return;
        var root = ir.Instances.Single(i => i.ParentStableId is null);
        Scope(root, ir.ContactSources, null);
        foreach (var instance in ir.Instances.Where(i => i.IsEncapsulatedDefinition && i.ParentStableId is not null))
            if (definitions.TryGetValue(instance.DefinitionIdentity, out var definition)) Scope(instance, definition.LocalContacts, instance.Path + ".");

        void Scope(AssemblyInstanceIr scope, IReadOnlyList<AssemblyContactSource> contacts, string? prefix)
        {
            foreach (var contact in contacts.Where(c => c.WholeParts))
            {
                var a = contact.A.Select(Part).ToArray(); var b = contact.B.Select(Part).ToArray();
                // A name that leads to no part has been reported where the contact was checked.
                if (a.Concat(b).Any(p => p is null)) continue;
                declared.Add(new(contact, prefix + contact.Name, a!, b!, contact.Primary is { } primary ? Part(primary)?.StableId : null, scope.Path));
                foreach (var part in a.Concat(b)) piece[Piece(part!.StableId)] = Piece(a[0]!.StableId);
            }

            AssemblyInstanceIr? Part(string path) => PartAt(ir.Instances, scope, path);
        }
    }

    internal bool Any => declared.Count > 0;

    private string Piece(string id) { while (piece.TryGetValue(id, out var next) && next != id) id = next; return id; }

    /// <summary>True for two parts of one physical piece, whether they are fused to each other or by way of others.</summary>
    internal bool Joins(string a, string b) => piece.ContainsKey(a) && piece.ContainsKey(b) && Piece(a) == Piece(b);

    /// <summary>The part that a path names: its own occurrence, or one that a Subassembly exposes. The path starts at the definition's root.</summary>
    internal static AssemblyInstanceIr? PartAt(IReadOnlyList<AssemblyInstanceIr> instances, AssemblyInstanceIr scope, string path)
    {
        var visible = instances.Select(i => i.IsEncapsulatedDefinition && scope.Path.Segments.Take(i.Path.Segments.Count).SequenceEqual(i.Path.Segments) ? i with { IsEncapsulatedDefinition = false } : i).ToArray();
        var world = new AssemblyPath([.. scope.Path.Segments, .. path.Split('.')[1..]]);
        if (!AssemblyM0Compiler.TryResolve(world, visible, out var reference)) return null;
        var owner = visible.Where(i => world.Segments.Take(i.Path.Segments.Count).SequenceEqual(i.Path.Segments)).MaxBy(i => i.Path.Segments.Count)!;
        var value = reference!.Value; var seen = new HashSet<string>(StringComparer.Ordinal);
        while (value.TryBinding<AssemblyExposedSemanticBinding>(out var alias) && seen.Add(value.StableIdentity))
            (owner, value) = AssemblyWorldQuery.ExposedTarget(instances, owner, alias!);
        return owner.Kind == AssemblyInstanceKind.Part && value.StableIdentity == owner.SemanticRoot.StableIdentity ? owner : null;
    }

    /// <summary>Checks that fused parts meet, decides who owns what they share, and records both.</summary>
    internal AssemblyIr Settle(IReadOnlyList<AssemblyOverlap> overlaps, AssemblySolidOverlap solids, AssemblyContactGeometry surfaces, IReadOnlyDictionary<string, Core.Brep.BrepBody> bodies, List<AssemblyDiagnostic> diagnostics)
    {
        if (!Any) return ir;
        void Error(string code, string message, SemanticSourceSpan? at) => diagnostics.Add(new(Prefix + code, message) { SourceSpan = at });
        var depth = new Dictionary<(string, string), double>();
        foreach (var o in overlaps) depth[(o.A.StableId, o.B.StableId)] = depth[(o.B.StableId, o.A.StableId)] = o.DepthMm;
        var paths = ir.Instances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
        var rigid = AssemblyContactAuthoring.RigidGroups(ir);
        var below = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal); // primary: those that give way to it
        var order = new List<string>(); var met = new List<(Declared From, AssemblyInstanceIr A, AssemblyInstanceIr B, IReadOnlyList<AssemblyContactFacePair> Faces)>();
        foreach (var d in declared)
        {
            foreach (var part in d.A.Concat(d.B)) if (!order.Contains(part.StableId)) order.Add(part.StableId);
            if (d.Primary is { } primary) foreach (var other in d.A.Concat(d.B).Where(p => p.StableId != primary)) (below.TryGetValue(primary, out var set) ? set : below[primary] = new(StringComparer.Ordinal)).Add(other.StableId);
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in d.A)
                foreach (var b in d.B)
                {
                    if (a.StableId == b.StableId) { Error("same-part", $"Contact '{d.Name}' fuses '{a.Path}' to itself.", d.Source.SourceSpan); return ir; }
                    if (!bodies.TryGetValue(a.StableId, out var bodyA) || !bodies.TryGetValue(b.StableId, out var bodyB)) continue;
                    var touching = surfaces.Measure(AssemblyContactKind.Seated, null, a, bodyA.Topology.Faces.Select(f => f.Id.Value).ToArray(), b, bodyB.Topology.Faces.Select(f => f.Id.Value).ToArray()).Pairs;
                    if (touching.Count == 0 && !depth.ContainsKey((a.StableId, b.StableId)) && solids.Gap(a, b) is > 0) continue;
                    if (rigid[a.StableId] != rigid[b.StableId])
                    { Error("moving", $"Contact '{d.Name}' is Fused, which makes one piece of its parts, but a joint lets '{a.Path}' and '{b.Path}' move against each other.", d.Source.SourceSpan); return ir; }
                    used.Add(a.StableId); used.Add(b.StableId); met.Add((d, a, b, touching));
                }
            foreach (var alone in d.A.Concat(d.B).Where(p => !used.Contains(p.StableId)))
            {
                var others = d.A.Contains(alone) ? d.B : d.A; var gap = others.Select(o => solids.Gap(alone, o)).Where(g => g is not null).DefaultIfEmpty(null).Min();
                Error("not-touching", $"Contact '{d.Name}' is Fused, and '{alone.Path}' does not meet {string.Join(" or ", others.Select(o => $"'{o.Path}'"))}"
                    + (gap is { } apart ? FormattableString.Invariant($": the nearest points found are {apart:0.###} mm apart.") : "."), d.Source.SourceSpan);
            }
        }
        // A part before another keeps what they share. Stated primaries come first, and otherwise the order in which they are declared.
        bool Over(string above, string under) { var seen = new HashSet<string>(StringComparer.Ordinal); var next = new Stack<string>([above]); while (next.TryPop(out var id)) foreach (var o in below.GetValueOrDefault(id) ?? []) { if (o == under) return true; if (seen.Add(o)) next.Push(o); } return false; }
        if (declared.FirstOrDefault(d => d.Primary is { } p && Over(p, p)) is { } round)
        { Error("primary-circular", $"Contact '{round.Name}': the primaries of this piece go round in a circle, so none of its parts comes first.", round.Source.SourceSpan); return ir; }
        var rank = new Dictionary<string, int>(StringComparer.Ordinal); var left = order.ToList();
        while (left.Count > 0) { var next = left.First(id => !left.Any(o => o != id && below.GetValueOrDefault(o)?.Contains(id) == true)); rank[next] = rank.Count; left.Remove(next); }
        foreach (var o in overlaps.Where(o => Joins(o.A.StableId, o.B.StableId)))
        {
            var (owner, other) = rank[o.A.StableId] < rank[o.B.StableId] ? (o.A, o.B) : (o.B, o.A);
            if (Material(owner) is { } one && Material(other) is { } two && one != two && !Over(owner.StableId, other.StableId))
            {
                var at = met.FirstOrDefault(m => (m.A.StableId, m.B.StableId) == (owner.StableId, other.StableId) || (m.A.StableId, m.B.StableId) == (other.StableId, owner.StableId)).From;
                Error("primary-required", $"'{owner.Path}' is {one} and '{other.Path}' is {two}, and they share space. "
                    + (at is null ? "They are fused by way of other parts. Fuse them to each other too, and say" : $"Contact '{at.Name}' must say") + $" which material fills it, as primary: {at?.Local(owner) ?? owner.Path.Segments[^1]}.", at?.Source.SourceSpan ?? declared[0].Source.SourceSpan);
            }
        }
        var contacts = met.Select(m =>
        {
            double? deep = depth.TryGetValue((m.A.StableId, m.B.StableId), out var mm) ? mm : null;
            var name = m.From.A.Count * m.From.B.Count == 1 ? m.From.Name : $"{m.From.Name}[{m.From.Local(m.A)}, {m.From.Local(m.B)}]";
            return new AssemblyContactIr("contact:" + name, name, m.From.Source.Name, AssemblyContactKind.Fused, m.A.StableId, m.A.Path.ToString(), m.B.StableId, m.B.Path.ToString(),
                deep is null ? AssemblyContactStatus.Touching : AssemblyContactStatus.Interference, deep is null ? 0d : null, m.Faces.Sum(f => f.AreaMm2), m.Faces, m.From.Source.SourceSpan)
            { Fused = new(deep, deep is null ? null : paths[rank[m.A.StableId] < rank[m.B.StableId] ? m.A.StableId : m.B.StableId].Path.ToString()) };
        }).ToArray();
        return ir with { Contacts = [.. ir.Contacts, .. contacts] };
    }

    internal static string? Material(AssemblyInstanceIr part) => part.Appearance?.PhysicalIdentity ?? part.MaterialSelection?.Material;
}
