using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record FirmasmComponentPackageItem(string DefinitionStableId, string RelativePath, string Sha256);
public sealed record FirmasmImportPackageResult(string FirmasmPath, string ManifestPath, Step242ProductStructure ProductStructure, IReadOnlyList<FirmasmComponentPackageItem> Components, string FirmasmSha256);
public sealed record FirmasmImportWorkspace(string Root, IReadOnlyDictionary<string, string> Documents, IReadOnlyList<FirmasmComponentPackageItem> Components);

public static class Step242FirmasmPackageImporter
{
    public static KernelResult<FirmasmImportPackageResult> Import(string sourceStepPath, string outputDirectory)
    {
        var structure = Step242AssemblyImporter.Import(File.ReadAllText(sourceStepPath));
        if (!structure.IsSuccess) return KernelResult<FirmasmImportPackageResult>.Failure(structure.Diagnostics);
        var prepared = Prepare(structure.Value, Path.GetFileName(sourceStepPath));
        if (!prepared.IsSuccess) return KernelResult<FirmasmImportPackageResult>.Failure(prepared.Diagnostics);
        var output = Path.GetFullPath(outputDirectory); var componentsDirectory = Path.Combine(output, "components");
        Directory.CreateDirectory(componentsDirectory);
        foreach (var (path, text) in prepared.Value.Documents)
        {
            File.WriteAllText(Path.Combine(output, path.Replace('/', Path.DirectorySeparatorChar)), text, new UTF8Encoding(false));
        }
        var componentItems = prepared.Value.Components;
        var firmasmPath = Path.Combine(output, prepared.Value.Root);
        var manifestPath = Path.Combine(output, "component-package.json");
        var manifest = new
        {
            schema = "aetheris/firmasm-component-package/m2",
            sourceStep = Path.GetFileName(sourceStepPath),
            firmasm = Path.GetFileName(firmasmPath),
            normalization = structure.Diagnostics.Any(diagnostic => diagnostic.Source == "Importer.Assembly.MultiplicityNormalization") ? "flat-assembly-from-ambiguous-multiplicity" : "explicit-ap242-occurrence-hierarchy",
            definitionCount = componentItems.Count,
            occurrenceCount = structure.Value.Occurrences.Count,
            components = componentItems
        };
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        return KernelResult<FirmasmImportPackageResult>.Success(new(firmasmPath, manifestPath, structure.Value, componentItems, Sha(prepared.Value.Documents[prepared.Value.Root])), structure.Diagnostics);
    }

    public static KernelResult<FirmasmImportWorkspace> Prepare(Step242ProductStructure structure, string sourceName, int maximumBytes = int.MaxValue)
    {
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        var components = new List<FirmasmComponentPackageItem>();
        var componentByDefinition = new Dictionary<string, string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var (definition, index) in structure.Definitions.Where(item => item.Geometry is not null)
            .OrderBy(item => item.StableId, StringComparer.Ordinal).Select((item, index) => (item, index)))
        {
            var relative = $"components/{index + 1:D4}-{Identifier(definition.Name).ToLowerInvariant()}.step";
            var export = Step242Exporter.ExportBody(definition.Geometry!, options: new Step242ExportOptions { ProductId = definition.StableId, ProductName = definition.Name });
            if (!export.IsSuccess) return KernelResult<FirmasmImportWorkspace>.Failure(export.Diagnostics);
            bytes += Encoding.UTF8.GetByteCount(export.Value);
            if (bytes > maximumBytes) return TooLarge();
            documents[relative] = export.Value;
            components.Add(new(definition.StableId, relative, Sha(export.Value)));
            componentByDefinition[definition.StableId] = relative;
        }
        var provenance = Path.GetFileName(sourceName).Replace('\r', ' ').Replace('\n', ' ');
        var root = Identifier(Path.GetFileNameWithoutExtension(provenance)) + ".firmasm";
        var source = GenerateSource(structure, componentByDefinition, provenance);
        if (bytes + Encoding.UTF8.GetByteCount(source) > maximumBytes) return TooLarge();
        documents[root] = source;
        return KernelResult<FirmasmImportWorkspace>.Success(new(root, documents, components));

