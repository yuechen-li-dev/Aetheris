using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class NamedRegionTests
{
    private static string Plate(string members) => $$"""
        Model M {
            units: mm
            Box Plate { size: [100mm, 50mm, 10mm] }
            Modify Plate { Hole<Shaft> Pin { on: +Z; center: Point2(25mm, 0mm); diameter: 20mm; end: ThroughAll } }
            {{members}}
        }
        """;

    [Fact]
    public void RegionsBindToSelectorsAndLeaveTheDocumentAlone()
    {
        var bare = FirmamentV2Parser.Parse(Plate(""));
        var named = FirmamentV2Parser.Parse(Plate("Region Ends { faces: [Left, Plate.face(+X), Plate.face(-X)] } Region Left { faces: [Plate.face(-X)] } Region Bore { feature: Plate.Pin }"));
        Assert.True(named.IsSuccess, string.Join("\n", named.Diagnostics));
        var regions = named.Document!.NamedRegions.ToDictionary(r => r.Name);
        Assert.Equal(["Plate.face(-X)", "Plate.face(+X)"], regions["Ends"].Selectors);
        Assert.Equal(["Plate.Pin"], regions["Bore"].Selectors);
        Assert.All(regions.Values, r => { Assert.Equal("M", r.Owner); Assert.Equal("Plate", r.Body); Assert.NotNull(r.SourceSpan); });
        Assert.Empty(bare.Document!.NamedRegions);
        // Same hole at the same offsets: a blanked declaration leaves every other source span where it was.
        var before = bare.Document.ModifyBlocks!.Single().SemanticHoles.Single(); var after = named.Document.ModifyBlocks!.Single().SemanticHoles.Single();
        Assert.Equal(before with { AuthoredFields = after.AuthoredFields }, after);
    }

    [Fact]
    public void PmiTargetsAcceptARegion()
    {
        var named = FirmamentV2Parser.Parse(Plate("Region Seat { faces: [Plate.face(-Z)] } Pmi { Datum A { target: Seat } }"));
        var direct = FirmamentV2Parser.Parse(Plate("Pmi { Datum A { target: face(-Z) } }"));
        Assert.True(named.IsSuccess, string.Join("\n", named.Diagnostics));
        Assert.Equal(direct.Document!.Pmi!.Single().Target, named.Document!.Pmi!.Single().Target);
    }

    [Fact]
    public void SiblingPartsMayReuseAName_ButASharedPmiMustSayWhich()
    {
        const string parts = """
            Model Two {
                units: mm
                Struct A { Box First { size: [10mm,10mm,10mm] } Region Bottom { faces: [First.face(-Z)] } }
                Struct B { Box Second { size: [10mm,10mm,10mm] } Region Bottom { faces: [Second.face(-Z)] } }
                PMI
            }
            """;
        string[] Codes(string pmi) => FirmamentV2Parser.Parse(parts.Replace("PMI", pmi)).SyntaxDiagnostics
            .Select(d => d.Code).Where(c => c.StartsWith("firmament-region-", StringComparison.Ordinal)).ToArray();
        Assert.Empty(Codes(""));
        Assert.Equal(["firmament-region-ambiguous"], Codes("Pmi { Datum D { target: Bottom } }"));
    }

    [Theory]
    [InlineData("Region R { faces: [Plat.face(-X)] }", "body-unknown")]
    [InlineData("Region R { feature: Plate.Bore }", "feature-unknown")]
    [InlineData("Region R { faces: [] }", "empty")]
    [InlineData("Region R { faces: [Plate.face(-Q)] }", "face")]
    [InlineData("Region R { faces: [Plate.face(-X)]; feature: Plate.Pin }", "fields")]
    [InlineData("Region R { }", "fields")]
    [InlineData("Region R { faces: [Plate.face(-X)]; note: 1mm }", "fields")]
    [InlineData("Region R { faces: [S] } Region S { faces: [R] }", "cycle")]
    [InlineData("Region R { faces: [Plate.face(-X)] } Region R { faces: [Plate.face(+X)] }", "duplicate")]
    [InlineData("Region Plate { faces: [Plate.face(-X)] }", "duplicate")]
    [InlineData("Region R { faces: [Plate.face(-X), Plate.face(+X)] } Pmi { Datum A { target: R } }", "target-multiple")]
    public void InvalidRegionsRejectWhereTheyAreWritten(string members, string code)
    {
        var result = FirmamentV2Parser.Parse(Plate(members));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.SyntaxDiagnostics, d => d.Code == "firmament-region-" + code && d.SourceSpan is not null);
    }
}
