using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>Where two contact surfaces lie over each other, for whoever integrates over it. Lengths are in mm.</summary>
/// <param name="RadiusMm">Null for a plane.</param>
/// <param name="Polygons">Convex, in the parameters of <paramref name="At"/>.</param>
/// <param name="At">The point halfway between the two surfaces, and the normal out of the first part.</param>
/// <param name="Stretch">Surface area over parameter area.</param>
public sealed record AssemblyContactPatch(double? RadiusMm, IReadOnlyList<IReadOnlyList<(double U, double V)>> Polygons,
    Func<double, double, (Point3D Point, Vector3D Normal)> At, double Stretch, Vector3D? Axis);

/// <summary>What an <c>Analysis</c> written inside an Assembly needs from the product: its text, its parts' surfaces and its contacts.</summary>
public static class AssemblyAnalyses
{
    /// <summary>The Analysis declarations directly inside an Assembly.</summary>
    public static IReadOnlyList<DeclarationSyntax> Of(DocumentSyntax document) => document.Statements.OfType<DeclarationSyntax>()
        .Where(d => d is { Type.Name.Text: "Assembly" or "Subassembly", Occurrence: false, Body: not null })
        .SelectMany(d => d.Body!.Statements.OfType<DeclarationSyntax>()).Where(d => d.Modifiers.Any(m => m.Name.Text is "Analysis" or "analysis")).ToArray();

    internal static string Without(string source, IReadOnlyList<DeclarationSyntax> analyses)
    {
        var text = source.ToCharArray();
        foreach (var analysis in analyses)
            for (var i = analysis.Span.Start; i < analysis.Span.Start + analysis.Span.Length; i++)
                if (text[i] is not ('\r' or '\n')) text[i] = ' ';
        return new(text);
    }

    /// <summary>The faces of a contact, laid out for integration.</summary>
    public static IReadOnlyList<AssemblyContactPatch> Patches(AssemblyM1CompilationResult compiled, AssemblyContactIr contact)
    {
        var geometry = new AssemblyContactGeometry(compiled.Ir!, compiled.Geometry!);
        AssemblyInstanceIr Part(string id) => compiled.Ir!.Instances.Single(i => i.StableId == id);
        var patches = new List<AssemblyContactPatch>();
        foreach (var pair in contact.Faces)
            if (geometry.Place(Part(contact.AOccurrenceId), pair.AFace) is { } a && geometry.Place(Part(contact.BOccurrenceId), pair.BFace) is { } b)
                AssemblyContactGeometry.Meet(a, b, double.PositiveInfinity, layout: patches.Add);
        return patches;
    }

    /// <summary>The part and faces behind a path to a published Region. The assembly's own name may be left out.</summary>
    public static (AssemblyInstanceIr Part, IReadOnlyList<int> Faces)? Region(AssemblyM1CompilationResult compiled, string path)
    {
        if (Value(compiled.Ir!, path) is not { } found) return null;
        return found.Value.TryBinding<ExactBrepRegionBinding>(out var region) && compiled.Geometry!.InstanceBodies.ContainsKey(found.Owner.StableId)
            ? (found.Owner, region!.Faces.Select(f => f.Value).ToArray()) : null;
    }

    /// <summary>Every part at or under a path.</summary>
    public static IReadOnlyList<AssemblyInstanceIr> Parts(AssemblyM1CompilationResult compiled, string path)
    {
        var ir = compiled.Ir!; var rooted = Rooted(ir, path);
        return ir.Instances.Where(i => i.Kind == AssemblyInstanceKind.Part && compiled.Geometry!.InstanceBodies.ContainsKey(i.StableId)
            && (i.Path.ToString() == rooted || i.Path.ToString().StartsWith(rooted + ".", StringComparison.Ordinal))).ToArray();
    }

    /// <summary>What a part is made of, as the assembly says.</summary>
    public static string? Material(AssemblyInstanceIr part) => part.Appearance?.StructuralIdentity ?? part.Appearance?.PhysicalIdentity ?? part.MaterialSelection?.Material;

    private static string Rooted(AssemblyIr ir, string path)
    {
        var root = ir.Instances.Single(i => i.ParentStableId is null).Path.ToString();
        return path == root || path.StartsWith(root + ".", StringComparison.Ordinal) ? path : root + "." + path;
    }

    private static (AssemblyInstanceIr Owner, SemanticValue Value)? Value(AssemblyIr ir, string path)
    {
        var world = AssemblyPath.Parse(Rooted(ir, path));
        if (!AssemblyM0Compiler.TryResolve(world, ir.Instances, out var reference)) return null;
        var owner = ir.Instances.Where(i => world.Segments.Take(i.Path.Segments.Count).SequenceEqual(i.Path.Segments)).MaxBy(i => i.Path.Segments.Count)!;
        var value = reference!.Value; var seen = new HashSet<string>(StringComparer.Ordinal);
        while (value.TryBinding<AssemblyExposedSemanticBinding>(out var alias) && seen.Add(value.StableIdentity)) (owner, value) = AssemblyWorldQuery.ExposedTarget(ir.Instances, owner, alias!);
        return (owner, value);
    }
}
