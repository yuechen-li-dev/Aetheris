using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>A part states where its members are, as construction geometry, and is held to it.</summary>
[Trait("Suite", "Import")]
public sealed class PartLayoutTests
{
    private static readonly string Folder = Path.Combine(Root(), "fixtures", "Canonical", "DeclaredParts");
    private static readonly string Layouts = Read("housing-layout.firmasm"), Any = Read("any-housing.firmasm");
    private static string Read(string name) => File.ReadAllText(Path.Combine(Folder, name)).Replace("\r", "");
    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Aetheris.slnx"))) at = at.Parent;
        return at.FullName;
    }
    private static AssemblyM1CompilationResult Build(string source, params (string Path, string Text)[] more)
    {
        var files = Directory.EnumerateFiles(Path.Combine(Folder, "parts"), "*", SearchOption.AllDirectories)
            .ToDictionary(p => Path.GetRelativePath(Folder, p).Replace('\\', '/'), p => File.ReadAllText(p).Replace("\r", ""));
        files["use.firmasm"] = source;
        foreach (var (path, text) in more) files[path] = text;
        return new AssemblyM1Pipeline().CompileProject(new("use.firmasm", files));
    }
    private static string Accepted(AssemblyM1CompilationResult result)
    {
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var step = AssemblyIrAp242Exporter.Export(result);
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(d => d.Message)));
        return step.Value;
    }
    private static AssemblyDiagnostic Refused(string source, string code, params (string, string)[] more)
    {
        var result = Build(source, more);
        Assert.False(result.IsSuccess);
        var found = Assert.Single(result.Diagnostics);
        Assert.Equal(code, found.Code);
        Assert.NotNull(found.SourceSpan);
        return found;
    }
    private static string Changed(string from, string to, string? source = null)
    {
        source ??= Layouts;
        Assert.Equal(2, source.Split(from).Length);
        return source.Replace(from, to);
    }
    private static string WithoutBought(string source)
    {
        var from = source.IndexOf("// A STEP file", StringComparison.Ordinal);
        return source.Remove(from, source.IndexOf("Template<D: Length, L", StringComparison.Ordinal) - from);
    }
    /// <summary>The fixture with only one of its three housings in use.</summary>
    private static string Only(string housing, string? source = null)
    {
        source ??= Layouts;
        return source[..source.IndexOf("Assembly Drives {", StringComparison.Ordinal)]
            + $"Assembly Drives {{ <Assembly Drives> <Assembly One = DriveUnit<H: {housing}>> Placement {{ from: Origin; to: World; }} </Assembly> </Assembly> anchor: Drives; }}";
    }

    [Fact]
    public void AUnitIsBuiltFromTheLayoutThatEachHousingStates()
    {
        var step = Accepted(Build(Layouts));
        foreach (var name in new[] { "Shaft<D: 23.96mm, L: 60mm>", "Shaft<D: 27.96mm, L: 70mm>", "Shaft<D: 29.96mm, L: 60mm>",
            "Floor<across: 74mm, along: 40mm, height: 40mm>", "Floor<across: 90mm, along: 50mm, height: 50mm>", "Floor<across: 80mm, along: 40mm, height: 40mm>" })
            Assert.Contains($",'{name}',", step);
    }

    [Theory]
    [InlineData("Bought", "across: 80mm", "across: 76mm", "Bolts has nothing at A (-38, -20), B (38, -20), C (38, 20), D (-38, 20); Bolts has 4 at ")]
    [InlineData("Bought", "<bore: 30mm", "<bore: 31mm", "Bore is 30 mm in diameter, not 31 mm.")]
    [InlineData("Bought", "Face: Face(\"#392\")", "Face: Face(\"base.top\")", "Foot is 28 mm short of its plane.")]
    [InlineData("Pedestal<bore: 24mm>", "<bore: bore, height: 40mm", "<bore: bore, height: 42mm", "Pedestal<bore: 24mm, wall: 7mm> is not the HousingLayout<bore: 24mm, height: 42mm, across: 74mm, along: 40mm> it says it is: Foot is 2 mm short of its plane.")]
    [InlineData("BlockHousing<bore: 28mm>", "BoltB { center: [45mm", "BoltB { center: [47mm", "Bolts has nothing at B (45, -25); Bolts has 1 at (47, -25), where the layout has none.")]
    [InlineData("BlockHousing<bore: 28mm>", "        Loop D { BoltD |> TraceLoop }\n", "", "Bolts has nothing at D (-45, 25).")]
    [InlineData("BlockHousing<bore: 28mm>", "Region Foot { faces: [Body.face(-Z)] }", "Region Foot { faces: [Body.face(+Z)] }", "Foot faces the other way.")]
    [InlineData("BlockHousing<bore: 28mm>", "Circle2 Hole { center: [0mm", "Circle2 Hole { center: [0.01mm", "Bore is at (0.01, 0), not (0, 0).")]
    [InlineData("BlockHousing<bore: 28mm>", "Frame = [0mm,0mm,50mm] x [1,0,0] y [0,1,0]", "Frame = [0mm,0mm,50mm] x [0,1,0] y [-1,0,0]", "Bolts has 4 at ")]
    [InlineData("BlockHousing<bore: 28mm>", "        D: Point2(-across / 2, along / 2)\n", "", "Bolts also has 1 at (-45, 25), where the layout has none.", false)]
    public void AHousingThatIsNotWhereItSaysIsRefusedByFaceAndPlace(string housing, string from, string to, string message, bool alone = true)
    {
        var source = Changed(from, to);
        // Dropping a point from the layout, or a loop with its Region, touches more than one place.
        if (from.Contains("Loop D")) source = source.Replace(", Body.Side(\"profile:Section.D.BoltD_Curve\")", "").Replace("        Loop D { TapD |> TraceLoop }\n", "");
        if (!alone) source = WithoutBought(source);
        Assert.Contains(message, Refused(Only(housing, source), "firmament-layout-mismatch").Message);
    }

    [Fact]
    public void ADownwardPlaneIsDrawnOnFromBelow()
    {
        // Seen from outside, x runs the other way: the bolt at x = +47 on the part is at x = -47 on Foot.
        var source = WithoutBought(Changed("        On: Face\n", "        On: Foot\n", Changed("BoltB { center: [45mm", "BoltB { center: [47mm")));
        Accepted(Build(Only("BlockHousing<bore: 28mm>", Changed("A: Point2(-across / 2,", "A: Point2(-across / 2 - 2mm,", source))));
        Refused(Only("BlockHousing<bore: 28mm>", Changed("B: Point2(across / 2,", "B: Point2(across / 2 + 2mm,", source)), "firmament-layout-mismatch");
    }

    [Fact]
    public void APartIsHeldToItsLayoutWithoutAnyUnitAskingForIt()
    {
        var bad = Changed("BoltB { center: [45mm", "BoltB { center: [47mm");
        var alone = bad[..bad.IndexOf("Template<type H", StringComparison.Ordinal)]
            + "Assembly Use { <Assembly Use> <Part One = BlockHousing<bore: 28mm>> Placement { from: Origin; to: World; } </Part> </Assembly> anchor: Use; }";
        Assert.Contains("Bolts has nothing at", Assert.Single(Build(alone).Diagnostics).Message);
        Accepted(Build(alone.Replace("[47mm", "[45mm")));
    }

    [Theory]
    [InlineData("Declare Bought: HousingLayout<bore: 30mm, height: 40mm, across: 80mm, along: 40mm>", "Declare Bought: BearingHousing", "firmament-part-argument-layout-missing", "Bought does not say that it is laid out as HousingLayout.")]
    [InlineData("height: 40mm, across: 80mm", "across: 80mm", "firmament-layout-argument", "HousingLayout needs height: Length.")]
    [InlineData("height: 40mm, across: 80mm", "height: 40deg, across: 80mm", "firmament-layout-argument", "height is 40deg")]
    [InlineData("H.height + 20mm", "H.depth + 20mm", "firmament-part-argument-member-unknown", "bore, height, across, along of HousingLayout")]
    [InlineData("    Circle2 Bore {", "    Circle2 Oil { On: Face; Center: [0mm, 0mm]; Diameter: 3mm }\n    Circle2 Bore {", "firmament-layout-invalid", "Oil is not a member of its Concept")]
    [InlineData("    Circle2 Bore {", "    Distance Reach { from: Face; to: Foot }\n    Circle2 Bore {", "firmament-layout-invalid", "holds Plane, DatumFrame, Circle2 and Points<Point2>")]
    [InlineData("    DatumFrame Mount { On: Face; At: [0mm, 0mm]; X: [1, 0] }\n", "", "firmament-layout-invalid", "exactly one DatumFrame")]
    [InlineData("Diameter: bore }", "Diameter: bored }", "firmament-layout-invalid", "Bore.Diameter needs a length known here")]
    [InlineData("Circle2 Bore { On: Face;", "Circle2 Bore { On: Wall;", "firmament-layout-invalid", "Bore.On must name a Plane drawn above it")]
    [InlineData("C: Point2(across / 2, along / 2)", "C: Point2(across / 2, -along / 2)", "firmament-layout-invalid", "two points of Bolts are in one place")]
    [InlineData("Concept Struct HousingLayout: BearingHousing", "Concept Struct HousingLayout: Unknown", "firmament-declare-contract-unknown", "Unknown")]
    public void ALayoutIsChecked(string from, string to, string code, string message) =>
        Assert.Contains(message, Refused(Only("Bought", Changed(from, to)), code).Message);

    [Fact]
    public void AMemberThatTheLayoutLeavesOutIsAskedForButNotPlaced()
    {
        var a = Layouts.IndexOf("    Points<Point2> Bolts {", StringComparison.Ordinal); var b = Layouts.IndexOf("    }\n", a, StringComparison.Ordinal) + 6;
        var loose = Changed("BoltB { center: [45mm", "BoltB { center: [47mm", Layouts.Remove(a, b - a));
        Accepted(Build(Only("BlockHousing<bore: 28mm>", loose)));
        Assert.Contains("requires Bolts: Cylinder[]", Refused(Only("Bought", loose.Replace("    Bolts: Face(\"bolts.wall\")\n    Mount: DatumFrame { axis: Bore; at: Face }\n}\n\nTemplate<D", "    Mount: DatumFrame { axis: Bore; at: Face }\n}\n\nTemplate<D")), "firmament-declare-contract-member-missing").Message);
    }

    [Fact]
    public void AUnitAndItsPartMayHaveTheirOwnCopiesOfOneLayout()
    {
        const string use = """
            Inventory Record Lib { drive: Subassembly = Firmament("units").DriveUnit
                                   housing: Part = Firmament("housing").Cast }
            Assembly Use { <Assembly Use> <Assembly One = Lib.drive<H: Lib.housing>> Placement { from: Origin; to: World; } </Assembly> </Assembly> anchor: Use; }
            """;
        var housing = Layouts[..Layouts.IndexOf("// Built by ShapeKit", StringComparison.Ordinal)] + Layouts[Layouts.IndexOf("Template<bore: Length>\nStruct BlockHousing", StringComparison.Ordinal)..Layouts.IndexOf("// A STEP file", StringComparison.Ordinal)]
            .Replace("Template<bore: Length>\nStruct BlockHousing: HousingLayout<bore: bore", "Struct Cast: HousingLayout<bore: 26mm").Replace("bore / 2", "13mm");
        // Written differently, drawn the same.
        housing = housing.Replace("A: Point2(-across / 2, -along / 2)", "A: Point2(-0.5 * across, along * -0.5)");
        var step = Accepted(Build(use, ("units.firmasm", Layouts), ("housing.firmament", housing)));
        Assert.Contains(",'Shaft<D: 25.96mm, L: 70mm>',", step);

        var other = housing.Replace("Diameter: bore }", "Diameter: bore + 0 * height }").Replace("X: [1, 0]", "X: [0, 1]").Replace("x [1,0,0] y [0,1,0]", "x [0,1,0] y [-1,0,0]");
        Assert.Contains(Build(use, ("units.firmasm", Layouts), ("housing.firmament", other)).Diagnostics, d => d.Code == "firmament-part-argument-layout-differs");
    }

    [Fact]
    public void APartFileThatStatesALayoutIsNotBuiltUnchecked()
    {
        var part = Layouts[..Layouts.IndexOf("// Built by ShapeKit", StringComparison.Ordinal)]
            + "Struct Rod: HousingLayout<bore: 30mm, height: 40mm, across: 80mm, along: 40mm> { Circle2 O { center: [0mm, 0mm]; radius: 5mm } Profile S { Loop Outer { O |> TraceLoop } } Extrude Body { profile: S; from: 0mm; to: 5mm } }";
        var built = FirmamentBuildAndExport.CompileSource(part, Folder);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains("Rod: a stated part layout is checked where an assembly uses the part"));
    }

    // Members come from every Concept that a Concept is composed of.
    [Fact]
    public void AComposedConceptAsksForTheMembersItInherits()
    {
        const string plain = "Concept BearingHousing { Bore: Cylinder; Face: Plane; Mount: DatumFrame }";
        const string composed = "Concept Bored { Bore: Cylinder }\nConcept Faced { Face: Plane; Mount: DatumFrame }\nConcept BearingHousing: Bored && Faced { }";
        Accepted(Build(Changed(plain, composed, Any)));
        var lacking = Changed(plain, composed, Any).Replace("Region Bore { faces: [Body.Side(\"profile:Section.Inner.Hole_Curve\")] }", "").Replace("        Region Bore;\n", "");
        Assert.Contains("RoundHousing<bore: 28mm> does not satisfy BearingHousing: it publishes no Bore: Cylinder.",
            Assert.Single(Build(lacking).Diagnostics, d => d.Code == "firmament-part-argument-unsatisfied").Message);
        var cyclic = Changed(plain, "Concept Bored: BearingHousing { Bore: Cylinder }\nConcept BearingHousing: Bored { Face: Plane; Mount: DatumFrame }", Any);
        Assert.Contains(Build(cyclic).Diagnostics, d => d.Message.Contains("Cyclic"));
    }

    [Fact]
    public void TheEditorAcceptsTheLayoutDocument()
    {
        var path = Path.Combine(Folder, "housing-layout.firmasm");
        var errors = FirmamentV2.FirmamentLanguageAnalysisService.Analyze(File.ReadAllText(path), path, "1").Diagnostics.Where(d => d.Severity.ToString().Equals("error", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(errors.Select(d => d.Code + ": " + d.Message));
    }
}
