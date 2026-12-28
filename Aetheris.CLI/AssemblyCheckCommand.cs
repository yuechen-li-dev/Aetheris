using System.Globalization;
using System.Text.Json;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.CLI;

/// <summary>Compiles an Assembly and reports what touches what, declared or not. Undeclared contacts are findings, not failures.</summary>
internal static class AssemblyCheckCommand
{
    internal const string Usage = "aetheris asm check <assembly.firmament|assembly.firmasm> --contacts [--clearance <mm>] [--emit | --json]";

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help") { (args.Length == 0 ? stderr : stdout).WriteLine(Usage); return args.Length == 0 ? 1 : 0; }
        try
        {
            var contacts = false; var emit = false; var json = false; var clearance = AssemblyContactFinder.DefaultClearanceMm;
            for (var i = 1; i < args.Length; i++)
            {
                if (args[i] == "--contacts") contacts = true;
                else if (args[i] == "--emit") emit = true;
                else if (args[i] == "--json") json = true;
                else if (args[i] == "--clearance" && i + 1 < args.Length && double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out clearance)
                    && double.IsFinite(clearance) && clearance >= 0) { }
                else throw new ArgumentException("Unknown or invalid check option: " + args[i]);
            }
            if (!contacts) throw new ArgumentException("asm check needs --contacts.");
            if (emit && json) throw new ArgumentException("--emit writes Firmament source; it does not combine with --json.");
            var source = Path.GetFullPath(args[0]);
            var compiled = emit ? new AssemblyM1Pipeline().CompileForDraft(source)
                : File.Exists(source) && File.ReadAllText(source).Contains("Use SheetMetal.ProductFamilies", StringComparison.Ordinal) ? SheetMetal.EnclosureProductFamilies.CompileAssemblyFile(source)
                : Path.GetExtension(source).Equals(".firmasm", StringComparison.OrdinalIgnoreCase)
                ? new FirmamentAssemblyDocumentCompiler().CompileFile(source).Compilation : new AssemblyM1Pipeline().CompileFile(source);
            var survey = compiled.IsSuccess ? AssemblyContactFinder.Find(compiled, clearance) : null;
            if (json)
                stdout.WriteLine(JsonSerializer.Serialize(new
                {
                    success = compiled.IsSuccess, source, clearanceMm = clearance, contacts = compiled.Ir?.Contacts, clearances = compiled.Ir?.Clearances, openCascadeAssertions = compiled.Ir?.OpenCascadeAssertions,
                    undeclared = survey?.Undeclared, notAnalysed = survey?.NotAnalysed, notAnalysedPartPairs = survey?.NotAnalysedPartPairs, diagnostics = compiled.Diagnostics,
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } }));
            else
            {
                foreach (var d in compiled.Diagnostics)
                    (d.Severity == AssemblyDiagnosticSeverity.Error ? stderr : stdout).WriteLine($"{d.SourceSpan?.Source ?? source}{(d.SourceSpan is { } at ? $"@{at.Start}+{at.Length}" : "")}: {d.Severity.ToString().ToLowerInvariant()} {d.Code}: {d.Message}");
                if (survey is not null && emit) stdout.Write(survey.Undeclared.Count == 0 ? "// Every contact found is declared.\n" : AssemblyContactDraft.Write(compiled, survey));
                else if (survey is not null)
                {
                    Report(compiled.Ir!.Contacts, survey, clearance, stdout);
                    foreach (var c in compiled.Ir.Clearances)
                        stdout.WriteLine($"Clearance {c.Name}: " + (c.LeastMm is { } least ? $"{Number(least)} mm from {c.Of} to {c.Nearest}" : $"nothing else is round {c.Of}") + $", {Number(c.RequiredMm)} mm required");
                    if (compiled.Ir.OverlapsNotChecked is { Count: > 0 } skipped)
                        stdout.WriteLine($"Overlap not checked, because a face has no mesh: {string.Join(", ", skipped)}");
                }
            }
            return compiled.IsSuccess ? 0 : 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        { stderr.WriteLine("assembly-check-command-invalid: " + e.Message); return 1; }
    }

    private static void Report(IReadOnlyList<AssemblyContactIr> declared, AssemblyContactSurvey survey, double clearance, TextWriter output)
    {
        output.WriteLine($"Declared contacts: {declared.Count}");
        foreach (var c in declared)
            output.WriteLine($"  {c.Name}: {c.Kind}, " + (c.Status == AssemblyContactStatus.Open ? $"open at this configuration: the faces {c.Note}"
                : c.Fused is { Owner: { } owner } ? $"one piece; '{c.APort}' and '{c.BPort}' share space, which belongs to '{owner}'" : $"{Gap(c.GapMm!.Value)}, {Area(c.AreaMm2)}{Fit(c.Fit)}"));
        var undeclared = survey.Undeclared;
        output.WriteLine($"Undeclared pairs that touch or are within {Number(clearance)} mm: {undeclared.Count}");
        foreach (var c in undeclared)
            output.WriteLine($"  {c.APath} | {c.BPath}: {(c.Surface == Kernel.Core.Geometry.SurfaceGeometryKind.Plane ? "flat" : "round")}, {Gap(c.GapMm)}, {Area(c.AreaMm2)}");
        if (survey.NotAnalysed.Count > 0)
            output.WriteLine($"Not analysed: {survey.NotAnalysed.Values.Sum()} nearby face pairs in {survey.NotAnalysedPartPairs} part pairs ({string.Join(", ", survey.NotAnalysed.Select(p => $"{p.Key}: {p.Value}"))}). Only planes and cylinders are measured.");
    }

    private static string Fit(AssemblyFitEvidence? fit) => fit is null ? "" : "; on diameter "
        + (fit.Limits.Rule == AssemblyFitRule.Thread ? $"{Number(fit.NominalMm)} mm for a {Number(fit.Limits.PitchMm!.Value)} mm pitch" : $"{Number(fit.MinimumMm)} to {Number(fit.MaximumMm)} mm")
        + $", allowed {fit.Limits.MinimumMm.ToString("0.####", CultureInfo.InvariantCulture)} to {fit.Limits.MaximumMm.ToString("0.####", CultureInfo.InvariantCulture)}; {fit.EngagementMm.ToString("0.##", CultureInfo.InvariantCulture)} mm engaged";
    private static string Gap(double gap) => AssemblyContactStatusOf(gap) switch
    {
        AssemblyContactStatus.Clearance => $"{Number(gap)} mm apart", AssemblyContactStatus.Interference => $"overlapping by {Number(-gap)} mm", _ => "touching",
    };
    private static AssemblyContactStatus AssemblyContactStatusOf(double gap) => gap > 1e-6 ? AssemblyContactStatus.Clearance : gap < -1e-6 ? AssemblyContactStatus.Interference : AssemblyContactStatus.Touching;
    private static string Area(double area) => $"{area.ToString("0.#", CultureInfo.InvariantCulture)} mm2";
    private static string Number(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
