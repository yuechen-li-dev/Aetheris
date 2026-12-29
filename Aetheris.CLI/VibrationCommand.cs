using System.Globalization;
using System.Text.Json;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.CLI;

/// <summary><c>aetheris fea</c> for an <c>Analysis Vibration</c>: the tones of a part, whether they are the ones asked for, and how it sounds.</summary>
internal static class VibrationCommand
{
    private const string Usage = "Usage: aetheris fea <vibration.firmament> [--strike x,y,z] [--solve value,... --source-out <file>] [--budget unknowns] [--out-dir <dir>] [--json]";
    private const int Rate = 48_000;

    private sealed record Rung(string Name, LinearElasticAnalysisIr Analysis, VibrationResult Result, Strike Strike, ToneSolution? Solution, IReadOnlyList<string> Warnings)
    {
        public VibrationSettings Settings => Analysis.Vibration!;
        public float[] Sound() => StruckSound.Render(Result.Tones, Strike, Settings.LossFactor, Rate);
    }

    internal static bool Takes(string path) => File.Exists(path) && File.ReadAllText(path) is var source && source.Contains(FirmamentAnalysisSyntax.Vibration, StringComparison.Ordinal)
        && FirmamentSyntaxTraversal.Declarations(FirmamentSyntaxParser.Parse(source).Document).Any(d => FirmamentAnalysisSyntax.Is(d) && d.Type.Name.Text == FirmamentAnalysisSyntax.Vibration)
        && FirmamentAnalysisCompiler.IsAnalysisSource(source);

    internal static int Run(string[] args, TextWriter stdout, TextWriter stderr, JsonSerializerOptions options)
    {
        var json = args.Contains("--json");
        int Fail(params (string Code, string Message)[] problems)
        {
            if (json) stdout.WriteLine(JsonSerializer.Serialize(new { command = "fea", success = false, diagnostics = problems.Distinct().Select(p => new { code = p.Code, severity = "Error", message = p.Message }) }, options));
            else foreach (var (code, message) in problems.Distinct()) stderr.WriteLine($"{code}: {message}");
            return 1;
        }
        var input = Path.GetFullPath(args[0]); string? folder = null, output = null; string[] solve = []; Point3D? tap = null; var budget = 60_000;
        for (var i = 1; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : "";
            switch (args[i])
            {
                case "--json": break;
                case "--out-dir" when value.Length > 0: folder = Path.GetFullPath(value); i++; break;
                case "--source-out" when value.Length > 0: output = Path.GetFullPath(value); i++; break;
                case "--solve" when value.Length > 0: solve = value.Split(',', StringSplitOptions.TrimEntries); i++; break;
                case "--budget" when int.TryParse(value, out budget) && budget >= 1000: i++; break;
                case "--strike" when value.Split(',').Select(v => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : (double?)null).ToArray() is [{ } x, { } y, { } z]: tap = new(x, y, z); i++; break;
                default: return Fail(("vibration-options", $"'{args[i]}' does not belong to a Vibration, or its value is missing. {Usage}"));
            }
        }
        if ((solve.Length > 0) != (output is not null)) return Fail(("vibration-options", "Use --solve and --source-out together: the values found are written into a copy of the source."));
        if (output is not null && string.Equals(output, input, StringComparison.OrdinalIgnoreCase)) return Fail(("vibration-options", "--source-out must not be the file being read."));

        var source = File.ReadAllText(input); var family = PartFamily.Read(source);
        if (solve.Length > 0 && family.Count == 0) return Fail(("vibration-solve", "--solve finds values of a Template. Name the part as Model Name = Family<…>."));
        var rungs = new List<Rung>();
        var solver = new ToneSolver(solve, input, budget);
        var solvedSource = source;
        foreach (var member in family.Count > 0 ? family : [new("", "", source, [])])
        {
            ToneSolution? solution = null; LinearElasticAnalysisIr analysis; VibrationResult result; var said = new List<AnalysisDiagnostic>();
            if (solve.Length > 0)
            {
                solution = solver.Solve(solvedSource, member);
                if (solution.Result is null) return Fail(("vibration-solve", $"{member.Name}: {solution.Problem}"));
                (analysis, result, solvedSource) = (solution.Analysis!, solution.Result, solution.Source);
            }
            else
            {
                var compiled = FirmamentAnalysisCompiler.Compile(member.Source, input, Path.GetDirectoryName(input));
                if (compiled.Analysis is null || !compiled.IsSuccess) return Fail([.. compiled.Diagnostics.Where(d => d.Severity == AnalysisDiagnosticSeverity.Error).Select(d => (d.Code, d.Message))]);
                analysis = compiled.Analysis; said.AddRange(compiled.Diagnostics);
                result = VibrationStudy.Run(analysis, budget: budget);
                if (!result.Solved) return Fail([.. result.Diagnostics.Select(d => (d.Code, d.Message))]);
            }
            var strike = analysis.Vibration!.Strike is { } stated ? result.StrikeAt(stated.AtMillimetres, stated.Along) : result.NaturalStrike();
            if (tap is { } p)
            {
                var b = analysis.Body.ContinuumRegion.Bounds;
                if (new[] { (p.X, b.Min.X, b.Max.X), (p.Y, b.Min.Y, b.Max.Y), (p.Z, b.Min.Z, b.Max.Z) }.Any(a => a.Item1 < 1000 * a.Item2 - .1 || a.Item1 > 1000 * a.Item3 + .1))
                    return Fail(("vibration-strike", FormattableString.Invariant($"The strike misses the part, which lies between ({1000 * b.Min.X:0.##}, {1000 * b.Min.Y:0.##}, {1000 * b.Min.Z:0.##}) and ({1000 * b.Max.X:0.##}, {1000 * b.Max.Y:0.##}, {1000 * b.Max.Z:0.##}) mm.")));
                strike = result.StrikeAt(p, strike.Direction);
            }
            rungs.Add(new(member.Name.Length > 0 ? member.Name : analysis.Id, analysis, result, strike, solution,
                [.. said.Concat(result.Diagnostics).Where(d => d.Severity == AnalysisDiagnosticSeverity.Warning).Select(d => d.Message).Distinct()]));
        }
        if (output is not null) { Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.WriteAllText(output, solvedSource); }
        var files = folder is null ? [] : Save(folder, rungs, family.Count > 1 ? family[0].Template : null);
        var success = rungs.All(r => r.Result.IsSuccess);
        if (json) stdout.WriteLine(JsonSerializer.Serialize(new { command = "fea", kind = "Vibration", success, parts = rungs.Select(Report), sounds = files, sourceOut = output }, options));
        else
        {
            foreach (var rung in rungs) { Print(rung, stdout, brief: rungs.Count > 1); }
            foreach (var file in files) stdout.WriteLine("Sound: " + file);
            if (output is not null) stdout.WriteLine("Source: " + output);
        }
        return success ? 0 : 1;
    }

