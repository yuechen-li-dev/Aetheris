using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// The semantic annotations of one part definition, taken from the STEP text its body was read from. They stay on that
/// part's product and are not assembly requirements. Two parts may each have a datum A.
/// </summary>
internal static class DefinitionPmi
{
    // Most parts have no annotations. This only avoids parsing their text again; the transfer decides.
    private static readonly string[] Signs =
        ["TOLERANCE", "DIMENSIONAL_", "DATUM", "ANGULAR_", "ANNOTATION_", "'note:", "'diameter:", "'dimension:", "firmament-geometric-target:"];

    /// <summary>Null when the part has no annotations. Fails when it has some that cannot be carried whole.</summary>
    internal static KernelResult<Step242PmiTransfer?> Read(string stepText, BrepBody body)
    {
        if (!Signs.Any(sign => stepText.Contains(sign, StringComparison.Ordinal))) return KernelResult<Step242PmiTransfer?>.Success(null);
        var transfer = Step242PmiTransfer.Read(stepText, body);
        return !transfer.IsSuccess ? KernelResult<Step242PmiTransfer?>.Failure(transfer.Diagnostics)
            : KernelResult<Step242PmiTransfer?>.Success(transfer.Value.SemanticRecordCount == 0 ? null : transfer.Value);
    }

    /// <summary>
    /// Gives every part its own annotations. The assembly has the last word: a note of the root assembly with the name of
    /// an annotation on the part it targets replaces that annotation, for that occurrence and no other.
    /// <paramref name="sources"/> holds the parts' STEP text by stable id, since two products may share a name.
    /// </summary>
    internal static KernelResult<Step242AssemblyExportModel> Apply(Step242AssemblyExportModel model, IReadOnlyDictionary<string, string> sources, AssemblyIr ir)
    {
        static KernelDiagnostic Say(KernelDiagnosticSeverity severity, string message) => new(KernelDiagnosticCode.ValidationFailed, severity, message, "Exporter.AssemblyIR");
        var instances = ir.Instances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
        var notes = (ir.Annotations?.Notes ?? []).ToLookup(n => n.Target, StringComparer.Ordinal);
        var occurrences = model.Occurrences.ToArray();
        var definitions = new List<Step242AssemblyDefinition>(model.Definitions.Count);
        var warnings = new List<KernelDiagnostic>();
        foreach (var definition in model.Definitions)
        {
            if (definition.Body is not { } body || !sources.TryGetValue(definition.StableId, out var source)) { definitions.Add(definition); continue; }
            var read = Read(source, body);
            if (!read.IsSuccess)
                return KernelResult<Step242AssemblyExportModel>.Failure(read.Diagnostics.Select(d => d with
                    { Message = $"The annotations of part '{definition.Name}' cannot be carried into the assembly: {d.Message}" }).ToArray());
            var uses = occurrences.Where(o => o.DefinitionStableId == definition.StableId).ToArray();
            if (read.Value is not { } pmi || !uses.Any(o => notes[instances[o.StableId].Path.ToString()].Any())) { definitions.Add(definition with { Pmi = read.Value }); continue; }

            var own = Step242SemanticPmiInspector.Inspect(source).Items;
            var groups = uses.GroupBy(o => string.Join("\0", Replaced(o).Order(StringComparer.Ordinal)), StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToArray();
            foreach (var group in groups)
            {
                var target = definition;
                var kept = pmi;
                if (group.Key.Length > 0)
                {
                    var names = group.Key.Split('\0');
                    var records = own.Where(i => names.Contains(Name(i))).ToArray();
                    var path = instances[group.First().StableId].Path;
                    if (records.FirstOrDefault(i => i.Kind == "Datum") is { } datum)
                        return KernelResult<Step242AssemblyExportModel>.Failure([Say(KernelDiagnosticSeverity.Error,
                            $"assembly-pmi-override-unsupported: The assembly's Note '{Name(datum)}' on '{path}' has the name of the part's datum {Name(datum)}. A note cannot replace a datum. Rename the note.")]);
                    var without = pmi.Without(records.Select(i => i.EntityId).ToArray());
                    if (!without.IsSuccess)
                        return KernelResult<Step242AssemblyExportModel>.Failure([Say(KernelDiagnosticSeverity.Error,
                            $"assembly-pmi-override-unsupported: The assembly's Note '{string.Join("', '", names)}' on '{path}' cannot replace the part's own annotation of that name: {without.Diagnostics[0].Message} Rename the note, or change the part.")]);
                    kept = without.Value;
                    warnings.AddRange(records.Select(i => Say(KernelDiagnosticSeverity.Warning,
                        $"assembly-pmi-overrides-part: The assembly's Note '{Name(i)}' replaces the part's {i.Kind} '{Name(i)}' on {string.Join(", ", group.Select(o => $"'{instances[o.StableId].Path}'"))}.")));
                    if (groups.Length > 1)
                    {
                        // The other occurrences keep the annotation, so this one needs a product of its own.
                        if (group.FirstOrDefault(o => instances[instances[o.StableId].ParentStableId!].IsEncapsulatedDefinition) is not null)
                            return KernelResult<Step242AssemblyExportModel>.Failure([Say(KernelDiagnosticSeverity.Error,
                                $"assembly-pmi-override-unsupported: '{path}' belongs to a reusable Subassembly whose other uses keep the part's annotation. Replace it on all of them, or not at all.")]);
                        target = definition with { StableId = definition.StableId + ":" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(group.Key)))[..8] };
                        for (var i = 0; i < occurrences.Length; i++)
                            if (group.Contains(occurrences[i])) occurrences[i] = occurrences[i] with { DefinitionStableId = target.StableId };
                    }
                }
                definitions.Add(target with { Pmi = kept.SemanticRecordCount == 0 ? null : kept });
            }

            IEnumerable<string> Replaced(Step242AssemblyOccurrence o) => notes[instances[o.StableId].Path.ToString()].Select(n => n.Name).Where(n => own.Any(i => Name(i) == n));
        }
        return KernelResult<Step242AssemblyExportModel>.Success(model with { Definitions = definitions, Occurrences = occurrences }, warnings);

        static string Name(Step242SemanticPmiInspectionItem item) => item.AuthoredName ?? item.Name;
    }
}
