using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>What an author would write to name one face of a part.</summary>
internal sealed record PartFaceName(string Body, string Selector, bool IsFeature)
{
    /// <summary>A name for a Region of this face: <c>face(+Z)</c> is Top, <c>Side("profile:P.Outer.Right")</c> is Right.</summary>
    internal string Suggested => IsFeature ? Selector[(Selector.LastIndexOf('.') + 1)..] + "Faces" : Selector[(Body.Length + 1)..] switch
    {
        "face(+Z)" => "TopFace", "face(-Z)" => "BottomFace", "face(+X)" => "PlusXFace", "face(-X)" => "MinusXFace", "face(+Y)" => "PlusYFace", "face(-Y)" => "MinusYFace",
        var side => string.Concat(Regex.Replace(side, "^Side\\(\"profile:|\"\\)$", "").Split('.') is [.., var loop, var segment]
            ? loop == "Outer" ? Regex.Replace(segment, "_Curve$", "") : loop : "Side") + "Wall",
    };
}

/// <summary>
/// Writes the declarations for contacts that <see cref="AssemblyContactFinder"/> found undeclared: Regions for the parts to
/// publish, aliases for Subassemblies to pass on, and the contacts, each in the scope that holds both parts. Repeats in a
/// reused Subassembly or Pattern are written once, and numbered families as one counted set. The geometry fixes the surfaces,
/// gaps and counts. The kind is a proposal: geometry cannot tell a seat from a weld.
/// </summary>
public static class AssemblyContactDraft
{
    private sealed record Side(string Path, string Port);
    private sealed record Entry(Side A, Side B, AssemblyContactKind Kind, double GapMm);

