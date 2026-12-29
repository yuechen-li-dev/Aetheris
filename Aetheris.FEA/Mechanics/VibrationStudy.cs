using Aetheris.Continuum.Lattice;
using Aetheris.FEA.Analysis;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Mechanics;

/// <summary>A natural tone and how far it moved, in cents, when the grid was last refined.</summary>
public sealed record Tone(int Number, double Hertz, double ErrorCents);

/// <summary>What a tap at a point excites: for each tone, how fast it moves that point along the tap, relative to the others.</summary>
public sealed record Strike(Point3D PositionMillimetres, Vector3D Direction, IReadOnlyList<double> Loudness);

public sealed class VibrationResult
{
    private readonly LinearElasticSolver.VibrationSolve? solve;
    internal VibrationResult(LinearElasticSolver.VibrationSolve? solve, IReadOnlyList<Tone> tones, IReadOnlyList<ToneCheck> checks, LatticeSpec? grid, IReadOnlyList<AnalysisDiagnostic> diagnostics)
    { this.solve = solve; Tones = tones; Checks = checks; Grid = grid; Diagnostics = diagnostics; }

    public IReadOnlyList<Tone> Tones { get; }
    public IReadOnlyList<ToneCheck> Checks { get; }
    public LatticeSpec? Grid { get; }
    public IReadOnlyList<AnalysisDiagnostic> Diagnostics { get; }
    public bool Solved => solve is not null;
    /// <summary>Solved, and every requirement met.</summary>
    public bool IsSuccess => Solved && Checks.All(c => c.Verdict == ToneVerdict.Met);
    public double MassKilograms => solve?.MassKilograms ?? 0;
    public int Unknowns => solve?.Unknowns ?? 0;

    /// <summary>How each mode moves a point, scaled to unit modal mass. Millimetres in, the analysis frame of the body.</summary>
    public Vector3D[] ShapeAt(Point3D millimetres) => solve!.At(new(millimetres.X / 1000, millimetres.Y / 1000, millimetres.Z / 1000));

    /// <summary>A tap at a point, along a direction.</summary>
    public Strike StrikeAt(Point3D millimetres, Vector3D direction)
    {
        var along = direction / direction.Length;
        return new(millimetres, along, [.. ShapeAt(millimetres).Select(v => v.Dot(along))]);
    }

    /// <summary>Where a player would tap: the place nearest the middle where the first tone moves at least half as much as anywhere, along that motion.</summary>
    public Strike NaturalStrike()
    {
        var points = solve!.NodesInside.Select(p => (At: p, Move: solve.At(p)[0])).ToArray();
        var most = points.Max(p => p.Move.Length); var bounds = Grid!.Bounds;
        var middle = new Point3D((bounds.Min.X + bounds.Max.X) / 2, (bounds.Min.Y + bounds.Max.Y) / 2, bounds.Max.Z);
        var (at, move) = points.Where(p => p.Move.Length >= most / 2).MinBy(p => (p.At - middle).LengthSquared);
        return StrikeAt(new(at.X * 1000, at.Y * 1000, at.Z * 1000), move);
    }
}

/// <summary>
/// Finds natural tones on a grid, then on finer ones until the tones hold still. The error of a tone is how far it moved
/// at the last refinement. Finer grids gain accuracy quickly, so that is usually well above the true error.
/// </summary>
public static class VibrationStudy
{
    /// <summary>About what a trained ear can tell apart.</summary>
    public const double SettledCents = 3;
    private const double Growth = 2.5, Loose = 10;

