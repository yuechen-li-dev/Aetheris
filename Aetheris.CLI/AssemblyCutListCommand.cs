using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.CLI;

/// <summary>Prints what to saw, what to bend and what to weld.</summary>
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
        if (list is null) { stdout.WriteLine("No part of this assembly is placed along a line or a path, and none is welded."); return 0; }
        stdout.WriteLine($"{list.Assembly}: {string.Join(", ", new[] { list.Pieces.Count > 0 || list.Bent.Count == 0 ? $"{list.Pieces.Sum(p => p.Quantity)} pieces in {list.Pieces.Count} shapes" : null, list.Bent.Count > 0 ? $"{list.Bent.Sum(p => p.Quantity)} bent in {list.Bent.Count} shapes" : null, list.Fittings.Count > 0 ? $"{list.Fittings.Sum(p => p.Quantity)} fittings in {list.Fittings.Count} shape{(list.Fittings.Count == 1 ? "" : "s")}" : null, list.Welds.Count > 0 || list.Bent.Count == 0 ? $"{list.Welds.Count} welds" : null }.OfType<string>())}" + (list.MassKg is { } mass ? FormattableString.Invariant($", {mass:0.###} kg") : ""));
        foreach (var p in list.Pieces)
            stdout.WriteLine(FormattableString.Invariant($"  {p.Quantity} x {p.Section}  stock {p.StockLengthMm:0.###} mm, finished {p.FinishedLengthMm:0.###} mm, {End(p.Start)} / {End(p.End)}")
                + (p.Material is null ? "" : $", {p.Material}") + ": " + string.Join(", ", p.Pieces.Select(x => x.Part)));
        foreach (var b in list.Bent)
        {
            stdout.WriteLine(FormattableString.Invariant($"  {b.Quantity} x {b.Section}  cut {b.CutLengthMm:0.###} mm") + (b.Material is null ? "" : $", {b.Material}") + ": " + string.Join(", ", b.Pieces.Select(x => x.Part)));
            foreach (var bend in b.Bends) stdout.WriteLine(FormattableString.Invariant($"      straight {bend.StraightMm:0.###} mm, turn {bend.RotateDegrees:0.###}°, bend {bend.AngleDegrees:0.###}° at {bend.RadiusMm:0.###} mm  ({bend.Name})"));
            stdout.WriteLine(FormattableString.Invariant($"      straight {b.LastStraightMm:0.###} mm"));
        }
        foreach (var f in list.Fittings)
            stdout.WriteLine(FormattableString.Invariant($"  {f.Quantity} x {f.Section}  {f.AngleDegrees:0.###}° at {f.RadiusMm:0.###} mm") + (f.Material is null ? "" : $", {f.Material}") + ": " + string.Join(", ", f.Parts));
        foreach (var i in list.Inline)
            stdout.WriteLine($"  {i.Quantity} x {i.Definition}: " + string.Join(", ", i.Parts.Zip(i.Stations, (part, station) => $"{part} at {station}")));
        // The joints of a pipe run are all alike, so they take one line. The file lists each.
        foreach (var run in list.Welds.Where(w => w.Kind == AssemblyWeldKind.Butt).GroupBy(w => (Run: w.Name[..Math.Max(0, w.Name.LastIndexOf('.'))], w.AroundMm)))
            stdout.WriteLine(FormattableString.Invariant($"  {run.Key.Run}: {run.Count()} butt welds, {run.Key.AroundMm:0.#} mm all round each"));
        foreach (var w in list.Welds.Where(w => w.Kind != AssemblyWeldKind.Butt))
            stdout.WriteLine($"  {w.Name}: {(w.Kind is null ? "weld not stated" : w.SizeMm is null ? w.Kind.ToString() : FormattableString.Invariant($"{w.Kind} {w.SizeMm:0.###} mm"))}, {w.A} to {w.B}"
                + (w.AroundMm is { } around ? FormattableString.Invariant($", {around:0.#} mm all round") : ""));
        return 0;

        static string End(AssemblyMemberEnd end) => end.RoundMm is { } round ? FormattableString.Invariant($"coped to {round:0.###} mm round") + (end.AngleDegrees == 0 ? "" : FormattableString.Invariant($" at {end.AngleDegrees:0.###}°")) : end.AngleDegrees == 0 ? "square" : FormattableString.Invariant($"{end.AngleDegrees:0.###}°");
    }
}
