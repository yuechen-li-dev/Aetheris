using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class TemplateReferenceReplayTests
{
    [Theory]
    [InlineData("setTablePreset", "Selected", "Large")]
    [InlineData("setInstancePreset", "Stack/Stack/Lower", "Small")]
    public void SharedAndPrivateSelectionsRebuildTheStack(string kind, string node, string upper)
    {
        var text = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Reuse/preset-stack.firmament");
        var change = FirmamentLanguageEditService.Apply(text, "test.firmament", "1",
            [new(kind) { Node = node, Field = "Spec", Value = "Large" }]);
        var outline = FirmamentLanguageOutlineService.Outline(change.Text, "test.firmament", "2");
        string Key(string name) => outline.Nodes.Single(n => n.Id == "Stack/Stack/" + name).TemplateControls!.Presets.Single().SelectorText;
        Assert.Equal("Large", Key("Lower"));
        Assert.Equal(upper, Key("Upper"));
        var replay = FirmamentPresetReplay.Compare(text, change.Text, "test.firmament");
        Assert.True(replay.Success, string.Join(", ", replay.Diagnostics.Select(d => d.Message)));
        Assert.Contains(replay.References, r => r.Kind == "Mate" && r.Status == "Preserved");
    }

    [Fact]
    public void DetachingANestedPresetKeepsOverridesAndChecksTheOriginalSpan()
    {
        var text = FirmamentCorpusHarness.ReadFixtureText("fixtures/Canonical/Templates/table-driven-mounting-plate.firmament");
        var plate = FirmamentLanguageOutlineService.Outline(text, "test.firmament", "1").Nodes.Single(n => n.TemplateControls != null);
        var preset = Assert.Single(plate.TemplateControls!.Presets);
        var op = new FirmamentLanguageEditOperation("setInstancePreset")
            { Node = plate.Id, Field = preset.Path, Value = "Large", Span = preset.SelectorSpan };
        var change = FirmamentLanguageEditService.Apply(text, "test.firmament", "1", [op]);
        var controls = FirmamentLanguageOutlineService.Outline(change.Text, "test.firmament", "2").Nodes.Single(n => n.Id == plate.Id).TemplateControls!;
        Assert.Contains("Static SmallStandard = PlateStandards[Small]", change.Text);
        Assert.Contains(controls.Values, v => v.Path == "Spec.Standard.Width" && v.Number == 80);
        Assert.Contains(controls.Values, v => v.Path == "Spec.Thickness" && v.Number == 10);
        var stale = Assert.Throws<FirmamentLanguageEditException>(() =>
            FirmamentLanguageEditService.Apply("  " + text, "test.firmament", "2", [op]));
        Assert.Equal("edit-preset-stale", stale.Code);
    }

    [Fact]
    public void AConstrainedStackKeepsRegionDimensionsWhenLoweringTheBox()
    {
        var text = FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Reuse/preset-stack.firmament")
            .Replace("    Box Body", "    Require stock => Spec.Width >= 18mm\n    Box Body");
        var result = FirmamentPresetReplay.Compare(text, text.Replace("Sizes[Small]", "Sizes[Large]"), "test.firmament");
        Assert.True(result.Success, string.Join(", ", result.Diagnostics.Select(d => d.Message)));
        var dimensions = result.References.Where(r => r.Kind == "PMI" && r.Name == "Body.SeatSize").ToArray();
        Assert.Equal(2, dimensions.Length);
        Assert.All(dimensions, d => Assert.Equal(10, d.After!.ValueMm));
    }

    private static string Hinge => FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Reuse/preset-hinge.firmament");
    private static string Plate => FirmamentCorpusHarness.ReadFixtureText("fixtures/Regression/Reuse/preset-index-plate.firmament");
    private static string Shop => FirmamentCorpusHarness.ReadFixtureText("fixtures/Canonical/CNC/shop.firmament");
    private static PresetReplayResult Preview(string source, string row, string cam, string owner = "Selected") =>
        FirmamentPresetReplay.Preview(source, "test.firmament", "1",
            new("setTablePreset") { Node = owner, Field = "Spec", Value = row }, cam, Shop);

    [Theory]
    [InlineData("Large", true, 10)]
    [InlineData("Loose", false, 12)]
    public void PressFitIsMeasuredAgainEvenWhenTheSameMateAndBoreAreStillPresent(string row, bool accepted, int diameter)
    {
        var text = Hinge;
        var result = Preview(text, row, "Hinge.Bracket");
        Assert.Equal(accepted, result.Success);
        var seat = Assert.Single(result.References, r => r.Kind == "Face" && r.Scope == "Hinge.Bracket" && r.Name.Contains("Seat.Wall"));
        var drill = Assert.Single(result.References, r => r.Kind == "CAM" && r.Name.EndsWith("Shaft/Seat", StringComparison.Ordinal));
        var size = Assert.Single(result.References, r => r.Kind == "PMI" && r.Name == "Body.SeatSize");
        foreach (var item in new[] { drill, size })
        {
            Assert.Equal("Preserved", item.Status);
            Assert.Equal(10, item.Before!.ValueMm);
            Assert.Equal(diameter, item.After!.ValueMm);
            Assert.Equal(seat.After!.Faces, item.After.Faces);
        }
        Assert.Contains(result.References, r => r.Kind == "Mate" && r.Name.Contains("PressFit") && r.Status == "Preserved");
        var fit = Assert.Single(result.References, r => r.Kind == "Contact" && r.Name.Contains("PressFit"));
        Assert.Contains("Seat.Wall", fit.After!.Target);
        Assert.Contains("Outline_Curve", fit.After.Target);
        int wall = Assert.Single(seat.Before!.Faces);
        if (accepted)
        {
            Assert.Equal(Assert.Single(seat.After!.Faces), result.RebindFace("Hinge.Bracket", wall));
            Assert.Null(result.RebindFace("Hinge.Unknown", wall));
            var edit = Assert.IsType<FirmamentTextEdit>(result.Edit);
            Assert.Equal(text.Replace("Sizes[Small]", "Sizes[Large]"), text.Remove(edit.Start, edit.Length).Insert(edit.Start, edit.Replacement));
            Assert.All(result.References, r => Assert.Equal("Preserved", r.Status));
        }
        else
        {
            Assert.Null(result.Edit);
            Assert.Null(result.RebindFace("Hinge.Bracket", wall));
            Assert.Equal("fit-out-of-range", fit.After.Problem);
            Assert.Equal(1, fit.After.ValueMm);
            Assert.Contains(result.Diagnostics, d => d.Revision == "after" && d.Code == "assembly-contact-fit-out-of-range");
        }
    }

    [Fact]
    public void SmallerPatternLosesTwoNamedWallsAndDrillsAndLargerPatternAddsThem()
    {
        var fewer = Preview(Plate, "Three", "part", "IndexPlate/Selected");
        Assert.False(fewer.Success);
        Assert.Null(fewer.Edit);
        Assert.Empty(fewer.Diagnostics);
        foreach (var lost in new[] { "HalfArc_Instance3", "HalfArc_Instance4" })
        foreach (var kind in new[] { "Face", "CAM" })
            Assert.Contains(fewer.References, r => r.Kind == kind && r.Name.Contains(lost) && r.Status == "Missing");
        var more = Preview(Plate.Replace("Sizes[Five]", "Sizes[Three]"), "Five", "part", "IndexPlate/Selected");
        Assert.True(more.Success);
        Assert.Equal(4, more.References.Count(r => r.Status == "Added"));
        var pilot = Assert.Single(more.References, r => r.Kind == "Face" && r.Name.Contains("Pilot.Wall"));
        var oldId = Assert.Single(pilot.Before!.Faces);
        var newId = Assert.Single(pilot.After!.Faces);
        Assert.NotEqual(oldId, newId);
        Assert.Equal(newId, more.RebindFace("part", oldId));
        Assert.Contains(more.References, r => r.Kind == "Face" && r.Status == "Added" && r.After!.Faces.Contains(oldId));
        foreach (var name in new[] { "Plate.HubSize", "Op10/Shaft/Pilot" })
        {
            var item = Assert.Single(more.References, r => r.Name == name);
            Assert.Equal(oldId, Assert.Single(item.Before!.Faces));
            Assert.Equal(newId, Assert.Single(item.After!.Faces));
        }
    }

    [Fact]
    public void AReusedFaceNumberCannotRescueAReplacedFeatureOrItsDimension()
    {
        var revised = Hinge.Replace("Hole<Shaft> Seat ", "Hole<Shaft> Other ").Replace("feature: Body.Seat ", "feature: Body.Other ");
        var result = FirmamentPresetReplay.Compare(Hinge, revised, "test.firmament");
        Assert.Empty(result.Diagnostics);
        Assert.False(result.Success);
        var size = Assert.Single(result.References, r => r.Name == "Body.SeatSize");
        Assert.Equal(size.Before!.Faces, size.After!.Faces);
        Assert.Equal("Retargeted", size.Status);
        Assert.Contains(result.References, r => r.Kind == "Contact" && r.Name.Contains("PressFit") && r.Status == "Retargeted");
    }

    [Fact]
    public void RefuseAnUnknownMachiningScopeAndAnInvalidCandidate()
    {
        var badScope = Preview(Plate, "Three", "unrelated", "IndexPlate/Selected");
        Assert.Contains(badScope.Diagnostics, d => d.Code == "cam-scope-missing");
        Assert.Null(badScope.Edit);
        var invalid = Preview(Hinge.Replace("10mm, 10mm, 12mm", "10mm, 50mm, 12mm"), "Large", "Hinge.Bracket");
        Assert.False(invalid.Success);
        Assert.Null(invalid.Edit);
        Assert.Contains(invalid.Diagnostics, d => d.Revision == "after" && d.Code == "assembly-definition-materialization-failed");
    }
}
