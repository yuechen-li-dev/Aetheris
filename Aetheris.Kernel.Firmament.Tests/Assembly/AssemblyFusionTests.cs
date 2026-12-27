using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>Whole parts fused into one physical piece may share any amount of space; what they share has one owner.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblyFusionTests
{
    private const string Parts = """
        Template<R: Length, H: Length> Struct Rod {
            Circle2 Outline { center: [0mm,0mm]; radius: R }
            Profile P { Loop Outer { Outline |> TraceLoop } }
            Extrude Body { profile: P; from: 0mm; to: H }
            Region Top { faces: [Body.face(+Z)] }
            expose {
                Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; }
                Region Top;
            }
        }
        Template<S: Length> Struct Cube {
            Box Body { size: [S, S, S] }
            expose { Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }

        """;

    // Three rods in a row, 20 mm in radius, and each 5 mm (or as told) from the last.
    private static string Row(string contacts, string b = "5mm", string c = "10mm", string part = "Rod<R:20mm, H:30mm>") => Parts + $$"""
        Assembly Row {
            <Assembly Row>
                <Part A = {{part}}> Placement { from: Foot.Frame; to: World; } </Part>
                <Part B = {{part}}> Placement { from: Foot.Frame; to: World; translateLocal: [{{b}}, 0mm, 0mm]; } </Part>
                <Part C = {{part}}> Placement { from: Foot.Frame; to: World; translateLocal: [{{c}}, 0mm, 0mm]; } </Part>
            </Assembly>
            anchor: Row;
            {{contacts}}
        }
        """;

    private static AssemblyM1CompilationResult Compile(string source) => new AssemblyM1Pipeline().Compile(source);
    private static AssemblyM1CompilationResult Good(string source)
    {
        var built = Compile(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        return built;
    }
    private static bool Overlaps(AssemblyM1CompilationResult built) => built.Diagnostics.Any(d => d.Code is "assembly-solid-overlap" or "assembly-solid-volume-interference");

    [Theory]
    [InlineData("Interface<Contact> Piece { a: A; b: [B, C]; kind: Fused }", 2)]
    [InlineData("Interface<Contact> One { a: Row.A; b: Row.B; kind: Fused }\nInterface<Contact> Two { a: B; b: C; kind: Fused }", 2)] // A and C share space by way of B
    public void OnePieceMayRunIntoItself(string contacts, int count)
    {
        var built = Good(Row(contacts));
        Assert.False(Overlaps(built));
        Assert.Equal(count, built.Ir!.Contacts.Count);
        Assert.All(built.Ir.Contacts, c => Assert.True(c.Kind == AssemblyContactKind.Fused && c.Status == AssemblyContactStatus.Interference && c.Fused!.DepthMm > 0));
        Assert.Equal("Row.A", built.Ir.Contacts[0].Fused!.Owner); // unstated, the first named part keeps it
    }

    [Fact]
    public void OnlyTheNamedPartsAreExempt() =>
        Assert.Contains("'Row.C'", Assert.Single(Compile(Row("Interface<Contact> Piece { a: A; b: B; kind: Fused }")).Diagnostics, d => d.Code == "assembly-solid-overlap").Message, StringComparison.Ordinal);

    [Fact]
    public void FlatPartsAreNoException() // their overlap has a proof and an error of its own
    {
        Assert.False(Compile(Row("", c: "100mm", part: "Cube<S:20mm>")).IsSuccess);
        Assert.False(Overlaps(Good(Row("Interface<Contact> Piece { a: A; b: B; kind: Fused }", c: "100mm", part: "Cube<S:20mm>"))));
    }

    [Fact]
    public void PartsThatOnlyTouchShareNothing()
    {
        var contact = Assert.Single(Good(Row("Interface<Contact> Piece { a: A; b: B; kind: Fused }", b: "20mm", c: "100mm", part: "Cube<S:20mm>")).Ir!.Contacts);
        Assert.Equal((AssemblyContactStatus.Touching, null, null), (contact.Status, contact.Fused!.DepthMm, contact.Fused.Owner));
        Assert.Equal(400, contact.AreaMm2, 1e-6);
    }

    [Fact]
    public void ThePrimaryKeepsTheSharedMetal() =>
        Assert.Equal("Row.B", Assert.Single(Good(Row("Interface<Contact> Piece { a: A; b: B; kind: Fused; primary: B }", c: "100mm")).Ir!.Contacts).Fused!.Owner);

    [Fact]
    public void TwoMaterialsMustSayWhichFillsTheSharedSpace()
    {
        string Source(string primary) => """
            Appearance Dull { color: [0.5,0.5,0.5]; metallic: 0; roughness: 0.5; }
            Material Maple { identity: "maple"; appearance: Dull; }
            Material Mahogany { identity: "mahogany"; appearance: Dull; }

            """ + Row("Interface<Contact> Glue { a: A; b: B; kind: Fused" + primary + " }", c: "100mm")
            .Replace("<Part A = Rod<R:20mm, H:30mm>>", "<Part A = Rod<R:20mm, H:30mm>> Material: Maple;").Replace("<Part B = Rod<R:20mm, H:30mm>>", "<Part B = Rod<R:20mm, H:30mm>> Material: Mahogany;");
        var error = Assert.Single(Compile(Source("")).Diagnostics, d => d.Code == "assembly-contact-primary-required");
        Assert.Contains("Contact 'Glue' must say which material fills it, as primary: A.", error.Message, StringComparison.Ordinal);
        Assert.Equal("Row.B", Assert.Single(Good(Source("; primary: B")).Ir!.Contacts).Fused!.Owner);
    }

    [Theory]
    [InlineData("Interface<Contact> P { a: A; b: C; kind: Fused }", "not-touching", "60 mm apart")]
    [InlineData("Interface<Contact> P { a: A; b: [B, C]; kind: Fused }", "not-touching", "'Row.C' does not meet 'Row.A'")]
    [InlineData("Interface<Contact> P { a: A; b: B; kind: Fused; primary: C }", "primary-invalid", "one of the parts that it names")]
    [InlineData("Interface<Contact> P { a: A; b: B; kind: Seated; primary: A }", "primary-invalid", "only Welded and Fused take primary")]
    [InlineData("Interface<Contact> P { a: A; b: [B, C]; kind: Fused; count: 2 }", "count-invalid", "takes no count")]
    [InlineData("Interface<Contact> P { a: A; b: B.Top; kind: Fused }", "sides-differ", "the surface 'Row.B.Top'")]
    [InlineData("Interface<Contact> P { a: A; b: Row; kind: Fused }", "port-unresolved", "")]
    [InlineData("Interface<Contact> P { a: A; b: B; kind: Fused; primary: A }\nInterface<Contact> Q { a: A; b: B; kind: Fused; primary: B }", "primary-circular", "round in a circle")]
    public void AMistakeIsNamed(string contacts, string code, string says)
    {
        var built = Compile(Row(contacts, c: "100mm"));
        var error = built.Diagnostics.FirstOrDefault(d => d.Code == "assembly-contact-" + code);
        Assert.True(error is not null, string.Join("\n", built.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Contains(says, error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASubassemblyExposesThePartToFuse()
    {
        string Source(string expose, string b) => Parts + $$"""
            Subassembly Neck {
                <Assembly Neck>
                    <Part Shaft = Rod<R:20mm, H:30mm>> Placement { from: Foot.Frame; to: World; } </Part>
                    <Part Heel = Rod<R:10mm, H:30mm>> Placement { from: Foot.Frame; to: World; translateLocal: [15mm, 0mm, 0mm]; } </Part>
                </Assembly>
                Interface<Contact> Glue { a: Shaft; b: Heel; kind: Fused }
                expose { {{expose}} DatumFrame Foot = Shaft.Foot.Frame; }
            }
            Assembly Whole {
                <Assembly Whole>
                    <Part Base = Rod<R:20mm, H:30mm>> Placement { from: Foot.Frame; to: World; } </Part>
                    <Assembly N = Neck> Placement { from: Foot; to: World; translateLocal: [5mm, 0mm, 0mm]; } </Assembly>
                </Assembly>
                anchor: Whole;
                Interface<Contact> Joint { a: Base; b: {{b}}; kind: Fused }
            }
            """;
        var built = Good(Source("Part Blank = Shaft;", "N.Blank"));
        Assert.False(Overlaps(built));
        Assert.Equal(["Whole.Base|Whole.N.Shaft", "Whole.N.Shaft|Whole.N.Heel"], built.Ir!.Contacts.Select(c => c.APort + "|" + c.BPort));
        Assert.Contains(Compile(Source("", "N")).Diagnostics, d => d.Code == "assembly-contact-part-required" && d.Message.Contains("expose { Part Blank", StringComparison.Ordinal));
    }

    [Fact]
    public void AnUnknownTagIsNotDropped() => Assert.Contains(
        Compile(Row("").Replace("<Part C = Rod<R:20mm, H:30mm>>", "<Body C = Rod<R:20mm, H:30mm>>").Replace("[10mm, 0mm, 0mm]; } </Part>", "[10mm, 0mm, 0mm]; } </Body>")).Diagnostics,
        d => d.Code == "assembly-tree-invalid-tag" && d.Message.StartsWith("'<Body C = ", StringComparison.Ordinal));

    [Fact]
    public void AContactReachesASubassemblyInsideASubassembly()
    {
        var built = Good(Parts + """
            Subassembly Inner {
                <Assembly Inner>
                    <Part One = Rod<R:20mm, H:30mm>> Placement { from: Foot.Frame; to: World; } </Part>
                    <Part Two = Rod<R:20mm, H:30mm>> Placement { from: Foot.Frame; to: World; translateLocal: [0mm, 0mm, 20mm]; } </Part>
                </Assembly>
                Interface<Contact> Joint { a: One; b: Two; kind: Fused }
            }
            Subassembly Outer { <Assembly Outer> <Assembly In = Inner> Placement { from: Origin; to: World; } </Assembly> </Assembly> }
            Assembly Whole { <Assembly Whole> <Assembly Out = Outer> Placement { from: Origin; to: World; } </Assembly> </Assembly> anchor: Whole; }
            """);
        Assert.Equal("Whole.Out.In.Joint", Assert.Single(built.Ir!.Contacts).Name);
    }
}
