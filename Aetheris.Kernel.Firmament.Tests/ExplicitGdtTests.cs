using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.Visualization;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Pmi")]
public sealed class ExplicitGdtTests
{
    private static string Fixture(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return Path.Combine(directory!.FullName, relative);
    }
    private static string Source() => File.ReadAllText(Fixture("fixtures/Canonical/PMI/explicit-gdt.firmament"));
    public static IEnumerable<object[]> NistSources() => Directory.GetFiles(Fixture("testdata/step242/nist"), "*.stp", SearchOption.AllDirectories)
        .Order().Select(path => new object[] { Path.GetRelativePath(Fixture("."), path).Replace('\\', '/') });
    [Theory, MemberData(nameof(NistSources)), Trait("Category", "SlowCorpus")]
    public void PinnedNistSourceUsesRealCompilerAdmissionAndPreservesItsPmi(string relativePath)
    {
        // A fresh import here is intentional: this qualifies compiler resource loading,
        // source-pin verification and its exact-lane policy, beyond the core body cache.
        var sourceText = File.ReadAllText(Fixture(relativePath));
        var normalized = sourceText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var pin = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();
        var program = $"Model CorpusPart {{ units: mm InlineStep Source {{ path: \"{relativePath}\" textSha256: \"{pin}\" }} }}";
        var result = FirmamentBuildAndExport.CompileSource(program, Fixture("."));
        if (relativePath.EndsWith("-tg.stp", StringComparison.Ordinal))
        {
            Assert.False(result.IsSuccess); Assert.Contains(result.Diagnostics, d => d.Message.Contains("firmament-inline-step-import-failed", StringComparison.Ordinal));
            return;
        }
        Assert.True(result.IsSuccess, relativePath + ": " + string.Join(";", result.Diagnostics.Select(d => d.Message)));
        var before = Step242SemanticPmiInspector.Inspect(sourceText); var after = Step242SemanticPmiInspector.Inspect(result.Value.StepText);
        Assert.Equal(before.DatumCount, after.DatumCount); Assert.Equal(before.DimensionCount, after.DimensionCount);
        Assert.Equal(before.GeometricToleranceCount, after.GeometricToleranceCount);
        Assert.True(BrepExportPreflight.Validate(result.Value.RuntimeBody!, .1).IsValid);
    }
    [Fact]
    public void ExplicitInlineStepToleranceCanBeTighterThanTheDeclaredAccuracy()
    {
        const string path = "testdata/step242/nist/CTC/nist_ctc_02_asme1_ap242-e2.stp";
        const string pin = "6cb05ae481fca54d251b5e63e84aa14860a6bfd8543ac442aff341e1cc1f68a1";
        var source = $"Model Ctc02 {{ units: mm InlineStep part {{ path: \"{path}\" textSha256: \"{pin}\" importTolerance: 0.001mm }} }}";

        var result = FirmamentBuildAndExport.CompileSource(source, Fixture("."));

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Message.Contains("brep-preflight-trim-off-surface", StringComparison.Ordinal));
    }
    [Fact]
    public void ImportedNistPmiSurvivesAndAuthoredControlReusesItsExistingDatums()
    {
        var path = Fixture("fixtures/Canonical/PMI/nist-ctc01-passthrough.firmament");
        var build = FirmamentBuildAndExport.CompileSource(File.ReadAllText(path), Path.GetDirectoryName(path));
        Assert.True(build.IsSuccess, string.Join(";", build.Diagnostics.Select(d => d.Message)));
        // Part 21 orders the partial records of a complex instance alphabetically. OpenCascade ignores a unit
        // context written out of order, and then reads the cone angles in degrees.
        var parsed = Step242SubsetParser.Parse(build.Value.StepText);
        Assert.True(parsed.IsSuccess);
        var complex = parsed.Value.Entities.Select(e => e.Instance).OfType<Step242ComplexEntityInstance>()
            .Select(c => c.Constructors.Select(k => k.Name).ToArray()).ToArray();
        Assert.Contains(complex, names => names.Contains("GLOBAL_UNCERTAINTY_ASSIGNED_CONTEXT"));
        Assert.All(complex, names => Assert.Equal(names.Order(StringComparer.Ordinal), names));
        var inspection = Step242SemanticPmiInspector.Inspect(build.Value.StepText);
        // CTC-01 has four complex controls and two simple inherited tolerance entities.
        Assert.Equal(3, inspection.DatumCount); Assert.Equal(12, inspection.DimensionCount); Assert.Equal(7, inspection.GeometricToleranceCount);
        var added = Assert.Single(inspection.Items, i => i.Name == "RevisionProfile");
        Assert.Equal(new[] { "A", "B" }, added.DatumReferences); Assert.Equal(.1, added.Value);
        Assert.NotEmpty(added.GeometricFaceEntityIds); Assert.Contains("FREE_STATE", added.Modifiers);
    }
    [Fact]
    public void UnchangedPmiExportUsesStrictPhysicalBoundaryChecksInsteadOfAggregateUvStatus()
    {
        var path = Fixture("fixtures/Canonical/PMI/nist-ftc11-passthrough.firmament");
        var source = File.ReadAllText(path);
        foreach (var specimen in new[] { source, source[..source.IndexOf("    Pmi {", StringComparison.Ordinal)] + "}" })
        {
            var build = FirmamentBuildAndExport.CompileSource(specimen, Path.GetDirectoryName(path));
            Assert.True(build.IsSuccess, string.Join(";", build.Diagnostics.Select(d => d.Message)));
            // FTC-11 used to stand in for a part without qualified UV traces. That status came from the pcurve
            // validator ignoring edge sense (Nov 2026): within the InlineStep route's 0.1 mm recovery allowance
            // every trace is recovered and valid, so the part qualifies and none are omitted. The unqualified-UV
            // export path this test was named for needs a genuinely unqualified specimen.
            Assert.Equal(Aetheris.Kernel.Core.Import.ImportQualificationStatus.Qualified, build.Value.RuntimeBody!.ImportQualification!.GeometryStatus);
            Assert.DoesNotContain(build.Diagnostics, d => d.Message.StartsWith("step-export-recovered-pcurves-omitted:", StringComparison.Ordinal));
            var inspection = Step242SemanticPmiInspector.Inspect(build.Value.StepText);
            Assert.Equal(2, inspection.DatumCount); Assert.Equal(6, inspection.DimensionCount);
            Assert.Equal(specimen == source ? 5 : 4, inspection.GeometricToleranceCount);
        }
    }
    [Fact]
    public void ExplicitControlsBuildWithoutRequirementsAndPreserveGeometryAndFaceAssociations()
    {
        var source = Source();
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join(";", build.Diagnostics.Select(d => d.Message)));
        var inspection = Step242SemanticPmiInspector.Inspect(build.Value.StepText);
        Assert.True(inspection.Success); Assert.Equal(3, inspection.DatumCount); Assert.Equal(3, inspection.GeometricToleranceCount);
        var flatness = Assert.Single(inspection.Items, i => i.Kind == "Flatness"); Assert.Equal(.03, flatness.Value);
        var position = Assert.Single(inspection.Items, i => i.Kind == "Position");
        Assert.Equal(.0254, position.Value); Assert.Equal(new[] { "A", "B", "C" }, position.DatumReferences);
        Assert.Contains("MAXIMUM_MATERIAL_REQUIREMENT", position.Modifiers);
        Assert.Equal(new[] { "cylindrical or circular" }, position.ZoneForms);
        Assert.All(inspection.Items, i => Assert.NotEmpty(i.GeometricFaceEntityIds));
        var withoutPmi = source[..source.IndexOf("    Pmi {", StringComparison.Ordinal)] + "}";
        var baseline = FirmamentBuildAndExport.CompileSource(withoutPmi);
        Assert.True(baseline.IsSuccess);
        var body = Step242Importer.ImportBody(build.Value.StepText).Value;
        var original = Step242Importer.ImportBody(baseline.Value.StepText).Value;
        Assert.Equal(Step242Exporter.ExportBody(original).Value, Step242Exporter.ExportBody(body).Value);
        Assert.Equal(6, PmiDisplayProjection.FromStep(build.Value.StepText).Count);
    }
    [Theory]
    [InlineData("Flatness", false)] [InlineData("Straightness", false)] [InlineData("Roundness", false)] [InlineData("Cylindricity", false)]
    [InlineData("Parallelism", true)] [InlineData("Perpendicularity", true)] [InlineData("Angularity", true)]
    [InlineData("Position", true)] [InlineData("LineProfile", true)] [InlineData("SurfaceProfile", true)]
    [InlineData("CircularRunout", true)] [InlineData("TotalRunout", true)]
    public void EveryAdmittedControlHasSemanticReadback(string kind, bool datums)
    {
        var source = Source(); var start = source.IndexOf("        Flatness", StringComparison.Ordinal);
        var target = kind is "Roundness" or "Cylindricity" or "CircularRunout" or "TotalRunout" or "Position" ? "face(Mount.Wall)" : "face(+Z)";
        source = source[..start] + $"        {kind} Control {{ target: {target} tolerance: 0.0254mm {(datums ? "datumRefs: [A, B, C]" : "")} }}\n    }}\n}}";
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join(";", build.Diagnostics.Select(d => d.Message)));
        var control = Assert.Single(Step242SemanticPmiInspector.Inspect(build.Value.StepText).Items, i => i.Kind == kind);
        Assert.Equal(.0254, control.Value); Assert.NotEmpty(control.GeometricFaceEntityIds);
        Assert.Equal(datums ? new[] { "A", "B", "C" } : [], control.DatumReferences);
    }
    [Theory]
    [InlineData("datumRefs: [A, B, C]", "datumRefs: [A, Missing]", "pmi-unknown-datum")]
    [InlineData("datumRefs: [A, B, C]", "datumRefs: [A, A]", "pmi-datum-precedence-invalid")]
    [InlineData("modifiers: [MaximumMaterial]", "modifiers: [MaximumMaterial, LeastMaterial]", "pmi-modifier-invalid")]
    [InlineData("tolerance: 0.0254mm", "tolerance: 1mil", "pmi-tolerance")]
    [InlineData("target: face(+Z) tolerance: 0.03mm", "target: face(+Z) tolerance: 0.01mm datumRefs: [A]", "pmi-datum-not-applicable")]
    public void InvalidControlsRejectAdmission(string from, string to, string code)
    {
        var source = Source().Replace(from, to, StringComparison.Ordinal);
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.False(parsed.IsSuccess); Assert.Contains(parsed.Diagnostics, d => d.Contains(code, StringComparison.Ordinal));
        Assert.False(FirmamentBuildAndExport.CompileSource(source).IsSuccess);
    }
    [Fact]
    public void AnInchToleranceReachesStepInMillimetresExactly()
    {
        var source = Source();
        Assert.Contains("tolerance: 0.0254mm", source);
        var build = FirmamentBuildAndExport.CompileSource(source.Replace("tolerance: 0.0254mm", "tolerance: 0.001in", StringComparison.Ordinal));
        Assert.True(build.IsSuccess, string.Join(";", build.Diagnostics.Select(d => d.Message)));
        static double[] Values(string step) => [.. Step242SemanticPmiInspector.Inspect(step).Items.Where(i => i.Value is not null).Select(i => (double)i.Value!)];
        Assert.Contains(0.0254, Values(build.Value.StepText));
        Assert.Equal(Values(FirmamentBuildAndExport.CompileSource(source).Value.StepText), Values(build.Value.StepText));
    }
    [Fact]
    public void NumericalPrecisionWitnessDoesNotRoundATinyToleranceToZero()
    {
        // Precision qualification only, not a proposed manufacturing specification.
        var build = FirmamentBuildAndExport.CompileSource(Source().Replace("tolerance: 0.03mm", "tolerance: 0.00000000000000001mm", StringComparison.Ordinal));
        Assert.True(build.IsSuccess, string.Join(";", build.Diagnostics.Select(d => d.Message)));
        Assert.Equal(1e-17, Assert.Single(Step242SemanticPmiInspector.Inspect(build.Value.StepText).Items, i => i.Kind == "Flatness").Value);
    }
    [Theory]
    [InlineData("Position Bad { target: face(+Z) tolerance: 0.05mm zone: Cylindrical datumRefs: [A] }", "the target is flat")]
    [InlineData("Position Bad { target: face(+Z) tolerance: 0.05mm zone: Spherical datumRefs: [A] }", "the target is flat")]
    [InlineData("Cylindricity Bad { target: face(+Z) tolerance: 0.05mm }", "Cylindricity needs a cylindrical shaft")]
    [InlineData("Flatness Bad { target: bore tolerance: 0.05mm }", "Flatness needs a plane")]
    [InlineData("Position Good { target: bore tolerance: 0.05mm zone: Cylindrical datumRefs: [A] }", null)]
    [InlineData("Flatness Good { target: face(+Z) tolerance: 0.05mm }", null)]
    public void AControlThatContradictsItsFacesIsRefused(string control, string? reason)
    {
        var build = FirmamentBuildAndExport.CompileSource($$"""
            Model Plate { units: mm
              Profile plan = RoundedRect2 { center: [0mm, 0mm]; size: [60mm, 40mm]; radius: 5mm }
              Compose Body {
                Base plate { profile: plan; from: 0mm; to: 12mm; role: Stock }
                Hole<Shaft> bore { on: +Z; center: [0mm, 0mm]; diameter: 20mm; end: ThroughAll }
              }
              Pmi { Datum A { target: face(-Z) } {{control}} }
            }
            """);
        Assert.True(reason is null == build.IsSuccess, string.Join(";", build.Diagnostics.Select(d => d.Message)));
        if (reason is not null) Assert.Contains(build.Diagnostics, d => d.Message.Contains(reason, StringComparison.Ordinal));
    }
    [Theory]
    [InlineData("Cylindrical", "Ø0.0254")]
    [InlineData("Spherical", "SØ0.0254")]
    [InlineData("BetweenSurfaces", "BetweenSurfaces 0.0254")]
    public void EveryAuthoredZoneFormSurvivesPresentation(string zone, string text)
    {
        var build = FirmamentBuildAndExport.CompileSource(Source().Replace("zone: Cylindrical", "zone: " + zone, StringComparison.Ordinal));
        Assert.True(build.IsSuccess, string.Join(";", build.Diagnostics.Select(d => d.Message)));
        var label = Assert.Single(PmiDisplayProjection.FromStep(build.Value.StepText), item => item.Kind == "Position");
        Assert.Contains(text, label.Text);
    }
}
