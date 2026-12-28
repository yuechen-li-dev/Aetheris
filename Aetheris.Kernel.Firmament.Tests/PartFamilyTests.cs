using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class PartFamilyTests
{
    internal const string Brackets = """
        Template<width: Length = 80mm, bore: Length = 8mm tol 0.1mm, tilt: Angle = 30deg, holes: Int = 1>
        Model BracketFamily {
            units: mm
            Box Body { size: [width, 30mm, 8mm] }
            Modify Body { Hole<Shaft> Mount { on: +Z center: Point2(0mm, 0mm) diameter: bore end: ThroughAll } }
        }
        Model Bracket80 = BracketFamily<>
        Model Bracket5in = BracketFamily<width: 5in, bore: 2 * 3mm>
        """;

    [Fact]
    public void EachPartOfAFamilyBuildsAloneWithItsOwnValues()
    {
        var family = PartFamily.Read(Brackets);
        Assert.Equal(["Bracket80", "Bracket5in"], family.Select(m => m.Name));
        Assert.All(family, m => Assert.Equal("BracketFamily", m.Template));
        Assert.Equal([("width", "Length", 80d), ("bore", "Length", 8d), ("tilt", "Angle", 30d), ("holes", "Int", 1d)],
            family[0].Values.Select(v => (v.Name, v.Type, Math.Round(v.Number!.Value, 9))));
        Assert.Equal([127d, 6d], family[1].Values.Take(2).Select(v => Math.Round(v.Number!.Value, 9)));
        foreach (var (member, width) in family.Zip([80d, 127d]))
        {
            var built = FirmamentBuildAndExport.CompileSource(member.Source);
            Assert.True(built.IsSuccess, string.Join("; ", built.Diagnostics.Select(d => d.Message)));
            Assert.Equal(width, 2 * built.Value.RuntimeBody!.Topology.Vertices.Max(v => built.Value.RuntimeBody.TryGetVertexPoint(v.Id, out var p) ? p.X : 0), 9);
        }
    }

    [Fact]
    public void AFamilyIsNotOnePartAndSaysSo()
    {
        var message = Assert.Single(FirmamentBuildAndExport.CompileSource(Brackets).Diagnostics).Message;
        Assert.Contains("names 2 parts: Bracket80, Bracket5in", message);
        // One named part, or parts beside an assembly, are read as before.
        Assert.Single(PartFamily.Read(Brackets.Replace("Model Bracket5in = BracketFamily<width: 5in, bore: 2 * 3mm>", "")));
        Assert.Empty(PartFamily.Read(Brackets + "\nAssembly Pair { }"));
    }
}