        static KernelResult<FirmasmImportWorkspace> TooLarge() => KernelResult<FirmasmImportWorkspace>.Failure([
            new(KernelDiagnosticCode.ValidationFailed, KernelDiagnosticSeverity.Error,
                "The imported solids exceed the workspace size limit. Export a smaller group of components and try again.", "Importer.Assembly.WorkspaceSize")]);
    }

    public static string GenerateSource(Step242ProductStructure structure, IReadOnlyDictionary<string, string> componentByDefinition, string provenance, bool componentReferences = false)
    {
        var definitions = structure.Definitions.ToDictionary(item => item.StableId, StringComparer.Ordinal);
        var occurrences = structure.Occurrences.ToDictionary(item => item.StableId, StringComparer.Ordinal);
        var children = structure.Occurrences.GroupBy(item => item.ParentStableId).ToDictionary(group => group.Key ?? string.Empty, group => group.OrderBy(item => item.StableId, StringComparer.Ordinal).ToArray(), StringComparer.Ordinal);
        var rootName = Identifier(definitions.GetValueOrDefault(structure.RootDefinitionStableId)?.Name ?? "ImportedAssembly");
        var builder = new StringBuilder();
        builder.AppendLine($"// Imported from {provenance}; occurrence transforms are interchange evidence, not semantic Mates.");
        builder.AppendLine("// Multiplicity without trustworthy foreign hierarchy is intentionally normalized to a flat Assembly.");
        builder.AppendLine($"Assembly {rootName} {{");
        builder.AppendLine($"  <Assembly {rootName}>");
        foreach (var occurrence in children.GetValueOrDefault(string.Empty, [])) Emit(occurrence, 4);
        builder.AppendLine("  </Assembly>");
        builder.AppendLine($"  Anchor: {rootName};");
        builder.AppendLine("}");
        return builder.ToString();

        void Emit(Step242ImportedProductOccurrence occurrence, int indent)
        {
            var padding = new string(' ', indent); var id = Identifier(occurrence.StableId);
            var definition = definitions[occurrence.DefinitionStableId];
            var nested = definition.Geometry is null;
            if (nested)
            {
                builder.AppendLine($"{padding}<Assembly {id}>");
                builder.AppendLine($"{padding}  // STEP occurrence #{occurrence.StepEntityId}; Placement authority: ImportedOccurrence.");
                builder.AppendLine($"{padding}  Placement ImportedOccurrence = [{string.Join(", ", occurrence.LocalTransform.Select(Number))}];");
                foreach (var child in children.GetValueOrDefault(occurrence.StableId, [])) Emit(child, indent + 2);
                builder.AppendLine($"{padding}</Assembly>");
                return;
            }
            var component = componentByDefinition[occurrence.DefinitionStableId];
            builder.AppendLine(componentReferences ? $"{padding}<Part {id} = {component}>" : $"{padding}<Part {id} = ExternalStep<\"{component}\">>");
            builder.AppendLine($"{padding}  // STEP occurrence #{occurrence.StepEntityId}; Placement authority: ImportedOccurrence.");
            builder.AppendLine($"{padding}  Placement ImportedOccurrence = [{string.Join(", ", occurrence.LocalTransform.Select(Number))}];");
            builder.AppendLine($"{padding}</Part>");
        }
    }

    private static string Identifier(string value)
    {
        var result = Regex.Replace(value, "[^A-Za-z0-9_]", "_");
        if (result.Length == 0) result = "Imported";
        return char.IsLetter(result[0]) || result[0] == '_' ? result : "_" + result;
    }
    private static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    private static string Sha(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}

public static class AssemblyIrAp242Exporter
{
    public static KernelResult<string> Export(AssemblyM1CompilationResult compilation)
    {
        var prepared = PrepareExport(compilation);
        return prepared.IsSuccess ? prepared.Value() : KernelResult<string>.Failure(prepared.Diagnostics);
    }

