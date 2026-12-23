using Aetheris.Kernel.Firmament.Modules;

namespace Aetheris.Partdown;

/// <summary>
/// Builds the members of a project's part families. Firmament decides which members exist and with which values, and
/// checks them afterwards. This only runs ShapeKit for the ones it asks for.
/// </summary>
public static class PartdownFamilies
{
    /// <summary>True when the project's declarations then hold.</summary>
    public static bool Build(string project, PartdownBuilder build, TextWriter output, TextWriter error)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(project))!;
        var failed = false;
        var built = new HashSet<string>(StringComparer.Ordinal);
        // Parts inside a Template are asked for once the parts outside it exist.
        while (!failed && DeclaredPartFamilies.Inspect(project).Requested.Where(v => built.Add(v.StepFile)).ToArray() is { Length: > 0 } requested)
        foreach (var variant in requested)
        {
            var family = Path.Combine(folder, variant.Source);
            var source = new[] { family + ".part", family + ".part.txt" }.FirstOrDefault(File.Exists);
            if (source is null) { error.WriteLine($"{variant.Name}: there is no {variant.Source}.part."); failed = true; continue; }
            try
            {
                var part = new PartdownSource(File.ReadAllText(source)).With(variant.Parameters);
                var result = PartdownExport.Run(part, build, variant.Faces, Path.GetFileName(source));
                var step = Path.Combine(folder, variant.StepFile);
                Directory.CreateDirectory(Path.GetDirectoryName(step)!);
                File.WriteAllText(step, result.Step);
                File.WriteAllText(Path.ChangeExtension(step, null) + ".faces.json", result.FaceNames);
                output.WriteLine($"{variant.Name}: {variant.StepFile}");
            }
            catch (PartdownException problem) { error.WriteLine($"{variant.Name}: {problem.Message}"); failed = true; }
        }
        var (left, diagnostics) = DeclaredPartFamilies.Inspect(project);
        // A member that could not be built has already said why.
        foreach (var diagnostic in diagnostics.Where(d => !(failed && left.Count > 0 && d.Code == "firmament-declare-variant-missing")))
        { error.WriteLine($"{diagnostic.Code}: {diagnostic.Message}"); failed = true; }
        if (!failed) output.WriteLine(built.Count == 0 ? "Every member is up to date." : $"{built.Count} built. Every declaration holds.");
        return !failed;
    }
}
