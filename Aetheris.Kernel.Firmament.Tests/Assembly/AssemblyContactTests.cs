using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary><c>Interface&lt;Contact&gt;</c> and the <c>contact:</c> field of a joint: product facts, checked on the placed bodies.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblyContactTests
{
    private static readonly string HingePath = Path.Combine(FixtureRoot(), "fixtures", "Canonical", "AssemblyInterfaces", "hinge-contacts.firmament");
    private static readonly string HingeSource = File.ReadAllText(HingePath);
    private static readonly string Hinge = HingeSource.ReplaceLineEndings("\n");

    private static string FixtureRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent) if (File.Exists(Path.Combine(d.FullName, "Aetheris.slnx"))) return d.FullName;
        throw new InvalidOperationException("Repository root not found.");
    }

    private static AssemblyM1CompilationResult Compile(string source) => new AssemblyM1Pipeline().Compile(source, "contacts.firmament");
    private static AssemblyM1CompilationResult Changed(string from, string to) { Assert.Contains(from, Hinge); return Compile(Hinge.Replace(from, to)); }
    private static AssemblyM1CompilationResult Good(AssemblyM1CompilationResult r) { Assert.True(r.IsSuccess, string.Join("\n", r.Diagnostics.Select(d => d.Code + ": " + d.Message))); return r; }
    private static AssemblyDiagnostic Fails(AssemblyM1CompilationResult r, string code)
    {
        var d = r.Diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error).ToArray();
        Assert.True(d.Length == 1 && d[0].Code == "assembly-contact-" + code, string.Join("\n", d.Select(x => x.Code + ": " + x.Message)));
        return d[0];
    }

    // Blocks on a tray: enough for sets, reuse and Patterns.
    private const string Blocks = """
        Template<H: Length> Struct Block {
            Box Body { size: [10mm, 10mm, H] }
            Region Top { faces: [Body.face(+Z)] }
            Region Foot { faces: [Body.face(-Z)] }
            Region East { faces: [Body.face(+X)] }
            expose { Region Top; Region Foot; Region East; Semantic Base { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } Semantic Cap { DatumFrame Frame = [0mm,0mm,H] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }
        Template<L: Length> Struct Tray {
            Box Body { size: [L, 40mm, 5mm] }
            Region Top { faces: [Body.face(+Z)] }
            expose { Region Top; Semantic Base { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }

        """;

    private static string Tray(string extra, double second = 5) => Blocks + $$"""
        Assembly Set {
            <Assembly Set>
                <Part Tray = Tray<L:100mm>> Placement { from: Base.Frame; to: World; } </Part>
                <Part A1 = Block<H:8mm>> Placement { from: Base.Frame; to: World; translateLocal: [-20mm,0mm,5mm]; } </Part>
                <Part A2 = Block<H:8mm>> Placement { from: Base.Frame; to: World; translateLocal: [20mm,0mm,{{second.ToString(System.Globalization.CultureInfo.InvariantCulture)}}mm]; } </Part>
            </Assembly>
            anchor: Set;
            {{extra}}
        }
        """;

    [Fact]
    public void AHingeStatesItsThreeContacts()
    {
        var r = Good(new AssemblyM1Pipeline().CompileFile(HingePath));
        var c = r.Ir!.Contacts.ToDictionary(x => x.Name);
        Assert.Equal((AssemblyContactKind.Pressed, AssemblyContactStatus.Touching), (c["PressFit"].Kind, c["PressFit"].Status));
        // Cylinders are measured unrolled, so straight-ended walls are exact: 2 pi r L.
        Assert.Equal(2 * double.Pi * 5 * 12, c["PressFit"].AreaMm2, 1e-6);
        Assert.Equal(2 * double.Pi * 5 * 8, c["Swing"].AreaMm2, 1e-6);
        Assert.Equal(.2, c["Swing"].GapMm!.Value, 1e-9);
        Assert.Equal("Swing", c["Swing"].Mate);
        Assert.Equal(40 * 20 - double.Pi * 5.2 * 5.2, c["ArmOnBracket"].AreaMm2, .3);
        Assert.Null(c["ArmOnBracket"].Mate);
        Assert.All(c.Values, x => Assert.NotNull(x.SourceSpan));
        Assert.StartsWith("Interface<Contact> ArmOnBracket", HingeSource[c["ArmOnBracket"].SourceSpan!.Start..], StringComparison.Ordinal);
        Assert.Empty(AssemblyContactFinder.Find(r).Undeclared);
    }

    [Fact]
    public void AContactPlacesNothing()
    {
        var with = Good(Compile(Hinge));
        var without = Good(Compile(System.Text.RegularExpressions.Regex.Replace(Hinge, @"\n\s*(contact:|Interface<Contact>)[^\n]*", "")));
        Assert.Empty(without.Ir!.Contacts);
        Assert.Equal(without.Geometry!.Artifact.DeterministicSha256, with.Geometry!.Artifact.DeterministicSha256);
        Assert.Equal(without.Ir.Mates.Select(m => m.Name), with.Ir!.Mates.Select(m => m.Name));
        Assert.Equal(without.Ir.Joints!.Select(j => j.Name), with.Ir.Joints!.Select(j => j.Name));
        Assert.Equal(3, AssemblyContactFinder.Find(without).Undeclared.Count);
    }

    [Theory]
    [InlineData("clearance: 0.2mm", "clearance: 0.3mm", "clearance-mismatch", "0.2 mm")]
    [InlineData("; clearance: 0.2mm", "", "clearance-required", "clearance: 0.2mm")]
    [InlineData("kind: Seated", "kind: Journal; clearance: 0mm", "kind-mismatch", "cylinder in a cylinder")]
    [InlineData("a: Hinge.Arm.Underside", "a: Hinge.Arm.EyeBore", "kind-mismatch", "Cylinder and a Plane")]
    [InlineData("a: Hinge.Arm.Underside; b: Hinge.Bracket.Top", "a: Hinge.Pin.Shank; b: Hinge.Arm.EyeBore", "not-touching", "0.2 mm apart")]
    [InlineData("a: Hinge.Arm.Underside; b: Hinge.Bracket.Top; kind: Seated", "a: Hinge.Pin.Shank; b: Hinge.Arm.EyeBore; kind: Fused", "moving", "move against each other")]
    [InlineData("a: Hinge.Arm.Underside; b: Hinge.Bracket.Top; kind: Seated", "a: Hinge.Arm; b: Hinge.Bracket; kind: Fused", "moving", "one piece")]
    [InlineData("contact: Journal", "contact: Seated", "clearance-invalid", "only Journal and Guide")]
    [InlineData("contact: Pressed { a: Hinge.Pin.Shank; b: Hinge.Bracket.SeatBore; interference: 0mm..0.02mm }", "contact: Journal { a: Hinge.Pin.Shank; b: Hinge.Bracket.SeatBore }", "family-mismatch", "Seated or Pressed or Fused or Threaded")]
    [InlineData("; interference: 0mm..0.02mm", "", "interference-required", "must state the allowed interference on diameter")]
    [InlineData("a: Hinge.Arm.Underside", "a: Hinge.Arm.Hub", "port-not-region", "Expose a Region")]
    [InlineData("a: Hinge.Arm.Underside", "a: Hinge.Arm.Nowhere", "port-unresolved", "must be exposed")]
    [InlineData("a: Hinge.Arm.Underside", "a: Hinge.Bracket.SeatBore", "same-part", "same part")]
    [InlineData("kind: Seated", "kind: Glued", "kind-invalid", "Seated, Pressed, Journal, Guide, Fused")]
    [InlineData("kind: Seated", "kind: Seated; gap: 1mm", "field-unknown", "a, b, kind, count, clearance")]
    [InlineData("kind: Seated", "kind: Seated; count: 1", "count-invalid", "lists several")]
    public void AMistakeIsNamedWithWhatWasMeasured(string from, string to, string code, string says) =>
        Assert.Contains(says, Fails(Changed(from, to), code).Message, StringComparison.Ordinal);

    [Fact]
    public void ThePartMayNotDriftOffItsSeat()
    {
        // The pivot 0.05 mm higher: the arm no longer rests on the bracket. It turns about Z, so a joint relates them and
        // the seat is reported open; raise the arm on a fixed joint and it is an error.
        var open = Good(Changed("[0mm,0mm,12mm]", "[0mm,0mm,12.05mm]")).Ir!.Contacts.Single(c => c.Name == "ArmOnBracket");
        Assert.Equal((AssemblyContactStatus.Open, null, 0d), (open.Status, open.GapMm, open.AreaMm2));
        Assert.Contains("0.05 mm apart", open.Note);
        Assert.Contains("0.05 mm apart", Fails(Compile(Tray("Interface<Contact> Seat { a: Set.Tray.Top; b: Set.A2.Foot; kind: Seated }", second: 5.05)), "not-touching").Message);
    }

    [Fact]
    public void AMatesFitSuppliesTheClearance()
    {
        // Diameters 10 and 10.4: a Fit's 0.4 mm is across the diameter, the gap between the surfaces is 0.2 mm.
        var source = Hinge
            .Replace("Semantic Pivot { DatumFrame", "Semantic Pivot { Dimension Diameter = 10mm; DatumFrame")
            .Replace("Semantic Hub { DatumFrame", "Semantic Hub { Dimension Diameter = Bore; DatumFrame")
            .Replace("Assembly Hinge {\n", "Interface PinFit { Role Pin requires DimensionalCapable; Role Bore requires DimensionalCapable; Fit Pin.Diameter inside Bore.Diameter; }\nAssembly Hinge {\n")
            .Replace("\n        contact: Journal { a: Hinge.Pin.Shank; b: Hinge.Arm.EyeBore; clearance: 0.2mm }", "")
            .Replace("    // Nothing places", "    Mate Running: PinFit { Pin: Hinge.Pin.Pivot; Bore: Hinge.Arm.Hub; contact: Journal { a: Hinge.Pin.Shank; b: Hinge.Arm.EyeBore } }\n    // Nothing places");
        var contact = Good(Compile(source)).Ir!.Contacts.Single(c => c.Name == "Running");
        Assert.Equal(.2, contact.GapMm!.Value, 1e-9);
        Assert.Contains("not 0.25 mm", Fails(Compile(source.Replace("Diameter = Bore", "Diameter = 10.5mm")), "clearance-mismatch").Message);
    }

    [Fact]
    public void ASetPairsWhatTouches_AndTheCountHoldsIt()
    {
        const string set = "Interface<Contact> Feet { a: Set.Tray.Top; b: [Set.A1.Foot, Set.A2.Foot]; kind: Seated; count: COUNT }";
        var r = Good(Compile(Tray(set.Replace("COUNT", "2"))));
        Assert.Equal(["Feet[Tray.Top, A1.Foot]", "Feet[Tray.Top, A2.Foot]"], r.Ir!.Contacts.Select(c => c.Name));
        Assert.All(r.Ir.Contacts, c => Assert.Equal(100, c.AreaMm2, 1e-9));
        // A part that moved can neither drop out nor slip in.
        var moved = Fails(Compile(Tray(set.Replace("COUNT", "2"), second: 6)), "count-mismatch").Message;
        Assert.Contains("states 2 pairs; 1 touch", moved); Assert.Contains("In no pair: Set.A2.Foot", moved);
        Assert.Contains("Set.A2.Foot", Fails(Compile(Tray(set.Replace("COUNT", "1"), second: 6)), "member-unused").Message);
        Fails(Compile(Tray(set.Replace("; count: COUNT", ""))), "count-required");
        Assert.Contains("'Feet[Tray.Top, A1.Foot]' and 'Again'", Fails(Compile(Tray(set.Replace("COUNT", "2") + " Interface<Contact> Again { a: Set.A1.Foot; b: Set.Tray.Top; kind: Seated }")), "duplicate").Message);
        Fails(Compile(Tray("Interface<Contact> Same { a: Set.Tray.Top; b: Set.A1.Foot; kind: Seated } Interface<Contact> Same { a: Set.Tray.Top; b: Set.A2.Foot; kind: Seated }")), "name-duplicate");
    }

    [Fact]
    public void ReusedSubassembliesAndPatternEntriesCarryTheirContacts()
    {
        var r = Good(Compile(Blocks + """
            Linear Sites Row { keys: [L, M, R]; start: [-30mm,0mm,5mm]; step: [30mm,0mm,0mm]; }
            Subassembly Stack {
                <Assembly Stack>
                    <Part Lower = Block<H:8mm>> Placement { from: Base.Frame; to: World; } </Part>
                    <Part Upper = Block<H:4mm>> Placement { from: Base.Frame; to: Stack.Lower.Cap.Frame; } </Part>
                </Assembly>
                Interface<Contact> Bond { a: Stack.Lower.Top; b: Stack.Upper.Foot; kind: Fused }
                anchor: Stack;
                expose { DatumFrame Mount = Lower.Base.Frame; Region Foot = Lower.Foot; }
            }
            Assembly Row3 {
                <Assembly Row3>
                    <Part Tray = Tray<L:100mm>> Placement { from: Base.Frame; to: World; } </Part>
                    Pattern Posts over Row {
                        site => {
                            <Assembly S = Stack> Placement { from: Mount; to: World; translateLocal: [site.X,site.Y,site.Z]; } </Assembly>
                            Interface<Contact> Stand { a: S.Foot; b: Row3.Tray.Top; kind: Seated }
                        }
                    }
                </Assembly>
                anchor: Row3;
            }
            """));
        Assert.Equal(new[] { "L", "M", "R" }.SelectMany(k => new[] { $"Row3.Posts.{k}.S.Bond", $"Row3.Posts.{k}.Stand" }).Order(), r.Ir!.Contacts.Select(c => c.Name).Order());
        Assert.Empty(AssemblyContactFinder.Find(r).Undeclared);
    }

    [Fact]
    public void APatternedJointKeepsItsContact()
    {
        var source = Hinge.Replace("Assembly Hinge {\n    <Assembly Hinge>\n", "Linear Sites Row { keys: [L, R]; start: [0mm,0mm,0mm]; step: [0mm,50mm,0mm]; }\nAssembly Hinge {\n    <Assembly Hinge>\n    Pattern Hinges over Row { site => {\n")
            .Replace("<Part Bracket = Bracket<H:12mm>> Placement { from: Base.Frame; to: World; } </Part>", "<Part Bracket = Bracket<H:12mm>> Placement { from: Base.Frame; to: World; translateLocal: [site.X,site.Y,site.Z]; } </Part>")
            .Replace("    </Assembly>\n    anchor: Hinge;\n", "").Replace("Hinge.Bracket", "Bracket").Replace("Hinge.Pin", "Pin").Replace("Hinge.Arm", "Arm");
        source = source.TrimEnd()[..^1] + "    } }\n    </Assembly>\n    anchor: Hinge;\n}\n";
        var r = Good(Compile(source));
        Assert.Equal(6, r.Ir!.Contacts.Count);
        Assert.Contains(r.Ir.Contacts, c => c.Name == "Hinge.Hinges.R.Swing" && c.Kind == AssemblyContactKind.Journal);
        Assert.Empty(AssemblyContactFinder.Find(r).Undeclared);
    }

    [Fact]
    public void AMistakeInAReusedDefinitionIsReportedOnce()
    {
        var r = Compile(Blocks + """
            Subassembly Stack {
                <Assembly Stack> <Part Lower = Block<H:8mm>> Placement { from: Base.Frame; to: World; } </Part> </Assembly>
                Interface<Contact> Bond { a: Stack.Lower.Top; b: Stack.Upper.Foot; kind: Fused }
                anchor: Stack; expose { DatumFrame Mount = Lower.Base.Frame; }
            }
            Assembly Two { <Assembly Two> <Assembly A = Stack> Placement { from: Mount; to: World; } </Assembly> <Assembly B = Stack> Placement { from: Mount; to: World; translateLocal: [50mm,0mm,0mm]; } </Assembly> </Assembly> anchor: Two; }
            """);
        Assert.Contains("Stack.Upper.Foot", r.Diagnostics.First(d => d.Code.EndsWith("assembly-contact-port-unresolved", StringComparison.Ordinal)).Message);
        Assert.False(r.IsSuccess);
    }

    [Fact]
    public void TheFinderSeparatesTouchingFromNearAndIgnoresEdges()
    {
        // A2 stands 0.3 mm above the tray; a third block shares only an edge with A1's top.
        var r = Good(Compile(Tray("", second: 5.3).Replace("</Part>\n    </Assembly>", "</Part>\n        <Part Edge = Block<H:8mm>> Placement { from: Base.Frame; to: World; translateLocal: [-10mm,0mm,13mm]; } </Part>\n    </Assembly>")));
        var found = AssemblyContactFinder.Find(r).Contacts;
        Assert.Equal([("Set.A1", "Set.Tray", AssemblyContactStatus.Touching), ("Set.A2", "Set.Tray", AssemblyContactStatus.Clearance)], found.Select(c => (c.APath, c.BPath, c.Status)));
        Assert.Equal(SurfaceGeometryKind.Plane, found[1].Surface);
        Assert.Equal(.3, found[1].GapMm, 1e-9);
        Assert.Single(AssemblyContactFinder.Find(r, clearanceMm: 0).Contacts);
    }

    [Fact]
    public void ADraftNamesTheSurfacesAndCompilesBackClean()
    {
        var bare = System.Text.RegularExpressions.Regex.Replace(Hinge, @"\n\s*(contact:|Interface<Contact>|Region |Pmi )[^\n]*", "");
        var path = Path.Combine(Path.GetTempPath(), $"contact-draft-{Guid.NewGuid():N}.firmament");
        try
        {
            File.WriteAllText(path, bare);
            var compiled = Good(new AssemblyM1Pipeline().CompileForDraft(path));
            var draft = AssemblyContactDraft.Write(compiled, AssemblyContactFinder.Find(compiled)).ReplaceLineEndings("\n");
            Assert.Contains("Region SeatFaces { feature: Body.Seat }", draft);
            Assert.Contains("Region OutlineWall { faces: [Body.Side(\"profile:Section.Outer.Outline_Curve\")] }", draft);
            // Put each piece where its heading says, and nothing is left undeclared.
            var source = bare;
            foreach (var block in draft.Split("\n\n"))
            {
                var lines = block.Split('\n').Where(l => !System.Text.RegularExpressions.Regex.IsMatch(l, @"^// \d\.")).ToArray();
                var head = lines[0]["// ".Length..];
                if (head.StartsWith("Part ", StringComparison.Ordinal))
                {
                    var part = source.IndexOf($"Struct {head["Part ".Length..]} {{", StringComparison.Ordinal);
                    var expose = source.IndexOf("    expose {", part, StringComparison.Ordinal);
                    source = source.Insert(expose + "    expose {".Length, lines[^1]["expose {".Length..^1]).Insert(expose, string.Join("\n", lines[1..^1]) + "\n");
                }
                else source = source.TrimEnd()[..^1] + string.Join("\n", lines[1..]) + "\n}\n";
            }
            var again = Good(Compile(source));
            Assert.Equal(3, again.Ir!.Contacts.Count);
            Assert.Empty(AssemblyContactFinder.Find(again).Undeclared);
        }
        finally { File.Delete(path); }
    }
}
