using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class FirmamentReuseTests
{
    [Fact]
    public void RecipeWithRebindsDefaultsAndComputedFields()
    {
        var source = Read("Regression/Reuse/recipe-with.firmament");
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.True(parsed.IsSuccess, string.Join("\n", parsed.Diagnostics));
        var invocation = Assert.Single(parsed.Document!.FeatureInvocations!);
        Assert.EndsWith("/standard", invocation.DerivedFrom);
        Assert.Equal("8mm", invocation.Arguments["diameter"]);
        var hole = Assert.Single(Assert.Single(parsed.Document.ModifyBlocks!).SemanticHoles);
        Assert.Equal("heavy", hole.Name);
        Assert.Equal(9, hole.ShaftDiameter);
        var direct = source.Replace("Feature standard = Bore(center: Point2(0mm, 0mm), pilot: 3mm)", "")
            .Replace("standard with { pilot: 4mm }", "Bore(center: Point2(0mm, 0mm), pilot: 4mm)");
        Assert.Equal(Build(direct).StepText, Build(source).StepText);
    }

    [Theory]
    [InlineData("diameterTypo: 4mm", "firmament-feature-unknown-argument")]
    [InlineData("pilot: 4mm; pilot: 5mm", "firmament-feature-duplicate-argument")]
    public void RecipeWithRejectsInvalidParameterLists(string overrides, string expected)
    {
        var parsed = FirmamentV2Parser.Parse(Read("Regression/Reuse/recipe-with.firmament")
            .Replace("pilot: 4mm", overrides));
        Assert.False(parsed.IsSuccess);
        Assert.Contains(parsed.Diagnostics, d => d.StartsWith(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void FamilyWithSpecializesAProfileAndChecksItsRequirements()
    {
        var source = Read("Regression/Reuse/family-with.firmament");
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.True(parsed.IsSuccess, string.Join("\n", parsed.Diagnostics));
        var family = Assert.Single(parsed.Document!.TemplateInstantiations!, i => i.Instance == "wide");
        Assert.EndsWith("/standard", family.DerivedFrom);
        Assert.Equal("30mm", family.ValueArguments["height"]);
        Assert.Contains("height", family.DefaultedArguments);
        var explicitSource = source.Replace("standard with { width: 30mm }", "Blank<width: 30mm>");
        Assert.Equal(Build(explicitSource).StepText, Build(source).StepText);

        var invalid = FirmamentV2Parser.Parse(source.Replace("width: 30mm", "width: -30mm"));
        Assert.False(invalid.IsSuccess);
        Assert.Contains(invalid.SyntaxDiagnostics, d => d.Target == "wide" && d.Severity == "error");
    }

    [Fact]
    public void WithDiagnosesPlainDeclarationsAndPatternInstances()
    {
        var profile = Read("Regression/Reuse/family-with.firmament")
            .Replace("Profile standard = Blank<width: 20mm>", "Profile standard = Circle2 { center: [0mm, 0mm]; radius: 10mm }");
        Assert.Contains(FirmamentV2Parser.Parse(profile).Diagnostics, d => d.StartsWith("firmament-template-with-source", StringComparison.Ordinal));
        var pattern = Read("Canonical/Set/record-payloads.firmament")
            .Replace("Pattern MountPattern", "Feature custom = MountPattern.left with { diameter: 8mm }\n        Pattern MountPattern");
        Assert.Contains(FirmamentV2Parser.Parse(pattern).Diagnostics, d => d.StartsWith("firmament-symmetry-with-pattern-instance", StringComparison.Ordinal));
    }

    [Fact]
    public void KeyedRecordRecipesKeepOneApplicationPerNamedInstance()
    {
        var source = Read("Canonical/Set/record-payloads.firmament");
        var parse = FirmamentV2Parser.Parse(source);
        Assert.True(parse.IsSuccess, string.Join("\n", parse.Diagnostics));
        var pattern = Assert.Single(parse.Document!.StaticAuthoring!.Patterns);
        Assert.NotEmpty(pattern.GeneratedIds);
        var applications = parse.Document.FeatureInvocations!;
        Assert.All(applications, application => Assert.Single(application.GeneratedResults));
        Assert.Equal(pattern.GeneratedIds, applications.SelectMany(a => a.GeneratedResults));
        Assert.NotNull(FirmamentV2FeatureExpansion.ApplicationFor(parse.Document, pattern.GeneratedIds[0].Replace('.', '_')));
        _ = Build(source);
    }

    [Theory]
    [InlineData("Regression/LanguageBurnIn/pattern-finish/pattern-finish.firmament")]
    [InlineData("Regression/CanonicalGeometry/profile-compose-l-bracket-external-modify-counterbore.firmament")]
    [InlineData("Regression/LanguageBurnIn/finish-pattern/finish-pattern.firmament")]
    public void LegacyRecipeMigrationPreservesStepAndInstances(string fixture)
    {
        var source = Read(fixture);
        var legacy = FirmamentV2Parser.Parse(source);
        Assert.Contains(legacy.SyntaxDiagnostics, d => d.Code == "firmament-feature-template-pattern-deprecated" && d.Severity == "warning");
        var rewrite = FirmamentRecipeMigration.Rewrite(source);
        Assert.Equal(1, rewrite.Patterns);
        var before = Build(source);
        var after = Build(rewrite.Source);
        Assert.Equal(before.StepText, after.StepText);
        Assert.Equal(Assert.Single(before.Patterns!).GeneratedInstances, Assert.Single(after.Patterns!).GeneratedInstances);
    }

    private static FirmamentStepExportResult Build(string source)
    {
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        return result.Value;
    }

    private static string Read(string path) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures", path));
}
