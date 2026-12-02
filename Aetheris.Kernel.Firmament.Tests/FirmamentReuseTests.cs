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
        Assert.Contains(invocation.InputOrigins, origin => origin.Input == "pilot" && origin.Kind == "Override"
            && At(source, origin.SourceSpan) == "4mm");
        Assert.Contains(invocation.InputOrigins, origin => origin.Input == "diameter" && origin.Kind == "Default"
            && At(source, origin.SourceSpan) == "pilot * 2");
        var hole = Assert.Single(Assert.Single(parsed.Document.ModifyBlocks!).SemanticHoles);
        Assert.Equal("heavy", hole.Name);
        Assert.Equal(9, hole.ShaftDiameter);
        var direct = source.Replace("Feature standard = Bore(center: Point2(0mm, 0mm), pilot: 3mm)", "")
            .Replace("standard with { pilot: 4mm }", "Bore(center: Point2(0mm, 0mm), pilot: 4mm)");
        Assert.Equal(Build(direct).StepText, Build(source).StepText);
    }

    [Fact]
    public void RecipeTypeFailurePointsToTheAuthoredOverrideInBuildAndEditor()
    {
        var source = Read("Regression/Reuse/recipe-with.firmament").Replace("pilot: 4mm", "pilot: 31deg");
        var parsed = FirmamentV2Parser.Parse(source);
        var error = Assert.Single(parsed.SyntaxDiagnostics, d => d.Code.StartsWith("firmament-feature-argument-type", StringComparison.Ordinal));
        Assert.EndsWith("/heavy", error.ApplicationIdentity);
        Assert.Equal("31deg", At(source, error.SourceSpan));
        Assert.Equal("Override", Assert.Single(error.InputOrigins).Kind);
        var failure = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(failure.IsSuccess);
        Assert.Contains(failure.Diagnostics.Select(d => FirmamentBuildAdmissionValidation.Present(d, "test.firmament", source)),
            d => d.ApplicationIdentity == error.ApplicationIdentity && d.SourceSpan == error.SourceSpan);
        var analysis = FirmamentLanguageAnalysisService.Analyze(source, "test.firmament", "1");
        Assert.Contains(analysis.Diagnostics, d => d.ApplicationIdentity == error.ApplicationIdentity
            && source.Substring(d.Start, d.Length) == "31deg" && d.InputOrigins.Count == 1);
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

        var invalidSource = source.Replace("width: 30mm", "width: -30mm");
        var invalid = FirmamentV2Parser.Parse(invalidSource);
        Assert.False(invalid.IsSuccess);
        var requirement = Assert.Single(invalid.SyntaxDiagnostics, d => d.Target == "wide" && d.Stage == "Template requirement");
        Assert.EndsWith("/wide", requirement.ApplicationIdentity);
        Assert.Equal("-30mm", At(invalidSource, requirement.SourceSpan));
        Assert.Contains(requirement.InputOrigins, origin => origin.Input == "width" && origin.Kind == "Override");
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

    [Fact]
    public void FootprintFailureReportsTheKeyedRecordRowAndRecipeInputs()
    {
        var source = Read("Canonical/Span/plane-hole-support.firmament")
            .Replace("Static Mounts: MountSpec[] = [", "Static Mounts: Set<MountSpec> {")
            .Replace("MountSpec { Center: Point2(-16mm, -9mm) }", "sw => MountSpec { Center: Point2(-16mm, -9mm) }")
            .Replace("MountSpec { Center: Point2(16mm, -9mm) }", "se => MountSpec { Center: Point2(16mm, -9mm) }")
            .Replace("MountSpec { Center: Point2(-16mm, 9mm) }", "nw => MountSpec { Center: Point2(-16mm, 9mm) }")
            .Replace("MountSpec { Center: Point2(16mm, 9mm) }", "ne => MountSpec { Center: Point2(28mm, 9mm) }")
            .Replace("    ]", "    }")
            .Replace("M8Counterbore(spec: MountSpec)", "M8Counterbore(spec: MountSpec, bore: Length)")
            .Replace("counterboreDiameter: 16mm", "counterboreDiameter: bore")
            .Replace("row => M8Counterbore(spec: row)", "row => Forward(spec: row)")
            .Replace("    Concept Struct Layout", """
                Feature Forward(spec: MountSpec) -> Hole<Counterbore> {
                    return M8Counterbore(spec: spec, bore: 16mm)
                }
                Concept Struct Layout
            """);
        var parsed = FirmamentV2Parser.Parse(source);
        var diagnostic = Assert.Single(parsed.SyntaxDiagnostics,
            d => d.Code == "firmament-feature-footprint-outside-span");
        Assert.EndsWith("/MountPattern.ne", diagnostic.ApplicationIdentity);
        Assert.StartsWith("ne =>", At(source, diagnostic.SourceSpan));
        Assert.Contains(diagnostic.InputOrigins, input => input.Kind == "PatternRow" && input.Dependency == "MountPattern.ne.Center");
        Assert.Contains(diagnostic.InputOrigins, input => input.Input == "bore" && At(source, input.SourceSpan) == "16mm");
        Assert.Contains("MountingArea", diagnostic.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecipeReportsTheResolvedStaticAndEnclosingFamilyParameter(bool nested)
    {
        const string source = """
            Model CaptureExample {
                units: mm
                Static allowance: Length = 1mm
                Template<width: Length>
                Struct PlateFamily {
                    Feature Bore(allowance: Length = 2mm) -> Hole<Shaft> {
                        return Hole<Shaft> { on: +Z; center: Point2(0mm, 0mm); diameter: width + allowance; end: ThroughAll }
                    }
                    Box Stock { size: [40mm, 30mm, 8mm] }
                    Modify Stock { Feature hole = Bore() }
                }
                Struct Plate = PlateFamily<width: 5mm>
            }
            """;
        var authoring = nested ? source.Replace("Feature Bore", "Template<> Struct Nested {\n Feature Bore")
            .Replace("Modify Stock { Feature hole = Bore() }", "Modify Stock { Feature hole = Bore() }\n}\nStruct inside = Nested<>") : source;
        var parsed = FirmamentV2Parser.Parse(authoring);
        Assert.True(parsed.IsSuccess, string.Join("\n", parsed.Diagnostics));
        var invocation = Assert.Single(parsed.Document!.FeatureInvocations!);
        var capture = Assert.Single(invocation.Captures);
        Assert.Equal("Plate.width", capture.Binding);
        Assert.Equal("5mm", At(authoring, capture.SourceSpan));

        var staticSource = Read("Regression/Reuse/recipe-with.firmament")
            .Replace("    Feature Bore", "    Static allowance: Length = 1mm\n    Feature Bore")
            .Replace("diameter + 1mm", "diameter + allowance");
        var staticParse = FirmamentV2Parser.Parse(staticSource);
        Assert.True(staticParse.IsSuccess, string.Join("\n", staticParse.Diagnostics));
        var staticCapture = Assert.Single(Assert.Single(staticParse.Document!.FeatureInvocations!).Captures);
        Assert.EndsWith("/allowance", staticCapture.Binding);
        Assert.Equal("1mm", At(staticSource, staticCapture.SourceSpan));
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
    private static string? At(string source, FirmamentV2SourceSpan? span) => span is null ? null : source.Substring(span.Start, span.Length);
}
