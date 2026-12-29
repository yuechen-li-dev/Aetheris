using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.FEA.Tests;

public sealed class VibrationTests
{
    private static string Study(string body, string fields) => $$"""
        Model Part {
            units: mm
            {{body}}
            Analysis Vibration Ring { body: Body; material: Standard.Materials.Steel.ASTM_A36; {{fields}} }
        }
        """;

    private static VibrationResult Ring(string source)
    {
        var compiled = FirmamentAnalysisCompiler.Compile(source);
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Message)));
        var result = VibrationStudy.Run(compiled.Analysis!);
        Assert.True(result.Solved, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        return result;
    }

    private static string Refusal(string source) => string.Join("\n", FirmamentAnalysisCompiler.Compile(source).Diagnostics.Select(d => d.Code + ": " + d.Message));

    // Euler and Bernoulli: f = b² / (2π L²) √(EI / ρA), for a slender bar.
    private static double Beam(double b, double length, double thickness) => b * b / double.Tau * double.Sqrt(200e9 / 7850) * thickness / double.Sqrt(12) / (length * length);

    [Fact]
    public void AFreeBarRingsAsBeamTheorySays()
    {
        var ring = Ring(Study("Box Body { size: [200mm, 12mm, 4mm] }", "modes: 3; Strike End { at: [200mm, 6mm, 4mm]; along: -Z }"));
        Assert.Equal(200 * 12 * 4 * 7850e-9, ring.MassKilograms, 9);
        foreach (var (tone, b) in ring.Tones.Zip([4.73004, 7.85320, 10.99561])) Assert.InRange(tone.Hertz / Beam(b, .2, .004), .985, 1.001);
        // Its first tone is still at 22.4% of the length, and as strong at one end as at the other.
        double First(double x) => double.Abs(ring.ShapeAt(new(x, 6, 4))[0].Z);
        Assert.InRange(First(.2242 * 200) / First(0), 0, .02);
        Assert.Equal(1, First(200) / First(0), 3);
    }

    [Fact]
    public void AHeldReedRingsLower()
    {
        var ring = Ring(Study("Box Body { size: [100mm, 10mm, 2mm] }", "modes: 2; Fixed Root { region: Body.face(-X) }; Strike Tip { at: [100mm, 5mm, 2mm]; along: -Z }"));
        Assert.InRange(ring.Tones[0].Hertz / Beam(1.87510, .1, .002), .99, 1.02);
        Assert.InRange(ring.Tones[1].Hertz / Beam(4.69409, .1, .002), .99, 1.02);
        Assert.InRange(ring.ShapeAt(new(0, 5, 1))[0].Length / ring.ShapeAt(new(100, 5, 1))[0].Length, 0, 1e-3);
    }

    // A round plate has two of every mode with a nodal diameter. One vector at a time would find only one of them.
    [Fact]
    [Trait("Category", "Slow")]
    public void ARoundPlateHasItsTonesInPairs()
    {
        var tones = Ring(Study("Cylinder Body { radius: 60mm; height: 2mm }", "modes: 5")).Tones.Select(t => t.Hertz).ToArray();
        // Leissa, free edge, Poisson's ratio 0.3: 5.358, 9.003 and 12.439 times √(D / ρh) / a².
        double Plate(double l) => l / (double.Tau * .06 * .06) * double.Sqrt(200e9 * .002 * .002 / 12 / (1 - .09) / 7850);
        foreach (var (tone, l) in tones.Zip([5.358, 5.358, 9.003, 12.439, 12.439])) Assert.InRange(tone / Plate(l), .985, 1.005);
        Assert.Equal(1, tones[1] / tones[0], 3);
        Assert.Equal(1, tones[4] / tones[3], 3);
    }

    [Fact]
    public void RequirementsAreJudgedWithTheirError()
    {
        // The bar above with a wrong note, a true limit, and a ratio that no plain bar has.
        var checks = Ring(Study("Box Body { size: [200mm, 12mm, 4mm] }", """
            modes: 2; Strike End { at: [200mm, 6mm, 4mm]; along: -Z }
            Require note => Tone(1) == A4 tol 10cents
            Require high => Tone(1) >= 400Hz
            Require low => Tone(1) <= 1kHz
            Require octaves => Tone(2) / Tone(1) == 4 tol 0.05
            Require plain => Tone(2) / Tone(1) == 2.75 tol 0.02
            """)).Checks;
        Assert.Equal([ToneVerdict.NotMet, ToneVerdict.Met, ToneVerdict.Met, ToneVerdict.NotMet, ToneVerdict.Met], checks.Select(c => c.Verdict));
        Assert.Equal("Tone(1) == A4 tol 10cents", checks[0].Text);
    }

    [Theory]
    [InlineData("Require r => Tone(1) == A4;", "vibration-requirement")]
    [InlineData("Require r => Tone(1) == H4 tol 5cents;", "vibration-requirement")]
    [InlineData("Require r => Tone(1) >= 4;", "vibration-requirement")]
    [InlineData("Require r => Tone(2) / Tone(1) == 4 tol 5Hz;", "vibration-requirement")]
    [InlineData("Force Tip { region: Body.face(+X); vector: [0N, 0N, 1N] };", "Force")]
    [InlineData("modes: 0;", "Ask for 1 to 40 tones")]
    [InlineData("lossFactor: 2;", "between 0 and 0.5")]
    [InlineData("Strike S { at: [0mm, 0mm, 0mm]; along: down };", "direction of the blow")]
    public void WhatItCannotAnswerIsRefused(string field, string says) =>
        Assert.Contains(says, Refusal(Study("Box Body { size: [200mm, 12mm, 4mm] }", field)));

    [Fact]
    public void NotesAreNamedAsTheyAreTyped()
    {
        Assert.True(MusicalNote.TryParse("A4", out var a) && a == 69);
        Assert.True(MusicalNote.TryParse("FSharp5", out var f) && f == 78);
        Assert.True(MusicalNote.TryParse("GFlat5", out var g) && g == 78);
        Assert.False(MusicalNote.TryParse("H4", out _));
        for (var midi = 0; midi < 128; midi++) Assert.True(MusicalNote.TryParse(MusicalNote.Name(midi), out var back) && back == midi, MusicalNote.Name(midi));
        Assert.Equal("CSharp5 -32 cents", MusicalNote.Describe(544.2));
    }

    [Fact]
    public void ATapSoundsOnlyWhatItMoves()
    {
        Tone[] tones = [new(1, 440, 0), new(2, 1000, 0)];
        var middle = StruckSound.Render(tones, new(default, new(0, 0, 1), [1, 0]), .001, 48_000);
        // One tone that falls by 60 dB in ln 1000 / (π η f) seconds, or stops at the longest allowed.
        Assert.Equal((int)(48_000 * Math.Log(1000) / (Math.PI * .001 * 440)), middle.Length);
        var crossings = Enumerable.Range(1, 47_999).Count(i => middle[i - 1] < 0 && middle[i] >= 0);
        Assert.InRange(crossings, 438, 441);
        Assert.InRange(middle.Max(), .85, .9001);
        Assert.Equal(44 + 2 * middle.Length, StruckSound.Wave(middle).Length);
    }

    // Two sizes from two requirements, written back into the source. The set of eight in the fixture was made this way.
    [Fact]
    [Trait("Category", "Slow")]
    public void ABarIsSizedFromItsNote()
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/Canonical/FEA/Vibration/tuned-bars.firmament"));
        var source = PartFamily.With(File.ReadAllText(path), "A5", new Dictionary<string, string> { ["length"] = "150mm", ["deep"] = "4mm" });
        var solved = new ToneSolver(["length", "deep"], path).Solve(source, PartFamily.Read(source).Single(p => p.Name == "A5"));
        Assert.Null(solved.Problem);
        Assert.True(solved.Result!.IsSuccess);
        Assert.InRange(solved.Values["length"], 144.6, 145.5);
        Assert.InRange(solved.Values["deep"], 4.5, 4.62);
        Assert.Contains($"length: {FormattableString.Invariant($"{solved.Values["length"]}")}mm", solved.Source);
        Assert.Contains("1 value can be solved from 1", new ToneSolver(["length"], path).Solve(source, PartFamily.Read(source)[0]).Problem);
    }
}