    public static string Write(AssemblyM1CompilationResult compiled, AssemblyContactSurvey survey)
    {
        ArgumentNullException.ThrowIfNull(compiled); ArgumentNullException.ThrowIfNull(survey);
        var ir = compiled.Ir!; var geometry = compiled.Geometry!;
        var rigid = AssemblyContactAuthoring.RigidGroups(ir);
        var byId = ir.Instances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
        var definitions = (ir.AssemblyDefinitions ?? []).GroupBy(d => d.SpecializationIdentity, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var artifacts = geometry.Artifact.Definitions.ToDictionary(d => d.DefinitionIdentity, StringComparer.Ordinal);
        var regions = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        var aliases = new SortedDictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        var scopes = new SortedDictionary<string, List<Entry>>(StringComparer.Ordinal);
        var unnamed = new SortedSet<string>(StringComparer.Ordinal);
        var patterns = (ir.Patterns ?? []).Select(p => p.Name).ToArray();

        foreach (var found in survey.Undeclared)
        {
            var a = byId[found.AOccurrenceId]; var b = byId[found.BOccurrenceId];
            // The deepest definition that holds both parts owns their contact.
            var scope = ir.Instances.Where(i => (i.ParentStableId is null || i.IsEncapsulatedDefinition) && Holds(i, a) && Holds(i, b)).MaxBy(i => i.Path.Segments.Count)!;
            var portA = Publish(a, found.Faces.Select(f => f.AFace).Distinct().ToArray()); var portB = Publish(b, found.Faces.Select(f => f.BFace).Distinct().ToArray());
            if (portA is null || portB is null) continue;
            var rootName = scope.ParentStableId is null ? ir.Name : LocalRoot(scope);
            var where = scope.ParentStableId is null ? $"Assembly {ir.Name}" : $"Subassembly {Label(scope)}";
            var pathA = Reach(scope, a, portA); var pathB = Reach(scope, b, portB);
            if (scope.ParentStableId is null && patterns.FirstOrDefault(p => SameEntry(p, pathA, pathB)) is { } pattern)
            {
                // Inside a Pattern entry, siblings are named directly.
                where += $", in the entry of Pattern {pattern}";
                pathA = pathA[2..]; pathB = pathB[2..];
            }
            else { pathA = [rootName, .. pathA]; pathB = [rootName, .. pathB]; }
            // A round pair that only touches is a seat until its author gives it an interference, and tolerances to judge it by.
            var kind = found.Status == AssemblyContactStatus.Touching ? AssemblyContactKind.Seated : found.Surface == SurfaceGeometryKind.Plane ? AssemblyContactKind.Guide
                : found.Status == AssemblyContactStatus.Clearance ? Slides(a.StableId, b.StableId) ? AssemblyContactKind.Guide : AssemblyContactKind.Journal : AssemblyContactKind.Pressed;
            if (!scopes.TryGetValue(where, out var entries)) scopes[where] = entries = [];
            var entry = new Entry(new(string.Join('.', pathA[..^1]), pathA[^1]), new(string.Join('.', pathB[..^1]), pathB[^1]), kind, Math.Round(found.GapMm, 6));
            if (!entries.Contains(entry)) entries.Add(entry);
        }

        var text = new StringBuilder();
        if (regions.Count > 0) text.AppendLine("// 1. Name the surfaces, in each part.");
        foreach (var (part, declared) in regions)
        {
            text.AppendLine($"// Part {part}");
            foreach (var (name, body) in declared) text.AppendLine($"Region {name} {{ {body} }}");
            text.AppendLine($"expose {{ {string.Join(' ', declared.Keys.Select(n => $"Region {n};"))} }}").AppendLine();
        }
        if (aliases.Count > 0) text.AppendLine("// 2. Pass them on, in the expose block of each Subassembly.");
        foreach (var (definition, passed) in aliases)
        {
            text.AppendLine($"// Subassembly {definition}");
            foreach (var (name, target) in passed) text.AppendLine($"Region {name} = {target};");
            text.AppendLine();
        }
        if (scopes.Count > 0) text.AppendLine("// 3. Declare the contacts. Check each kind: a Seated pair may be Fused.");
        foreach (var (where, entries) in scopes)
        {
            text.AppendLine($"// {where}");
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var family in entries.GroupBy(e => (Family(e.A.Path), Family(e.B.Path), e.Kind, e.GapMm)))
            {
                var stem = Regex.Replace(Leaf(family.Key.Item1) + "On" + Leaf(family.Key.Item2), @"\W|_", ""); var name = stem;
                for (var i = 2; !names.Add(name); i++) name = stem + i;
                var a = family.Select(e => e.A.Path + "." + e.A.Port).Distinct().ToArray(); var b = family.Select(e => e.B.Path + "." + e.B.Port).Distinct().ToArray();
                // Only the author knows how much a press fit may interfere, so the measured amount is a starting point.
                var clearance = family.Key.Kind == AssemblyContactKind.Pressed ? $"; interference: 0mm..{Math.Max(.001, -2 * family.Key.GapMm).ToString("0.######", CultureInfo.InvariantCulture)}mm"
                    : family.Key.Kind is AssemblyContactKind.Journal or AssemblyContactKind.Guide ? $"; clearance: {family.Key.GapMm.ToString("0.######", CultureInfo.InvariantCulture)}mm" : "";
                text.AppendLine(family.Count() == 1 ? $"Interface<Contact> {name} {{ a: {a[0]}; b: {b[0]}; kind: {family.Key.Kind}{clearance} }}"
                    : $"Interface<Contact> {name} {{\n  a: {List(a)}\n  b: {List(b)}\n  kind: {family.Key.Kind}{clearance}; count: {family.Count()}\n}}");
            }
            text.AppendLine();
        }
        foreach (var missing in unnamed) text.AppendLine($"// Not written: {missing}");
        return text.ToString().TrimEnd() + Environment.NewLine;

        // The joint between the two parts' rigid groups, if they are neighbours, says which way a round pair moves.
        bool Slides(string x, string y) => (ir.Joints ?? []).Any(j => j.Family == MechanicalInterfaceFamily.Prismatic && j.DegreesOfFreedom > 0
            && (rigid[j.ChildOccurrenceId], rigid[j.ParentOccurrenceId]) is var (child, parent) && (child == rigid[x] && parent == rigid[y] || child == rigid[y] && parent == rigid[x]));
        static string List(string[] items) => items.Length == 1 ? items[0] : $"[{string.Join(", ", items)}]";
        static bool Holds(AssemblyInstanceIr scope, AssemblyInstanceIr part) => part.Path.Segments.Count > scope.Path.Segments.Count && part.Path.Segments.Take(scope.Path.Segments.Count).SequenceEqual(scope.Path.Segments);
        static bool SameEntry(string pattern, string[] a, string[] b) => a.Length > 2 && b.Length > 2 && a[0] == pattern && b[0] == pattern && a[1] == b[1];
        static string Family(string path) => Regex.Replace(path, @"\d+", "#");
        static string Leaf(string path) => path[(path.LastIndexOf('.') + 1)..].Replace("#", "");
        string LocalRoot(AssemblyInstanceIr scope) => definitions[scope.DefinitionIdentity].LocalInstances.Single(i => i.ParentStableId is null).Path.Segments[0];
        string Label(AssemblyInstanceIr scope) => LocalRoot(scope);

        // The port from the scope down to the part, adding an alias at every Subassembly on the way.
        string[] Reach(AssemblyInstanceIr scope, AssemblyInstanceIr part, string port)
        {
            var segments = part.Path.Segments.Skip(scope.Path.Segments.Count).Append(port).ToArray();
            for (var inner = ir.Instances.Where(i => i.IsEncapsulatedDefinition && i.StableId != scope.StableId && Holds(scope, i) && Holds(i, part)).MaxBy(i => i.Path.Segments.Count);
                 inner is not null;
                 inner = ir.Instances.Where(i => i.IsEncapsulatedDefinition && i.StableId != scope.StableId && Holds(scope, i) && Holds(i, inner)).MaxBy(i => i.Path.Segments.Count))
            {
                var depth = inner.Path.Segments.Count - scope.Path.Segments.Count;
                var target = string.Join('.', segments[depth..]);
                var existing = inner.SemanticRoot.ExposedMembers.Values.FirstOrDefault(v => v.Provenance.Any(p => p.Stage == "assembly-expose" && p.Evidence == target))?.ExposedName;
                var alias = existing ?? Regex.Replace(target, @"\W", "");
                if (existing is null) Add(aliases, Label(inner), alias, target);
                segments = [.. segments[..depth], alias];
            }
            return segments;
        }

        // A Region the part already exposes for exactly these faces, or a new one.
        string? Publish(AssemblyInstanceIr part, int[] faces)
        {
            var exposed = part.SemanticRoot.ExposedMembers.Values.Select(v => (v.ExposedName, Region: v.TryBinding<ExactBrepRegionBinding>(out var r) ? r : null))
                .Where(v => v.Region is not null && faces.All(f => v.Region.Faces.Any(x => x.Value == f))).OrderBy(v => v.Region!.Faces.Count).FirstOrDefault();
            if (exposed.ExposedName is { } known) return known;
            var definition = artifacts[part.DefinitionIdentity];
            var label = definition.SpecializationIdentity.StartsWith("module:", StringComparison.Ordinal) ? definition.SpecializationIdentity["module:".Length..] : part.DefinitionIdentity.Split('<')[0];
            var known2 = geometry.DefinitionFaceNames.GetValueOrDefault(part.DefinitionIdentity);
            var names = faces.Select(f => known2?.GetValueOrDefault(f)).ToArray();
            if (names.Any(n => n is null))
            { unnamed.Add($"{label} has a contact face that no Region can name (such as a revolved wall)."); return null; }
            var distinct = names.Select(n => n!).DistinctBy(n => n.Selector).ToArray();
            if (distinct.Length > 1 && distinct.Any(n => n.IsFeature))
            {
                foreach (var one in distinct) Add(regions, label, one.Suggested, Body(one));
                var both = string.Concat(distinct.Select(n => n.Suggested));
                Add(regions, label, both, $"faces: [{string.Join(", ", distinct.Select(n => n.Suggested))}]");
                return both;
            }
            var name = distinct.Length == 1 ? distinct[0].Suggested : string.Concat(distinct.Select(n => Regex.Replace(n.Suggested, "(Face|Wall)$", ""))) + "Faces";
            return Add(regions, label, name, distinct.Length == 1 ? Body(distinct[0]) : $"faces: [{string.Join(", ", distinct.Select(n => n.Selector))}]");
            static string Body(PartFaceName n) => n.IsFeature ? $"feature: {n.Selector}" : $"faces: [{n.Selector}]";
        }

        static string Add(SortedDictionary<string, SortedDictionary<string, string>> into, string owner, string name, string value)
        {
            if (!into.TryGetValue(owner, out var own)) into[owner] = own = new(StringComparer.Ordinal);
            var unique = name;
            for (var i = 2; own.TryGetValue(unique, out var other) && other != value; i++) unique = name + i;
            own[unique] = value;
            return unique;
        }
    }
}
