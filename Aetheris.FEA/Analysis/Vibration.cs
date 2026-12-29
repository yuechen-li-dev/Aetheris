using System.Globalization;
using System.Text.RegularExpressions;
using Aetheris.Kernel.Core.Math;

namespace Aetheris.FEA.Analysis;

/// <summary>What an <c>Analysis Vibration</c> asks for. <paramref name="LossFactor"/> only shapes the sound: it does not move a tone.</summary>
public sealed record VibrationSettings(int Modes, double LossFactor, bool LossFactorAssumed, IReadOnlyList<ToneRequirement> Requirements)
{
    /// <summary>Where the part is struck. Tones that this cannot move do not count: a twist, when a bar is struck on its centreline.</summary>
    public (Point3D AtMillimetres, Vector3D Along)? Strike { get; init; }
    /// <summary>A mode counts when the struck point takes at least this share of its largest motion.</summary>
    public const double Heard = .02;
    /// <summary>A quiet metal bar on soft supports. The text of every report says when it was assumed.</summary>
    public const double DefaultLossFactor = .001;
    public const int DefaultModes = 6, MaximumModes = 40;
}

public enum ToneComparison { Within, AtLeast, AtMost }

/// <summary>A tone, or the ratio of two, against a number. Tones count from 1, rigid motion left out.</summary>
public sealed record ToneRequirement(string Name, int Tone, int? Over, ToneComparison Comparison, double Target, double Tolerance, bool ToleranceInCents, string Text, AnalysisProvenance Provenance);

public enum ToneVerdict { Met, NotMet, Unresolved }

/// <summary><paramref name="Deviation"/> is in cents when the tolerance is, else in Hz or as a plain number.</summary>
public sealed record ToneCheck(string Name, string Text, double Measured, double Deviation, ToneVerdict Verdict);

/// <summary>
/// Equal-tempered notes with A4 at 440 Hz. Names are the ones Musica uses, so they can be typed: <c>FSharp5</c>, <c>EFlat4</c>.
/// Middle C is C4, MIDI 60.
/// </summary>
public static class MusicalNote
{
    private static readonly string[] Names = ["C", "CSharp", "D", "EFlat", "E", "F", "FSharp", "G", "AFlat", "A", "BFlat", "B"];

    public static double Hertz(double midi) => 440 * double.Exp2((midi - 69) / 12);
    public static double Cents(double hertz, double reference) => 1200 * double.Log2(hertz / reference);

    public static bool TryParse(string text, out int midi)
    {
        midi = 0;
        var m = Regex.Match(text, "^(?<letter>[A-G])(?<shift>Sharp|Flat)?(?<octave>-1|[0-9])$", RegexOptions.CultureInvariant);
        if (!m.Success) return false;
        var step = m.Groups["letter"].Value[0] switch { 'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, _ => 11 };
        step += m.Groups["shift"].Value switch { "Sharp" => 1, "Flat" => -1, _ => 0 };
        midi = 12 * (int.Parse(m.Groups["octave"].Value, CultureInfo.InvariantCulture) + 1) + step;
        return midi is >= 0 and <= 127;
    }

    /// <summary>The nearest note and how far the tone is above it.</summary>
    public static (int Midi, double Cents) Nearest(double hertz)
    {
        var midi = (int)double.Round(69 + 12 * double.Log2(hertz / 440));
        return (midi, Cents(hertz, Hertz(midi)));
    }

    public static string Name(int midi) => FormattableString.Invariant($"{Names[((midi % 12) + 12) % 12]}{(int)double.Floor(midi / 12d) - 1}");

    /// <summary>Such as <c>A5 +3 cents</c>.</summary>
    public static string Describe(double hertz)
    {
        var (midi, cents) = Nearest(hertz);
        return FormattableString.Invariant($"{Name(midi)} {cents:+0;-0;+0} cents");
    }
}
