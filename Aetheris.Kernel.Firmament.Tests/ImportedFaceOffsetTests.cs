using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Import")]
public sealed class ImportedFaceOffsetTests
{
    private static readonly string Stock = Step242Exporter.ExportBody(BrepPrimitives.CreateBox(40, 30, 12).Value).Value;
    private static readonly string Pin = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Stock.Replace("\r\n", "\n"))));
    private static int Entity(int axis, int sign)
    {
        var body = Step242Importer.ImportBody(Stock).Value;
        return BrepThroughHoleRevision.OffsetChoices(body, .001, []).Single(c => c.Guide?.Axis == axis && c.Guide.Sign == sign).Entity;
    }

    private static Core.Results.KernelResult<FirmamentStepExportResult> Edit(string features)
        => FirmamentBuildAndExport.CompileSource($$"""
            Model Test {
                units: mm
                InlineStep part { path: "stock.step" textSha256: "{{Pin}}" }
                Modify part {
                    {{features}}
                }
            }
            """, "", new Dictionary<string,string> { ["stock.step"] = Stock });

    [Theory]
    [InlineData(0, 1, 40)]
    [InlineData(0, -1, 40)]
    [InlineData(1, 1, 30)]
    [InlineData(1, -1, 30)]
    [InlineData(2, 1, 12)]
    [InlineData(2, -1, 12)]
    public void InwardOffsetsAnchorTheOppositePlane(int axis, int sign, int width)
    {
        var result = Edit($$"""OffsetFace Trim { on: part.Face("#{{Entity(axis,sign)}}") offset: -2mm }""");
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var body = Step242Importer.ImportBody(result.Value.StepText).Value;
        var guide = BrepThroughHoleRevision.OffsetChoices(body, .001, []).Single(c => c.Guide?.Axis == axis && c.Guide.Sign == sign).Guide!;
        Assert.Equal(width - 2, guide.Size, 8);
        Assert.Equal(sign * (width / 2 - 2), guide.Anchor[axis], 8);
    }

    private static string Features(int top) => $$"""
        Hole<Counterbore> Seat {
            on: part.Face("#{{top}}") center: Point3(-8mm,0mm,6mm)
            diameter: 4mm counterboreDiameter: 8mm counterboreDepth: 2mm end: ThroughAll
        }
        Hole<Shaft> Dowel {
            on: part.Face("#{{top}}") center: Point3(8mm,0mm,6mm)
            diameter: 5mm end: Blind(7mm) termination: Flat
        }
        """;

    [Fact]
    public void DepthFollowsTheEntryAndThroughPmiFollowsStock()
    {
        var top = Entity(2,1);
        var result = Edit(Features(top) + "\n" + $$"""OffsetFace Raise { on: part.Face("#{{top}}") size: 15mm }""");
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var body = Step242Importer.ImportBody(result.Value.StepText).Value;
        var bores = BrepThroughHoleRevision.DiscoverBores(body, .001);
        Assert.Equal(2, bores.Count);
        Assert.All(bores, bore => Assert.Equal(9, bore.Center.Z, 8));
        Assert.Equal(2, bores.Single(b => b.Exit != null).Profile.CounterboreDepth);
        Assert.Equal(7, bores.Single(b => b.Exit == null).Depth, 8);
        Assert.Contains("MEASURE_REPRESENTATION_ITEM('depth',15,", result.Value.StepText);
    }

    [Theory]
    [InlineData(2, 1, "size: 7mm")]
    [InlineData(2, 1, "size: 8mm clearance: 1.5mm")]
    [InlineData(2, -1, "size: 7mm")]
    [InlineData(0, -1, "offset: -8mm")]
    [InlineData(2, 1, "offset: 0mm")]
    [InlineData(2, 1, "size: 16mm offset: 4mm")]
    public void RejectsBreakoutsAndAmbiguousRequests(int axis, int sign, string fields)
    {
        var result = Edit(Features(Entity(2,1)) + "\n" + $$"""OffsetFace Trim { on: part.Face("#{{Entity(axis,sign)}}") {{fields}} }""");
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Keep at least") || d.Message.Contains("Change the size") || d.Message.Contains("either size"));
    }
}
