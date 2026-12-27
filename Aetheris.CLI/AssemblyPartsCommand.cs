using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.CLI;

/// <summary>Prints every part, how many there are, and what they weigh.</summary>
internal static class AssemblyPartsCommand
{
    internal const string Usage = "aetheris asm parts <assembly.firmament|assembly.firmasm> [--json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { (args.Length == 0 ? stderr : stdout).WriteLine(Usage); return args.Length == 0 ? 1 : 0; }
        if (args.Length > 2 || args.Length == 2 && args[1] != "--json" || !File.Exists(args[0])) { stderr.WriteLine(Usage); return 1; }
        var source = Path.GetFullPath(args[0]);
        var compiled = Path.GetExtension(source).Equals(".firmasm", StringComparison.OrdinalIgnoreCase)
            ? new FirmamentAssemblyDocumentCompiler().CompileFile(source).Compilation : new AssemblyM1Pipeline().CompileFile(source);
        if (!compiled.IsSuccess || compiled.Geometry is null)
        {
            foreach (var d in compiled.Diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error)) stderr.WriteLine($"{d.Code}: {d.Message}");
            return 1;
        }
        var list = AssemblyPartsList.Of(compiled.Ir!, compiled.Geometry);
        if (args.Length == 2) { stdout.WriteLine(list.ToJson()); return 0; }
        stdout.WriteLine($"{list.Assembly}: {list.Parts.Sum(p => p.Quantity)} parts of {list.Parts.Count} kinds");
        foreach (var p in list.Parts)
            stdout.WriteLine($"  {p.Quantity} x {p.Definition}  " + (p.VolumeMm3 is { } volume ? FormattableString.Invariant($"{(p.Exact ? "" : "about ")}{volume:0.#} mm3") : "volume unknown")
                + (p.Material is null ? ", no material" : $", {p.Material}") + (p.MassKg is { } mass ? FormattableString.Invariant($", {mass:0.####} kg each") : p.Material is null ? "" : ", no density"));
        stdout.WriteLine(list.MassKg is { } all ? FormattableString.Invariant($"Mass: {all:0.####} kg") + (list.CentreMm is [var x, var y, var z] ? FormattableString.Invariant($", centre at [{x:0.###}, {y:0.###}, {z:0.###}] mm") : "")
            : list.Parts.All(p => p.MassKg is null) ? "Mass: not known, because no part has a Material with a density."
            : FormattableString.Invariant($"Mass: {list.Parts.Sum(p => p.Quantity * (p.MassKg ?? 0)):0.####} kg without the {list.Parts.Where(p => p.MassKg is null).Sum(p => p.Quantity)} parts that have no density"));
        if (list.Sharing.Count > 0) stdout.WriteLine($"Parts that are fused share space, and it is counted for both: {string.Join(", ", list.Sharing)}.");
        return 0;
    }
}