    /// <summary>The lowest tones that count, on one grid. A few modes may be skipped for them, so it asks for more until there are enough.</summary>
    internal static LinearElasticSolver.VibrationSolve? Sample(LinearElasticAnalysisIr analysis, LatticeSpec grid, List<AnalysisDiagnostic> diagnostics)
    {
        var settings = analysis.Vibration!; var count = Asked(settings);
        if (settings.Strike is not { } strike) return LinearElasticSolver.Vibrate(analysis, grid, count, diagnostics);
        for (var many = 2 * count + 2; ; many *= 2)
        {
            if (LinearElasticSolver.Vibrate(analysis, grid, many, diagnostics) is not { } solve) return null;
            var moves = solve.At(new(strike.AtMillimetres.X / 1000, strike.AtMillimetres.Y / 1000, strike.AtMillimetres.Z / 1000)); var reach = solve.Reach();
            var heard = Enumerable.Range(0, many).Where(i => double.Abs(moves[i].Dot(strike.Along)) >= VibrationSettings.Heard * reach[i]).Take(count).ToArray();
            if (heard.Length == count) return solve.Only(heard);
            if (many > 4 * VibrationSettings.MaximumModes)
            {
                diagnostics.Add(new("vibration-strike-silent", AnalysisDiagnosticSeverity.Error, $"The strike moves only {heard.Length} of the first {many} modes, and {count} tones are asked for. Strike where the part can move.", analysis.Provenance));
                return null;
            }
        }
    }

    private static int Asked(VibrationSettings settings) => settings.Requirements.SelectMany(r => new[] { r.Tone, r.Over ?? 1 }).Append(settings.Modes).Max();

    /// <summary>The value a requirement is about: a frequency in Hz, or a ratio.</summary>
    internal static double Measured(ToneRequirement r, IReadOnlyList<double> hertz) => hertz[r.Tone - 1] / (r.Over is { } o ? hertz[o - 1] : 1);

    public static VibrationResult Run(LinearElasticAnalysisIr analysis, int startingCells = 160, int budget = 60_000)
    {
        var diagnostics = new List<AnalysisDiagnostic>();
        var settings = analysis.Vibration ?? throw new ArgumentException("The analysis is not a Vibration.", nameof(analysis));
        // The tolerances decide how still the tones have to hold. The error of a ratio is that of both.
        var wanted = settings.Requirements.Where(r => r.Tolerance > 0).Select(r => (r.ToleranceInCents ? r.Tolerance : MusicalNote.Cents(1 + r.Tolerance / r.Target, 1)) / 4).Append(SettledCents).Min();
        // Tones that something is required of are held to it. The rest only have to be recognizable.
        var bound = settings.Requirements.SelectMany(r => r.Over is { } o ? new[] { r.Tone, o } : [r.Tone]).ToHashSet();
        double[] moved = [];
        bool Enough() => moved.Select((cents, i) => cents <= (bound.Count == 0 ? SettledCents : bound.Contains(i + 1) ? wanted : Loose)).All(still => still);
        LinearElasticSolver.VibrationSolve? last = null; LatticeSpec? grid = null;
        for (double cells = startingCells; ; cells *= Growth)
        {
            var next = AdaptiveRefinement.StartingLattice(analysis.Body.ContinuumRegion, (int)cells);
            if (next == grid) continue;
            // Twenty nodes a cell, shared: about four of its own, three unknowns each, and more where the surface cuts.
            if (moved.Length > 0 && last!.Unknowns * Growth > 1.25 * budget) break;
            var found = new List<AnalysisDiagnostic>();
            if (Sample(analysis, next, found) is not { } solve)
            {
                if (moved.Length > 0) break;
                return new(null, [], [], next, found);
            }
            diagnostics.Clear(); diagnostics.AddRange(found);
            if (last is not null) moved = [.. solve.Hertz.Zip(last.Hertz, (a, b) => double.Abs(MusicalNote.Cents(a, b)))];
            last = solve; grid = next;
            if (moved.Length > 0 && Enough()) break;
        }
        var tones = last!.Hertz.Select((hertz, i) => new Tone(i + 1, hertz, moved[i])).ToArray();
        if (moved.Max() > Loose)
            diagnostics.Add(new("vibration-unsettled", AnalysisDiagnosticSeverity.Warning, FormattableString.Invariant($"A tone still moved by {moved.Max():0.#} cents on the finest grid allowed. Raise --budget."), analysis.Provenance));
        return new(last, tones, [.. settings.Requirements.Select(r => Check(r, tones))], grid, diagnostics);
    }

