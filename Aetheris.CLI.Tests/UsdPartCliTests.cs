namespace Aetheris.CLI.Tests;

public sealed class UsdPartCliTests
{
    [Fact, Trait("Category", "Slow")]
    public void SavedPartWritesTheSameStepAndBrepTextWithoutRecompiling()
    {
        using var work = new Work();
        var source = work.Copy("Canonical", "Integration", "inspection-block.firmament");
        var (exit, text, error) = Run("build", source, "--output", work.Path("direct.step"), "--usd", work.Path("part.usda"), "--include-source");
        Assert.True(exit == 0, error);
        Assert.Contains("USD: ", text);
        Assert.Contains("7 faces", text);
        Assert.Contains("STEP reproducible, source included", text);

        var usda = File.ReadAllText(work.Path("part.usda"));
        Assert.StartsWith("#usda 1.0", usda);
        Assert.Contains("def Mesh \"Display\"", usda);
        Assert.Contains("custom int[] aetheris:display:triangleFace = ", usda);
        Assert.Contains("custom string aetheris:source:root = ", usda);

        (exit, text, error) = Run("build", work.Path("part.usda"), "--output", work.Path("again.step"));
        Assert.True(exit == 0, error);
        Assert.Contains("(matches the original build)", text);
        Assert.Equal(File.ReadAllBytes(work.Path("direct.step")), File.ReadAllBytes(work.Path("again.step")));

        // The stored body carries the same selectors and roles as the compiled one.
        Assert.Equal(Run("inspect", source, "--ir", "brep").Text, Run("inspect", work.Path("part.usda"), "--ir", "brep").Text);
    }

    [Fact, Trait("Category", "Slow")]
    public void StoredPmiReproducesStepWithDimensions()
    {
        using var work = new Work();
        var source = work.Copy("Canonical", "PMI", "hole-wall-selector.firmament");
        Assert.Equal(0, Run("build", source, "--output", work.Path("direct.step"), "--usd", work.Path("pmi.usda")).Exit);
        Assert.DoesNotContain("aetheris:source:root", File.ReadAllText(work.Path("pmi.usda")));
        Assert.Equal(0, Run("build", work.Path("pmi.usda"), "--output", work.Path("again.step")).Exit);
        Assert.Equal(File.ReadAllBytes(work.Path("direct.step")), File.ReadAllBytes(work.Path("again.step")));
    }

    [Fact, Trait("Category", "Slow")]
    public void ChangedBrepIsRefusedAndOptionsAreChecked()
    {
        using var work = new Work();
        var source = work.Copy("Canonical", "Integration", "inspection-block.firmament");
        Assert.Equal(0, Run("build", source, "--output", work.Path("direct.step"), "--usd", work.Path("part.usda")).Exit);
        var usda = File.ReadAllText(work.Path("part.usda"));
        var line = usda.Split('\n').First(l => l.Contains("aetheris:brep:faceIds"));
        File.WriteAllText(work.Path("changed.usda"), usda.Replace(line, line.Replace("[1,", "[9,", StringComparison.Ordinal), StringComparison.Ordinal));

        var (exit, _, error) = Run("build", work.Path("changed.usda"));
        Assert.Equal(1, exit);
        Assert.Contains("usd-brep-content-mismatch", error);

        Assert.Contains("--include-source applies with --usd", Run("build", source, "--include-source").Error);
        Assert.Contains("accepts only --output and --json", Run("build", work.Path("part.usda"), "--usd", work.Path("x.usda")).Error);
        Assert.Contains("use --ir brep", Run("inspect", work.Path("part.usda"), "--ir", "stack").Error);
        var chain = work.Copy("Canonical", "BodyState", "surf-x3b-add-section-chain-grip.firmament");
        var refused = Run("build", chain, "--usd", work.Path("chain.usda"));
        Assert.Equal(1, refused.Exit);
        Assert.Contains("usd-part-unsupported: --usd saves parts built by the mechanical route", refused.Error);
        Assert.False(File.Exists(work.Path("chain.usda")));
    }

    private static (int Exit, string Text, string Error) Run(params string[] args)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = CliRunner.Run(args, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private sealed class Work : IDisposable
    {
        private readonly string root = Directory.CreateTempSubdirectory("aetheris-usd-").FullName;
        public string Path(string name) => System.IO.Path.Combine(root, name);
        public string Copy(params string[] parts)
        {
            var from = System.IO.Path.GetFullPath(System.IO.Path.Combine([AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", .. parts]));
            var to = Path(parts[^1]);
            File.Copy(from, to);
            return to;
        }
        public void Dispose() => Directory.Delete(root, recursive: true);
    }
}