    /// <summary>One sound file, or for a family an instrument: every part's sound in one file and the bank that says which is which, as Aurelian Musica reads it.</summary>
    private static string[] Save(string folder, IReadOnlyList<Rung> rungs, string? family)
    {
        Directory.CreateDirectory(folder);
        if (family is null)
        {
            var one = Path.Combine(folder, rungs[0].Name + ".wav");
            File.WriteAllBytes(one, StruckSound.Wave(rungs[0].Sound(), Rate));
            return [one];
        }
        var all = new List<float>(); var regions = new List<object>(); var taken = new HashSet<int>();
        // Every sound is scaled to the same peak. A bank has one part for a note, and the first named has it.
        foreach (var rung in rungs)
        {
            var sound = rung.Sound(); var note = MusicalNote.Nearest(rung.Result.Tones[0].Hertz).Midi;
            if (taken.Add(note)) regions.Add(new { rung.Name, Root = note, Low = note, High = note, Start = all.Count, Frames = sound.Length });
            all.AddRange(sound);
        }
        var wave = Path.Combine(folder, family + ".wav"); var bank = Path.Combine(folder, family + ".json");
        File.WriteAllBytes(wave, StruckSound.Wave([.. all], Rate));
        // The names and their case are Musica's own.
        File.WriteAllText(bank, JsonSerializer.Serialize(new { Name = family, Patches = new[] { new { Name = family, File = family + ".wav", MidiProgram = 13, Regions = regions, AttackMs = 0, ReleaseMs = 400 } } }, new JsonSerializerOptions { WriteIndented = true }));
        return [wave, bank];
    }

