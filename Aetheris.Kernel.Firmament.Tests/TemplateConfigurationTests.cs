using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class TemplateConfigurationTests
{
    private static string Plate => FirmamentCorpusHarness.ReadFixtureText("fixtures/Canonical/Templates/table-driven-mounting-plate.firmament");
    private static string Gear => FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Reuse/gear-constraints.firmament");
    private static FirmamentTemplateControls Controls(string source) =>
        Assert.Single(FirmamentLanguageOutlineService.Outline(source, "part.firmament", "1").Nodes,
            n => n.TemplateControls != null).TemplateControls!;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SelectingARecordRowPreservesThicknessAndReplays(bool inline)
    {
        var source = inline ? Plate.Replace("Thickness: 10mm", "Standard: PlateStandards[Small]; Thickness: 10mm") : Plate;
        var preset = Assert.Single(Controls(source).Presets);
        Assert.Equal("Spec.Standard", preset.Path);
        Assert.Equal("PlateStandard", preset.RowType);
        Assert.Equal("Kind", preset.KeyField);
        Assert.EndsWith(inline ? "/ThickSmall" : "/SmallStandard", preset.Owner);
        Assert.Equal(["Small", "Large"], preset.Options.Select(o => o.Selector));
        var width = preset.Options[1].Fields.Single(f => f.Path == "Width");
        Assert.Equal(("Length", 80d, "mm"), (width.Type, width.Number!.Value, width.Unit));
        var op = new FirmamentLanguageEditOperation("setTablePreset")
            { Node = preset.Owner, Field = preset.Path, Span = preset.SelectorSpan, Value = "Large" };
        var edit = FirmamentLanguageEditService.Apply(source, "part.firmament", "1", [op]);
        var span = preset.SelectorSpan;
        Assert.Equal(source.Remove(span.Start, span.Length).Insert(span.Start, "Large"), edit.Text);
        Assert.Equal(1, Assert.Single(Controls(edit.Text).Presets).Row);
        var parsed = FirmamentV2Parser.Parse(edit.Text);
        Assert.True(parsed.IsSuccess, string.Join(" | ", parsed.Diagnostics));
        var actual = Assert.Single(Assert.Single(parsed.Document!.TemplateInstantiations!).RecordArguments!).Value;
        Assert.Equal("80mm", actual.Members["Standard.Width"]);
        Assert.Equal("30mm", actual.Members["Standard.Height"]);
        Assert.Equal("10mm", actual.Members["Thickness"]);
        Assert.Contains("row:1 key:Large", actual.Provenance);
        var undo = FirmamentLanguageEditService.Apply(edit.Text, "part.firmament", "2", [op with { Value = "Small" }]);
        Assert.Equal(source, undo.Text);
        Assert.Equal("edit-preset-unknown", Assert.Throws<FirmamentLanguageEditException>(() =>
            FirmamentLanguageEditService.Apply(source, "part.firmament", "1", [op with { Value = "Unknown" }])).Code);
    }

    [Fact]
    public void NestedLiteralAndOverrideUseTheSameLookupAndRejectInvalidRows()
    {
        var source = Plate.Replace("Standard: SmallStandard", "Standard: PlateStandards[Large]");
        var parsed = FirmamentV2Parser.Parse(source);
        Assert.True(parsed.IsSuccess, string.Join(" | ", parsed.Diagnostics));
        Assert.Equal(80, Controls(source).Values.Single(v => v.Path == "Spec.Standard.Width").Number);
        var invalidThickness = source.Replace("Thickness: 10mm", "Thickness: -1mm");
        var issue = Assert.Single(Controls(invalidThickness).Issues);
        Assert.Equal(("Spec.Thickness", "Positive", 0d, true, true),
            (issue.Input, issue.Requirement, issue.Limit, issue.Exclusive, issue.Lower));
        Assert.False(FirmamentV2Parser.Parse(invalidThickness).IsSuccess);
        foreach (var (key, reason) in new[] { ("99", "table-index-out-of-range"), ("Unknown", "table-lookup-key-type-mismatch"),
                     ("Medium", "table-key-not-found") })
        {
            var invalid = source.Replace("Small Large", "Small Large Medium").Replace("[Large]", "[" + key + "]");
            var failure = FirmamentV2Parser.Parse(invalid);
            Assert.False(failure.IsSuccess);
            Assert.Contains(failure.Diagnostics, d => d.Contains(reason, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void RepeatingTheSameSelectorStillEditsOnlyTheOverridingStatic()
    {
        var source = Plate.Replace("Standard: SmallStandard", "Standard: PlateStandards[Small]")
            .Replace("Thickness: 10mm", "Standard: PlateStandards[Small]; Thickness: 10mm");
        var preset = Assert.Single(Controls(source).Presets);
        Assert.EndsWith("/ThickSmall", preset.Owner);
        var op = new FirmamentLanguageEditOperation("setTablePreset")
            { Node = preset.Owner, Field = preset.Path, Span = preset.SelectorSpan, Value = "Large" };
        var edit = FirmamentLanguageEditService.Apply(source, "part.firmament", "1", [op]);
        Assert.Equal(source.Replace("[Small]; Thickness", "[Large]; Thickness"), edit.Text);
        Assert.Equal(80, Controls(edit.Text).Values.Single(v => v.Path == "Spec.Standard.Width").Number);
        Assert.Equal("edit-preset-stale", Assert.Throws<FirmamentLanguageEditException>(() =>
            FirmamentLanguageEditService.Apply("  " + source, "part.firmament", "2", [op])).Code);
    }

    [Fact]
    public void AnInlineRowReplacesInheritedScalarLeaves()
    {
        var source = Plate.Replace("Static SmallStandard = PlateStandards[Small]",
            "Static SmallStandard: PlateStandard = PlateStandard { Kind: Small; Width: 40mm; Height: 20mm }")
            .Replace("Thickness: 10mm", "Standard: PlateStandards[Large]; Thickness: 10mm");
        var result = FirmamentV2Parser.Parse(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        var record = Assert.Single(Assert.Single(result.Document!.TemplateInstantiations!).RecordArguments!).Value;
        Assert.Equal("80mm", record.Members["Standard.Width"]);
        Assert.Equal(80, Controls(source).Values.Single(x => x.Path == "Spec.Standard.Width").Number);
    }

    [Fact]
    public void GearLimitIncludesTheToolingFloorAndGivesIndependentAlternatives()
    {
        var source = Gear;
        var controls = Controls(source);
        Assert.Equal(new FirmamentInputBound(37, false, "fit.rootWall"), controls.Inputs.Single(v => v.Name == "bore").Maximum);
        Assert.Empty(controls.Issues);
        var invalid = source.Replace("teeth: 24>", "teeth: 18, bore: 26mm>");
        var limits = Controls(invalid).Issues;
        Assert.Contains(limits, i => i.Input == "teeth" && i.Lower && i.Limit == 19);
        Assert.Contains(limits, i => i.Input == "bore" && !i.Lower && i.Limit == 25);
        var result = FirmamentV2Parser.Parse(invalid);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.SyntaxDiagnostics, d => d.Code == "firmament-template-require-failed" &&
            d.Message.Contains("at most 25mm") && d.Message.Contains("at least 19"));
        foreach (var valid in new[] { source, invalid.Replace("26mm", "25mm"), invalid.Replace("18,", "19,") })
        {
            var corrected = FirmamentV2Parser.Parse(valid);
            Assert.True(corrected.IsSuccess, string.Join(" | ", corrected.Diagnostics));
            Assert.NotNull(corrected.BoundGear);
            Assert.Single(corrected.Document!.TemplateInstantiations!);
        }
        var tooSmall = Controls(source.Replace("teeth: 24>", "teeth: 14>"));
        Assert.Contains(tooSmall.Issues, i => i.Input == "teeth" && i.Limit == 17);
    }

    [Fact]
    public void BoundsFollowDependentDefaultsAndConceptArgumentsWithoutGuessingNonlinearLimits()
    {
        const string source = """
            Concept Fit(d: Length, limit: Length) => 2 * d < limit
            Template<width: Length, gap: Length = width / 2, x: Int, y: Float> Model Family {
                Require fit => Fit(width - gap, 30mm)
                Require strict => 20mm - width < width
                Require curved => x * x < 16
                Require branch => x < 1 || x > 4
                Require ratio => 12 / y < 4
            }
            Model Part = Family<width: 20mm, x: 2, y: 5.0>
            """;
        Assert.Empty(FirmamentLanguageOutlineService.Outline(source, "part.firmament", "1").Diagnostics);
        var controls = Controls(source);
        var width = controls.Inputs.Single(i => i.Name == "width");
        Assert.Equal(new FirmamentInputBound(10, true, "strict"), width.Minimum);
        Assert.Equal(new FirmamentInputBound(30, true, "fit"), width.Maximum);
        Assert.Equal(10, controls.Values.Single(v => v.Path == "gap").Number);
        Assert.DoesNotContain(controls.Inputs, i => i.Name == "gap");
        Assert.All(controls.Inputs.Where(i => i.Name is "x" or "y"), i =>
        {
            Assert.Null(i.Maximum);
            Assert.Null(i.Minimum);
        });
    }
}
