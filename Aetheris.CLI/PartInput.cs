using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament;

namespace Aetheris.CLI;

/// <summary>A part named on the command line, as STEP or as Firmament source: its solid and the requirements it states.</summary>
internal sealed record PartInput(string Name, string StepText, BrepBody Body, IReadOnlyList<Step242SemanticPmiInspectionItem> Requirements, string? RequirementsProblem)
{
    public static PartInput? Load(string path, TextWriter stderr)
    {
        if (!File.Exists(path)) { stderr.WriteLine($"Part file not found: {path}"); return null; }
        var step = File.ReadAllText(path); var name = Path.GetFileNameWithoutExtension(path);
        if (Path.GetExtension(path).Equals(".firmament", StringComparison.OrdinalIgnoreCase))
        {
            var built = FirmamentBuildAndExport.CompileSource(step, Path.GetDirectoryName(Path.GetFullPath(path)));
            if (!built.IsSuccess) { foreach (var d in built.Diagnostics) stderr.WriteLine($"{d.Source}: {d.Message}"); return null; }
            step = built.Value.StepText; name = built.Value.DocumentName ?? name;
        }
        var body = Step242Importer.ImportBody(step);
        if (!body.IsSuccess) { foreach (var d in body.Diagnostics) stderr.WriteLine($"{d.Source}: {d.Message}"); return null; }
        var pmi = Step242SemanticPmiInspector.Inspect(step);
        return new(name, step, body.Value, pmi.Success ? pmi.Items : [], pmi.Success ? null : string.Join("; ", pmi.Diagnostics));
    }
}
