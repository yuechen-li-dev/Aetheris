namespace Aetheris.CLI.Tests;

public sealed class InspectIrCliTests
{
    [Fact]
    public void BoxWithHolePrintsEveryStageFromTheBoundComposition()
    {
        // A Box with a Modify hole has no Compose in its source; the stages come from the bound composition.
        var (exit, text, error) = Run(Fixture("Canonical", "Integration", "inspection-block.firmament"), "all");
        Assert.True(exit == 0, error);
        Assert.Contains("feature Body frame=XY axis=+Z {", text);
        Assert.Contains("op Mount: Remove profile=MountShaftProfile z=[0, 12] role=ShaftHole feature=Hole<Shaft> id=hole:Body.Mount d=6", text);
        // 60 × 40 × 12 less a Ø6 through hole, exact before any B-rep exists.
        Assert.Contains($"stack Body volume={Math.Round(60 * 40 * 12 - Math.PI * 9 * 12, 9).ToString(System.Globalization.CultureInfo.InvariantCulture)} {{", text);
        Assert.Contains("minus inner(CircularArc { center=(0, 0) radius=3", text);
        Assert.Contains("surface s7 = Cylinder origin=(0, 0, 0) axis=(0, 0, 1) radius=3", text);
        Assert.Contains("# face(Mount.Wall) (HoleWallFace)", text);
        Assert.Contains("# face(+Z) (BoxFace)", text);
        Assert.Contains("# 7 faces, 15 edges, 10 vertices;", text);
        Assert.Equal(text, Run(Fixture("Canonical", "Integration", "inspection-block.firmament"), "all").Text);
    }

    [Fact]
    public void LevelsSelectStagesAndOtherRoutesSayTheyHaveNoStack()
    {
        var brepOnly = Run(Fixture("Canonical", "Integration", "inspection-block.firmament"), "brep").Text;
        Assert.StartsWith("brep Body {", brepOnly);
        Assert.DoesNotContain("stack Body", brepOnly);

        var (exit, text, _) = Run(Fixture("Regression", "Fillet", "BrepBench", "hole-waist.firmament"), "feature,brep");
        Assert.Equal(0, exit);
        Assert.StartsWith("# No section stack:", text);
        Assert.Contains("brep Body {", text);
    }

    [Fact]
    public void RejectsUnknownLevelsAndStepInput()
    {
        var (exit, _, error) = Run(Fixture("Canonical", "Integration", "inspection-block.firmament"), "ast");
        Assert.Equal(1, exit);
        Assert.Contains("--ir feature, stack, brep", error);
        var step = Path.Combine(Path.GetTempPath(), $"aetheris-ir-{Guid.NewGuid():N}.step");
        File.WriteAllText(step, "ISO-10303-21;");
        try
        {
            (exit, _, error) = Run(step, "brep");
            Assert.Equal(1, exit);
            Assert.Contains("aetheris analyze", error);
        }
        finally { File.Delete(step); }
    }

    private static (int Exit, string Text, string Error) Run(string path, string levels)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = CliRunner.Run(["inspect", path, "--ir", levels], stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static string Fixture(params string[] parts) =>
        Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", .. parts]));
}
