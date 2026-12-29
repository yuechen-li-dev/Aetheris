using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class TemplateReferenceReplayTests
{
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