    /// <summary>
    /// Every structural check of <see cref="Export"/> (solved roots and child transforms,
    /// definition-owned usages), returning the AP242 writer to run when STEP is requested.
    /// The writer produces exactly the text <see cref="Export"/> would.
    /// </summary>
    public static KernelResult<Func<KernelResult<string>>> PrepareExport(AssemblyM1CompilationResult compilation)
    {
        static KernelResult<Func<KernelResult<string>>> Failure(string message) =>
            KernelResult<Func<KernelResult<string>>>.Failure(AssemblyIrAp242Exporter.Failure(message).Diagnostics);
        if (!compilation.IsSuccess || compilation.Ir is null || compilation.Geometry is null)
            return Failure("AssemblyIR must be successfully materialized before AP242 product-structure export.");
        var ir = compilation.Ir;
        var artifactByIdentity = compilation.Geometry.Artifact.Definitions.ToDictionary(item => item.DefinitionIdentity, StringComparer.Ordinal);
        var definitions = compilation.Geometry.DefinitionBodies.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair =>
            {
                var artifact = artifactByIdentity[pair.Key];
                return new Step242AssemblyDefinition(artifact.StableId, pair.Key, pair.Value)
                {
                    IsAuthoredPart = artifact.Provenance.Any(item => item.Stage == "Firmament-definition")
                };
            })
            .Concat((ir.AssemblyDefinitions ?? []).Select(definition => new Step242AssemblyDefinition(definition.StableId, definition.DefinitionIdentity, null)))
            .OrderBy(definition => definition.StableId, StringComparer.Ordinal).ToArray();
        var byId = ir.Instances.ToDictionary(item => item.StableId, StringComparer.Ordinal);
        var assemblyDefinitionByIdentity = (ir.AssemblyDefinitions ?? []).ToDictionary(item => item.DefinitionIdentity, item => item.StableId, StringComparer.Ordinal);
        // A reusable product owns its child usages. Recovering these from each
        // posed world occurrence introduces roundoff-dependent duplicate STEP
        // usages. Read the already-solved local definition once instead.
        var definitionChildTransforms = new Dictionary<(string Definition, string Child), IReadOnlyList<double>>();
        foreach (var definition in ir.AssemblyDefinitions ?? [])
        {
            var root = definition.LocalInstances.Single(item => item.ParentStableId is null);
            if (root.ResolvedTransform is null) return Failure($"Assembly definition '{definition.DefinitionIdentity}' has no solved local root.");
            var rootInverse = Transform3D.FromRowMajor(root.ResolvedTransform.Matrix).Inverse();
            foreach (var child in definition.LocalInstances.Where(item => item.ParentStableId == root.StableId))
            {
                if (child.ResolvedTransform is null) return Failure($"Assembly definition '{definition.DefinitionIdentity}' has an unsolved child '{child.Path}'.");
                definitionChildTransforms.Add((definition.DefinitionIdentity, child.Path.Segments.Last()),
                    (Transform3D.FromRowMajor(child.ResolvedTransform.Matrix) * rootInverse).ToRowMajor());
            }
        }
        foreach (var instance in ir.Instances.Where(item => item.ParentStableId is not null))
            if (byId[instance.ParentStableId!].IsEncapsulatedDefinition &&
                !definitionChildTransforms.ContainsKey((byId[instance.ParentStableId!].DefinitionIdentity, instance.Path.Segments.Last())))
                return Failure($"Occurrence '{instance.Path}' has no definition-owned local child transform.");
        var occurrences = ir.Instances.OrderBy(item => item.Path.Segments.Count).ThenBy(item => item.StableId, StringComparer.Ordinal).Select(instance =>
        {
            var world = instance.ResolvedTransform ?? AssemblyTransform.Identity;
            IReadOnlyList<double> local = world.Matrix;
            if (instance.ParentStableId is not null && byId[instance.ParentStableId].IsEncapsulatedDefinition)
                local = definitionChildTransforms[(byId[instance.ParentStableId].DefinitionIdentity, instance.Path.Segments.Last())];
            else if (instance.ParentStableId is not null && byId[instance.ParentStableId].ResolvedTransform is { } parentWorld)
            {
                var parent = Transform3D.FromRowMajor(parentWorld.Matrix);
                local = (Transform3D.FromRowMajor(world.Matrix) * parent.Inverse()).ToRowMajor();
            }
            return new Step242AssemblyOccurrence(instance.StableId, instance.Path.Segments.Last(), instance.ParentStableId,
                instance.Kind == AssemblyInstanceKind.Part ? artifactByIdentity[instance.DefinitionIdentity].StableId
                    : instance.IsEncapsulatedDefinition ? assemblyDefinitionByIdentity[instance.DefinitionIdentity] : null, local);
        }).ToArray();
        var notes = (ir.Annotations?.Notes ?? []).Select(note => new Step242AssemblyNote(
            ir.Instances.Single(i => i.Path.ToString() == note.Target).StableId,
            new(note.Name, note.Target, note.Text))).ToList();
        if (ir.Annotations?.Release is { } release)
            foreach (var field in release.Fields.OrderBy(p => p.Key, StringComparer.Ordinal))
                notes.Add(new(ir.RootInstanceStableId, new($"{release.Name}.{field.Key}", ir.Name, field.Value)));
        var request = new Step242AssemblyExportModel(ir.Name, ir.RootInstanceStableId, definitions, occurrences,
            AssemblyPmiAuthoring.Header(ir.Annotations?.Release, ir.Name), notes);
        var annotated = compilation.Geometry.DefinitionPmiSources;
        return KernelResult<Func<KernelResult<string>>>.Success(() =>
        {
            var withPmi = new List<Step242AssemblyDefinition>(definitions.Length);
            foreach (var definition in definitions)
            {
                if (definition.Body is not { } body || !annotated.TryGetValue(definition.Name, out var source)) { withPmi.Add(definition); continue; }
                var pmi = DefinitionPmi.Read(source, body);
                if (!pmi.IsSuccess)
                    return KernelResult<string>.Failure(pmi.Diagnostics.Select(d => d with
                        { Message = $"The annotations of part '{definition.Name}' cannot be carried into the assembly: {d.Message}" }).ToArray());
                withPmi.Add(definition with { Pmi = pmi.Value });
            }
            return Step242AssemblyExporter.Export(request with { Definitions = withPmi });
        });
    }

    private static KernelResult<string> Failure(string message) => KernelResult<string>.Failure([
        new(Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticCode.ValidationFailed, Aetheris.Kernel.Core.Diagnostics.KernelDiagnosticSeverity.Error, message, "Exporter.AssemblyIR")]);
}