    private static ToneCheck Check(ToneRequirement r, Tone[] tones)
    {
        var tone = tones[r.Tone - 1]; var over = r.Over is { } o ? tones[o - 1] : null;
        var measured = Measured(r, [.. tones.Select(t => t.Hertz)]);
        var cents = tone.ErrorCents + (over?.ErrorCents ?? 0);
        double deviation = r.ToleranceInCents ? MusicalNote.Cents(measured, r.Target) : measured - r.Target;
        var error = r.ToleranceInCents ? cents : measured * (double.Exp2(cents / 1200) - 1);
        // How far inside its limit the tone is. Closer to the limit than the error, either answer could be right.
        var room = r.Comparison switch { ToneComparison.Within => r.Tolerance - double.Abs(deviation), ToneComparison.AtLeast => deviation, _ => -deviation };
        return new(r.Name, r.Text, measured, deviation, room >= error ? ToneVerdict.Met : room < -error ? ToneVerdict.NotMet : ToneVerdict.Unresolved);
    }
}

/// <summary>
/// The sound of a part that is tapped once: a sum of its tones, each as loud as the tap moves it and dying at the rate of
/// the loss factor. It leaves out the air, the room and what the part lies on.
/// </summary>
public static class StruckSound
{
    /// <summary>How long a medium mallet stays on the part. A tone much faster than that is hardly excited.</summary>
    public const double ContactSeconds = .0005;

    /// <summary>Mono samples, at most 0.9.</summary>
    public static float[] Render(IReadOnlyList<Tone> tones, Strike strike, double lossFactor, int rate = 48_000, double maximumSeconds = 6)
    {
        var voices = tones.Zip(strike.Loudness, (t, l) => (t.Hertz, Loudness: l * Mallet(t.Hertz), Decay: double.Pi * lossFactor * t.Hertz))
            .Where(v => v.Hertz < .45 * rate && v.Loudness != 0).ToArray();
        // Until the slowest has fallen by 60 dB.
        var seconds = voices.Length == 0 ? .1 : Math.Min(maximumSeconds, Math.Log(1000) / voices.Min(v => v.Decay));
        var samples = new double[(int)(seconds * rate)];
        foreach (var (hertz, loudness, decay) in voices)
            for (var i = 0; i < samples.Length; i++) { var t = (double)i / rate; samples[i] += loudness * double.Exp(-decay * t) * double.Sin(double.Tau * hertz * t); }
        var fade = Math.Min(samples.Length, rate / 50);
        for (var i = 0; i < fade; i++) samples[^(i + 1)] *= (double)i / fade;
        var peak = samples.Length == 0 ? 0 : samples.Max(double.Abs);
        return [.. samples.Select(s => peak > 0 ? (float)(.9 * s / peak) : 0f)];
    }

    /// <summary>A half-sine push seen at one frequency, 1 for a slow one.</summary>
    public static double Mallet(double hertz)
    {
        var x = 2 * hertz * ContactSeconds;
        return double.Abs(x - 1) < 1e-6 ? double.Pi / 4 : double.Abs(double.Cos(double.Pi * x / 2) / (1 - x * x));
    }

    /// <summary>16-bit mono PCM.</summary>
    public static byte[] Wave(ReadOnlySpan<float> samples, int rate = 48_000)
    {
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream);
        w.Write("RIFF"u8); w.Write(36 + 2 * samples.Length); w.Write("WAVEfmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
        w.Write(rate); w.Write(2 * rate); w.Write((short)2); w.Write((short)16); w.Write("data"u8); w.Write(2 * samples.Length);
        foreach (var s in samples) w.Write((short)Math.Round(short.MaxValue * Math.Clamp(s, -1f, 1f)));
        return stream.ToArray();
    }
}
