using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.CLI;

/// <summary>Prints what to saw and what to weld.</summary>
internal static class AssemblyCutListCommand
{
    internal const string Usage = "aetheris asm cutlist <assembly.firmament|assembly.firmasm> [--json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { (args.Length == 0 ? stderr : stdout).WriteLine(Usage); return args.Length == 0 ? 1 : 0; }
        if (args.Length > 2 || args.Length == 2 && args[1] != "--json" || !File.Exists(args[0])) { stderr.WriteLine(Usage); return 1; }
        var source = Path.GetFullPath(args[0]);
        var compiled = Path.GetExtension(source).Equals(".firmasm", StringComparison.OrdinalIgnoreCase)
            ? new FirmamentAssemblyDocumentCompiler().CompileFile(source).Compilation : new AssemblyM1Pipeline().CompileFile(source);
        if (!compiled.IsSuccess)
        {
            foreach (var d in compiled.Diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error)) stderr.WriteLine($"{d.Code}: {d.Message}");
            return 1;
        }
        var list = AssemblyCutList.Of(compiled.Ir!);
        if (args.Length == 2) { stdout.WriteLine((list ?? new(compiled.Ir!.Name, [], [], null)).ToJson()); return 0; }
        if (list is null) { stdout.WriteLine("No part of this assembly is placed along a line, and none is welded."); return 0; }
        stdout.WriteLine($"{list.Assembly}: {list.Pieces.Sum(p => p.Quantity)} pieces in {list.Pieces.Count} shapes, {list.Welds.Count} welds" + (list.MassKg is { } mass ? FormattableString.Invariant($", {mass:0.###} kg") : ""));
        foreach (var p in list.Pieces)
            stdout.WriteLine(FormattableString.Invariant($"  {p.Quantity} x {p.Section}  stock {p.StockLengthMm:0.###} mm, finished {p.FinishedLengthMm:0.###} mm, {End(p.Start)} / {End(p.End)}")
                + (p.Material is null ? "" : $", {p.Material}") + ": " + string.Join(", ", p.Pieces.Select(x => x.Part)));
        foreach (var w in list.Welds)
            stdout.WriteLine($"  {w.Name}: {(w.Kind is null ? "weld not stated" : FormattableString.Invariant($"{w.Kind} {w.SizeMm:0.###} mm"))}, {w.A} to {w.B}"
                + (w.AroundMm is { } around ? FormattableString.Invariant($", {around:0.#} mm all round") : ""));
        return 0;

        static string End(AssemblyMemberEnd end) => end.RoundMm is { } round ? FormattableString.Invariant($"coped to {round:0.###} mm round") + (end.AngleDegrees == 0 ? "" : FormattableString.Invariant($" at {end.AngleDegrees:0.###}°")) : end.AngleDegrees == 0 ? "square" : FormattableString.Invariant($"{end.AngleDegrees:0.###}°");
    }
}