    private static object Report(Rung rung) => new
    {
        name = rung.Name, body = rung.Analysis.Body.Id, material = rung.Analysis.Materials[0].Id, massKilograms = rung.Result.MassKilograms,
        support = rung.Analysis.Constraints.Count == 0 ? "free" : "held", unknowns = rung.Result.Unknowns, tones = Rows(rung),
        strike = new { at = new[] { rung.Strike.PositionMillimetres.X, rung.Strike.PositionMillimetres.Y, rung.Strike.PositionMillimetres.Z }, direction = new[] { rung.Strike.Direction.X, rung.Strike.Direction.Y, rung.Strike.Direction.Z } },
        lossFactor = rung.Settings.LossFactor, lossFactorAssumed = rung.Settings.LossFactorAssumed,
        requirements = rung.Result.Checks.Select(c => new { name = c.Name, text = c.Text, measured = c.Measured, deviation = c.Deviation, verdict = c.Verdict.ToString() }),
        solved = rung.Solution?.Values, solves = rung.Solution?.Solves, problem = rung.Solution?.Problem, warnings = rung.Warnings
    };

    private sealed record Row(int Tone, double Hertz, string Note, double Ratio, double ErrorCents, double Loudness, double Seconds);
    private static Row[] Rows(Rung rung)
    {
        var loud = rung.Result.Tones.Zip(rung.Strike.Loudness, (t, l) => double.Abs(l) * StruckSound.Mallet(t.Hertz)).ToArray(); var most = Math.Max(1e-300, loud.Max());
        return [.. rung.Result.Tones.Select((t, i) => new Row(t.Number, t.Hertz, MusicalNote.Describe(t.Hertz), t.Hertz / rung.Result.Tones[0].Hertz, t.ErrorCents, loud[i] / most, Math.Log(1000) / (double.Pi * rung.Settings.LossFactor * t.Hertz)))];
    }

    private static void Print(Rung rung, TextWriter stdout, bool brief)
    {
        string F(FormattableString s) => FormattableString.Invariant(s);
        if (rung.Solution is { } solution) stdout.WriteLine(F($"{rung.Name}: {string.Join(", ", solution.Values.Select(v => F($"{v.Key} {v.Value}")))} after {solution.Solves} solves"));
        if (brief)
            stdout.WriteLine(F($"{rung.Name,-10} {rung.Result.MassKilograms * 1000,7:0.0} g  ") + string.Join("  ", Rows(rung).Take(3).Select(r => F($"{r.Hertz:0.0} Hz {r.Note}"))));
        else
        {
            stdout.WriteLine(F($"{rung.Name}: {rung.Analysis.Body.Id}, {rung.Analysis.Materials[0].Id}, {rung.Result.MassKilograms * 1000:0.#} g, {(rung.Analysis.Constraints.Count == 0 ? "floating free" : "held")}"));
            stdout.WriteLine("tone         Hz  nearest note          to first  error     loudness  dies in");
            foreach (var r in Rows(rung)) stdout.WriteLine(F($"{r.Tone,4}  {r.Hertz,9:0.0}  {r.Note,-20}  {r.Ratio,8:0.000}  {r.ErrorCents,4:0.0} cents  {r.Loudness,7:0%}  {r.Seconds,5:0.0} s"));
            stdout.WriteLine(F($"Struck at ({rung.Strike.PositionMillimetres.X:0.#}, {rung.Strike.PositionMillimetres.Y:0.#}, {rung.Strike.PositionMillimetres.Z:0.#}) mm."));
            if (rung.Settings.LossFactorAssumed) stdout.WriteLine(F($"How long it rings assumes a loss factor of {rung.Settings.LossFactor}. State lossFactor for your material and mounting."));
        }
        foreach (var c in rung.Result.Checks.Where(c => !brief || c.Verdict != ToneVerdict.Met))
            stdout.WriteLine(F($"{c.Verdict switch { ToneVerdict.Met => "met       ", ToneVerdict.NotMet => "NOT MET   ", _ => "UNRESOLVED" }} {c.Name}: {c.Text}, is {c.Measured:0.###}{(c.Text.Contains("cents") ? F($" ({c.Deviation:+0.0;-0.0;0.0} cents)") : "")}"));
        foreach (var w in rung.Warnings) stdout.WriteLine("Warning: " + w);
    }
}
