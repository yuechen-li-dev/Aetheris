using Aetheris.Kernel.Core.Brep;
using Xunit;

namespace Aetheris.SheetMetal.Tests;

public sealed class SheetMetalTracedEdgeTests
{
    private static string Source
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent;
            return File.ReadAllText(Path.Combine(root!.FullName, "fixtures/Canonical/SheetMetal/traced-edge-attachment.firmament"));
        }
    }

    [Fact]
    public void TracedEdgeComposesWithNamedBaseAndCornerAndCarriesAnInsetBend()
    {
        var result = SheetMetalFirmament.Compile(Source);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(item => item.Message)));
        var part = result.Part!;
        Assert.True(BrepExportPreflight.Validate(part.FormedBody!).IsValid);
        Assert.Equal(FlatPatternStatus.Valid, result.FlatPattern!.Status);
        Assert.NotNull(result.FlatPattern.ExactBlankContour);
        var attachment = Assert.Single(part.AttachmentPaths!);
        Assert.Equal("wall.lipSeat", attachment.StableId);
        Assert.Equal(4d, attachment.Inset, 8);
        Assert.Equal(30d, (attachment.End - attachment.Start).Length, 8);
        Assert.Equal(2, part.Bends.Count);
        var paths = SheetMetalConceptPaths.Inspect(result.Spec!, part, result.FlatPattern);
        Assert.Contains(paths, path => path.Path == "wall.recess.land");
        Assert.Contains(paths, path => path.Path == "Flat.wall.lipSeat");
    }

    [Theory]
    [InlineData("Point2(40mm, 0mm)", "Point2(40mm, 1mm)", "begin and end on V = 0")]
    [InlineData("Point2(35mm, inset)", "Point2(3mm, inset)", "monotone along U")]
    [InlineData("lipSeat: land", "lipSeat: leadIn", "straight, positive inset span")]
    [InlineData("Length = 4mm", "Length = 20mm", "flange's bend root")]
    [InlineData("CenteredAt(50mm)", "CenteredAt(10mm)", "exceeds the flange's outer edge")]
    [InlineData("CenteredAt(50mm)", "CenteredAt(22mm)", "semantic-corner-edge-fragment-conflict")]
    public void InvalidTraceRejectsBeforeExport(string from, string to, string diagnostic)
    {
        var result = SheetMetalFirmament.Compile(Source.Replace(from, to, StringComparison.Ordinal));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, item => item.Message.Contains(diagnostic, StringComparison.Ordinal));
    }
}
