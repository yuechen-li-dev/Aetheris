using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Compare;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>What changed between two STEP files of one part: the features and requirements, not the file.</summary>
[Trait("Suite", "Import")]
public sealed class PartRevisionCompareTests
{
    private static string Corpus(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName, "testdata/step242/nist", name));
    }

    private static RevisionSide Side(string name, string step) => new(name, Step242Importer.ImportBody(step).Value, Step242SemanticPmiInspector.Inspect(step).Items);

    private static RevisionSide Plate(double thickness = 10, string holes = "[-30mm, 0mm] 3mm; [0mm, 0mm] 4mm; [30mm, 0mm] 3mm", double radius = 5, double x = 0)
    {
        var bores = holes.Split(';', StringSplitOptions.TrimEntries).Select((h, i) => (Name: $"bore{i}", At: h[..(h.IndexOf(']') + 1)], R: h[(h.IndexOf(']') + 2)..])).ToArray();
        var built = FirmamentBuildAndExport.CompileSource(FormattableString.Invariant($$"""
            Model Plate {
              units: mm
              Profile outline = RoundedRect2 { center: [{{x}}mm, 0mm]; size: [90mm, 40mm]; radius: {{radius}}mm }

            """) + string.Concat(bores.Select(b => $"  Profile {b.Name}Disc = Circle2 {{ center: {b.At}; radius: {b.R} }}\n")) + FormattableString.Invariant($$"""
              Compose body {
                Base stock { profile: outline; from: 0mm; to: {{thickness}}mm; role: Stock }

            """) + string.Concat(bores.Select(b => FormattableString.Invariant($"    Remove {b.Name} {{ profile: {b.Name}Disc; from: 0mm; to: {thickness}mm; role: Hole }}\n"))) + "  }\n}\n");
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        return Side("plate", built.Value.StepText);
    }

    [Fact]
    public void AMovedFaceAnEnlargedHoleAndAnAddedHoleAreThreeChanges()
    {
        var report = PartRevisionCompare.Compare(Plate(), Plate(12, "[-30mm, 0mm] 3mm; [0mm, 0mm] 4.5mm; [30mm, 0mm] 3mm; [0mm, 12mm] 2mm"))!;
        Assert.Equal([RevisionSubject.Size, RevisionSubject.Hole, RevisionSubject.Hole, RevisionSubject.Flat], report.Changes.Select(c => c.Subject));
        var grown = report.Changes.Single(c => c.Subject == RevisionSubject.Hole && c.Kind == RevisionChangeKind.Changed);
        Assert.Equal(("Ø8 through at (45, 20, 10)", "Ø9 through at (45, 20, 12)", "diameter +1 mm"), (grown.Before, grown.After, grown.Summary));
        Assert.Equal("Ø4 through at (45, 32, 12)", report.Changes.Single(c => c.Kind == RevisionChangeKind.Added).After);
        // The top moved; the plate's walls only grew with it.
        var top = report.Changes.Single(c => c.Subject == RevisionSubject.Flat);
        Assert.Equal("moved 2 mm", top.Summary); Assert.Contains("facing +Z", top.Before);
        Assert.InRange(report.RetrimmedFaces, 9, 20);
    }

    [Fact]
    public void LikeChangesAreOneAndAWholePartShiftIsNotAChangeToEveryFeature()
    {
        var corners = PartRevisionCompare.Compare(Plate(), Plate(radius: 4))!;
        var round = Assert.Single(corners.Changes);
        Assert.Equal("4 rounds", round.Feature); Assert.StartsWith("4X outside R5 at ", round.Before); Assert.StartsWith("4X outside R4 at ", round.After); Assert.Equal(4, round.FacesAfter.Count);

        var shifted = PartRevisionCompare.Compare(Plate(), Plate(holes: "[70mm, 0mm] 3mm; [100mm, 0mm] 4mm; [130mm, 0mm] 3mm", x: 100))!;
        Assert.True(shifted.Same); Assert.Equal([100, 0, 0], shifted.Shift!.Select(v => Math.Round(v, 6)));
        Assert.Contains("No change", PartRevisionCompare.Patch(shifted));
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ATightenedToleranceIsFoundOnItsFeatureWhateverTheEntityNumbers()
    {
        var old = Corpus("CTC/nist_ctc_03_asme1_ap242-e2.stp");
        // The same solid rewritten with every entity renumbered, and one position tolerance halved.
        var renumbered = System.Text.RegularExpressions.Regex.Replace(old, @"#(\d+)", m => "#" + (int.Parse(m.Groups[1].Value) + 70000));
        Assert.True(PartRevisionCompare.Compare(Side("a", old), Side("b", renumbered))!.Same);
        var target = System.Text.RegularExpressions.Regex.Match(old, @"#42=\(\s*GEOMETRIC_TOLERANCE\('Position\.1','',#(\d+)");
        var measure = new System.Text.RegularExpressions.Regex($@"(#{int.Parse(target.Groups[1].Value) + 70000}=[^;]*LENGTH_MEASURE\()([0-9.E+-]+)");
        Assert.Matches(measure, renumbered);
        var tight = measure.Replace(renumbered, m => m.Groups[1].Value + (double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) / 2).ToString("R", System.Globalization.CultureInfo.InvariantCulture), 1);
        var change = Assert.Single(PartRevisionCompare.Compare(Side("a", old), Side("b", tight))!.Changes);
        Assert.Equal((RevisionSubject.Tolerance, "H5", "position Ø0.508 | A | B", "position Ø0.254 | A | B", "tighter: 0.508 to 0.254 wide"), (change.Subject, change.Feature, change.Before, change.After, change.Summary));
    }
}
