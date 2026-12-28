using System.Globalization;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Drafting;
using Aetheris.Kernel.Firmament.FirmamentV2;
using static Aetheris.Kernel.Firmament.Tests.DraftingSketchpad;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>The bearing plate was written by ezdxf, not by us. The small files here are typed from the DXF Reference.</summary>
[Trait("Suite", "Drawing")]
public sealed class DxfTests
{
    private static readonly string Folder = Path.GetDirectoryName(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Profiles/bearing-plate.dxf"))!;
    private static string Plate => File.ReadAllText(Path.Combine(Folder, "bearing-plate.dxf"));
    private const double Area = 160 * 100 - 50 * 40 - 3 * (100 - 25 * Math.PI) - (16 * 12 + 64 * Math.PI) - 4 * 20.25 * Math.PI - 256 * Math.PI;

    /// <summary>A file from its entities, each a type followed by code=value pairs.</summary>
    private static string Dxf(int units, params string[] entities) => Text("0=SECTION 2=HEADER 9=$INSUNITS 70=" + units + " 0=ENDSEC 0=SECTION 2=ENTITIES " + string.Join(" ", entities.Select(e => "0=" + e)) + " 0=ENDSEC 0=EOF");
    private static string Text(string pairs) => string.Concat(pairs.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)).Select(p => $"  {p[0]}\r\n{p[1].Replace('_', ' ')}\r\n"));
    private const string Square = "LWPOLYLINE 5=A 8=CUT 90=4 70=1 10=0 20=0 10=20 20=0 10=20 20=10 10=0 20=10";

    private static FirmamentStepExportResult Extruded(string dxf, string fields = "", string statement = "Extrude B { profile: O; from: 0mm; to: 10mm }")
    {
        var built = Try(dxf, fields, statement); Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message))); return built.Value;
    }
    private static Kernel.Core.Results.KernelResult<FirmamentStepExportResult> Try(string dxf, string fields = "", string statement = "Extrude B { profile: O; from: 0mm; to: 10mm }") =>
        FirmamentBuildAndExport.CompileSource($"Model P {{\n    units: mm\n    Profile O = Dxf {{ file: \"a.dxf\"; {fields} }}\n    {statement}\n}}\n", null, new Dictionary<string, string> { ["a.dxf"] = dxf });
    private static (double, double, double, double) Box(FirmamentStepExportResult part)
    {
        var p = part.RuntimeBody!.Topology.Vertices.Select(v => part.RuntimeBody.TryGetVertexPoint(v.Id, out var at) ? at : default).ToArray();
        return (Math.Round(p.Min(v => v.X), 6), Math.Round(p.Min(v => v.Y), 6), Math.Round(p.Max(v => v.X), 6), Math.Round(p.Max(v => v.Y), 6));
    }

    [Fact]
    public void ADrawingFromAnotherProgramBecomesItsParametricPart()
    {
        var read = DxfReader.Read(Plate); Assert.Null(read.Problem); Assert.Equal(1, read.Unit);
        var part = DraftedPart.Build(read.Sheet!, new("plate", 14, 'm', 'A'));
        Assert.Equal(14 * Area, Volume(part), 6);
        Assert.DoesNotContain(part.Draft.Findings, f => f.Kind == FindingKind.NotDimensioned);
        var source = part.Draft.Source!;
        // From the style's own fields, from an override, from limits, and typed in the text.
        foreach (var line in new[] { "width: Length = 160mm tol 0.2mm", "leftToHole5: Length = 55mm tol 0.05mm", "hole5Diameter: Length = 32mm tol +0.025mm -0mm", "hole1ToHole4: Length = 70mm tol 0.1mm",
            "Location Hole1ToHole2 { origin: Hole1 to: Hole2 along: X dimension: hole1ToHole2 }", "Location LeftToHole5 { origin: face(-X) to: Hole5 dimension: leftToHole5 }",
            "Position Position { target: [Hole1, Hole2, Hole3, Hole4] tolerance: 0.1mm zone: Cylindrical datumRefs: [A, B, C] modifiers: [MaximumMaterial] }",
            "Dimension SlotRadius { target: [Outline.Window1Arc1.Radius, Outline.Window1Arc3.Radius] }" }) Assert.Contains(line, source);
        Assert.Equal(14 * (Area + 20 * 60), Volume(source.Replace("Family<>", "Family<width: 180mm tol 0.2mm>").Replace("side4ToRight: Length = 50mm", "side4ToRight: Length = 70mm")), 6);
    }

    [Fact]
    public void AnInlineProfileIsAnOrdinaryProfile()
    {
        var path = Path.Combine(Folder, "dxf-profile.firmament");
        var source = File.ReadAllText(path).ReplaceLineEndings("\n");
        var part = FirmamentBuildAndExport.CompileSource(source, Folder); Assert.True(part.IsSuccess);
        Assert.Equal((0d, 0d, 160d, 100d), Box(part.Value));
        Assert.True(FirmamentV2Parser.Parse(source, Folder).IsSuccess);

        // Its edges have names, so tolerances and tools can use them.
        var toleranced = source.Replace("Extrude Plate {\n        profile: Outline\n        from: 0mm\n        to: 14mm\n    }", """
            Compose Body { Base Plate { profile: Outline; from: 0mm; to: 14mm; role: Stock } }
            Pmi {
                Distance Width { between: [face(Body.Side("profile:Outline.Outer.Left")), face(Body.Side("profile:Outline.Outer.Right"))] value: 160mm tolerance: 0.2mm }
                Dimension Slot { target: [Outline.Window1Arc1.Radius, Outline.Window1Arc3.Radius] tolerance: 0.1mm }
            }
            """.ReplaceLineEndings("\n"));
        Assert.NotEqual(source, toleranced);
        var built = FirmamentBuildAndExport.CompileSource(toleranced, Folder); Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var pmi = Step242SemanticPmiInspector.Inspect(built.Value.StepText).Items;
        Assert.Equal(160, pmi.Single(i => (i.AuthoredName ?? i.Name) == "Width").Value); Assert.Equal(8, pmi.Single(i => (i.AuthoredName ?? i.Name) == "Slot").Value);
    }

    [Theory]
    [InlineData(4, "", 0, 0, 20, 10)]                              // the drawing's own zero
    [InlineData(1, "", 0, 0, 508, 254)]                            // inches, from the file
    [InlineData(0, "units: inch;", 0, 0, 508, 254)]                // inches, from the author
    [InlineData(4, "origin: [5mm, 2mm];", -5, -2, 15, 8)]
    [InlineData(1, "origin: [1in, 0in];", -25.4, 0, 482.6, 254)]
    public void ItsUnitAndItsOriginAreStated(int unit, string fields, double x0, double y0, double x1, double y1) =>
        Assert.Equal((x0, y0, x1, y1), Box(Extruded(Dxf(unit, Square), fields)));

    [Fact]
    public void LooseLinesOldPolylinesAndMirroredPlanesAreRead()
    {
        // Half a disc of R10 on a 20 x 10 box, three ways: loose, as an R12 polyline, and drawn facing down so that x runs the other way.
        string[] ways = [
            Dxf(4, "LINE 5=1 8=0 10=20 20=10 11=20 21=0", "LINE 5=2 8=0 10=0 20=0 11=20 21=0", "LINE 5=3 8=0 10=0 20=0 11=0 21=10", "ARC 5=4 8=0 10=10 20=10 40=10 50=0 51=180"),
            Text("0=SECTION 2=ENTITIES 0=POLYLINE 8=0 66=1 70=1 0=VERTEX 8=0 10=0 20=0 0=VERTEX 8=0 10=20 20=0 0=VERTEX 8=0 10=20 20=10 42=1 0=VERTEX 8=0 10=0 20=10 0=SEQEND 0=ENDSEC 0=EOF"),
            Dxf(4, "LWPOLYLINE 5=1 8=0 90=4 70=1 10=0 20=0 10=-20 20=0 10=-20 20=10 42=-1 10=0 20=10 210=0 220=0 230=-1"),
            Dxf(4, "LINE 5=1 8=0 10=20 20=10 11=20 21=0", "LINE 5=2 8=0 10=0 20=0 11=20 21=0", "LINE 5=3 8=0 10=0 20=0 11=0 21=10", "ARC 5=4 8=0 10=-10 20=10 40=10 50=0 51=180 210=0 220=0 230=-1")];
        foreach (var way in ways)
        {
            var read = DxfReader.Read(way, unit: 1); var part = DraftedPart.Build(read.Sheet!, new("p", 1));
            Assert.Equal(200 + 50 * Math.PI, Volume(part), 6);
        }
    }

    [Fact]
    public void WhatIsNotDrawnIsNotRead()
    {
        // Paper space, an invisible line, a frozen layer, a centre line and a note.
        var layers = "0=SECTION 2=TABLES 0=TABLE 2=LAYER 0=LAYER 2=OFF 70=1 62=7 6=Continuous 0=LAYER 2=AXES 70=0 62=7 6=CENTER2 0=ENDTAB 0=ENDSEC ";
        var file = Text(layers + "0=SECTION 2=ENTITIES 0=" + Square + " 0=LINE 8=CUT 67=1 10=0 20=0 11=5 21=5 0=LINE 8=CUT 60=1 10=0 20=0 11=5 21=5 0=LINE 8=OFF 10=0 20=0 11=5 21=5 0=LINE 8=AXES 10=0 20=5 11=20 21=5 0=TEXT 8=CUT 10=1 20=1 1=PLATE 0=ENDSEC 0=EOF");
        Assert.Equal((0d, 0d, 20d, 10d), Box(Extruded(file, "units: mm;")));
    }

    public static TheoryData<string, string, string> Refusals => new()
    {
        { "AutoCAD Binary DXF\r\n\u001a", "", "binary DXF" },
        { "AC1032", "", "DWG" },
        { "hello", "", "not a DXF file" },
        { Dxf(0, Square), "", "does not state its unit. Add units: mm or units: inch" },
        { Dxf(4, Square), "units: inch;", "states another unit itself" },
        { Dxf(4, Square), "layer: \"HOLES\";", "nothing to read on layer 'HOLES'. The drawing uses 'CUT'" },
        { Dxf(4, "LINE 5=1 8=0 10=0 20=0 11=20 21=0", "LINE 5=2 8=0 10=20 20=0 11=20 21=9", "LINE 5=3 8=0 10=0 20=0.5 11=20 21=9"), "", "open at (0, 0); the nearest loose end is 0.5 mm away" },
        { Dxf(4, Square, "CIRCLE 5=B 8=NOTES 10=100 20=0 40=5"), "", "2 separate outlines are drawn here. Take one view of one part. Or name its layer." },
        { Dxf(4, Square, "SPLINE 5=B 8=CUT 70=8"), "", "A spline cannot be read as part of an outline yet" },
        { Dxf(4, Square, "INSERT 5=B 8=CUT 2=HOLE 10=5 20=5"), "", "A block is not read. Explode it" },
        { Dxf(4, Square, "LINE 5=B 8=CUT 6=HIDDEN 10=0 20=0 11=5 21=5"), "", "1 HIDDEN object is not part of the outline. Name the layer" },
        { Dxf(4, Square, "LINE 5=B 8=CUT 10=0 20=0 30=0 11=5 21=5 31=3"), "", "A tilted line" },
        { Dxf(4, Square), "sha256: \"00\";", "Its sha256 is " },
        { Dxf(4, Square), "scale: 2;", "takes file, layer, units, origin and sha256" },
        { Dxf(4, Square), "file: \"b.dxf\";", "file is given twice" },
    };

    [Theory, MemberData(nameof(Refusals))]
    public void WhatCannotBeReadIsRefusedWithAReason(string dxf, string fields, string reason)
    {
        var built = Try(dxf, fields); Assert.False(built.IsSuccess);
        var said = Assert.Single(built.Diagnostics, d => d.Message.Contains(reason)); Assert.StartsWith(DxfProfiles.Code, said.Message);
        Assert.NotNull(said.OriginalSourceSpan);
    }

    [Fact]
    public void AMistakeElsewhereIsReportedWhereItWasWritten()
    {
        var source = "Model P {\n    units: mm\n    Profile O = Dxf { file: \"a.dxf\" }\n    Extrude B { profile: O; from: 0mm; to: 10mm; colour: 3 }\n}\n";
        var files = new Dictionary<string, string> { ["a.dxf"] = Dxf(4, Square) };
        var said = FirmamentBuildAndExport.CompileSource(source, null, files).Diagnostics.First(d => d.Message.Contains("colour"));
        var shown = FirmamentBuildAdmissionValidation.Present(said, "p.firmament", source);
        Assert.Equal((4, source.Split('\n')[3].IndexOf("colour", StringComparison.Ordinal) + 1), (shown.Line, shown.Column));
        // An editor finds the source of anything built after the drawn Profile, though the compiler read a longer text.
        var read = DxfProfiles.Latest(source)!.Source; Assert.True(read.Length > source.Length);
        var place = FirmamentV2.Syntax.FirmamentSourceLowering.Authored(source, new(read.IndexOf("Extrude B", StringComparison.Ordinal), 9));
        Assert.Equal("Extrude B", source.Substring(place.Start, place.Length));
        Assert.Contains("next to this source", Assert.Single(FirmamentV2Parser.Parse(source, null, null, null, new Dictionary<string, string>()).SyntaxDiagnostics).Message);
    }

    [Fact]
    public void AnAssemblyReadsADrawingBesideThePartThatNamesIt()
    {
        var files = new Dictionary<string, string>
        {
            ["rack.firmasm"] = """
                Inventory Record Parts { plate: Part = Firmament("parts/plate").Plate }
                Assembly Rack {
                  <Assembly Rack>
                    <Part Lower = Parts.plate></Part>
                    <Part Upper = Parts.plate> Placement { from: Origin; to: World; translateLocal: [0mm, 0mm, 30mm]; } </Part>
                  </Assembly>
                  anchor: Rack.Lower;
                }
                """,
            ["parts/plate.firmament"] = "Model Plate {\n    units: mm\n    Profile O = Dxf { file: \"a.dxf\" }\n    Extrude B { profile: O; from: 0mm; to: 10mm }\n}\n",
            ["parts/a.dxf"] = Dxf(4, Square),
        };
        var good = Modules.FirmamentModuleGraph.Load(files["rack.firmasm"], "rack.firmasm", new Kernel.Firmament.Assembly.FirmamentProjectSnapshot("rack.firmasm", files));
        Assert.Empty(good.Diagnostics);
        files.Remove("parts/a.dxf");
        var bad = Modules.FirmamentModuleGraph.Load(files["rack.firmasm"], "rack.firmasm", new Kernel.Firmament.Assembly.FirmamentProjectSnapshot("rack.firmasm", files));
        Assert.Equal((DxfProfiles.Code, "parts/plate.firmament"), (Assert.Single(bad.Diagnostics).Code, bad.Diagnostics[0].SourceSpan!.Source));
    }

    [Fact]
    public void AChangedFileIsReadAgain()
    {
        var folder = Directory.CreateTempSubdirectory("dxf"); var file = Path.Combine(folder.FullName, "a.dxf");
        try
        {
            const string source = "Model P {\n    units: mm\n    Profile O = Dxf { file: \"a.dxf\" }\n    Extrude B { profile: O; from: 0mm; to: 10mm }\n}\n";
            File.WriteAllText(file, Dxf(4, Square)); var before = FirmamentBuildAndExport.CompileSource(source, folder.FullName).Value;
            File.WriteAllText(file, Dxf(4, Square.Replace("10=20", "10=30"))); var after = FirmamentBuildAndExport.CompileSource(source, folder.FullName).Value;
            Assert.Equal((20d, 30d), (Box(before).Item3, Box(after).Item3));
        }
        finally { folder.Delete(true); }
    }

    /// <summary>A line and its round are tangent where they join, and rounding gives them a second crossing 1e-6 mm away.</summary>
    [Theory]
    [InlineData(1.1916, 2.858655), InlineData(0.779, 5.1), InlineData(37.31, 3), InlineData(44.66, 2.51), InlineData(201.7, 7.77)]
    public void RoundedCornersComposeAtAnyAngle(double degrees, double r)
    {
        var (s, c) = Math.SinCos(degrees * Math.PI / 180); string N(double v) => v.ToString("R", CultureInfo.InvariantCulture); var k = N(Math.Tan(Math.PI / 8));
        string At(double x, double y, string bulge = "") => $"10={N(x * c - y * s)} 20={N(x * s + y * c)}{(bulge.Length > 0 ? " 42=" + bulge : "")}";
        var file = Dxf(4, "LWPOLYLINE 5=1 8=0 90=8 70=1 " + string.Join(" ", At(r, 0), At(200 - r, 0, k), At(200, r), At(200, 150 - r, k), At(200 - r, 150), At(r, 150, k), At(0, 150 - r), At(0, r, k)), $"CIRCLE 5=2 8=0 10={N(100 * c - 70 * s)} 20={N(100 * s + 70 * c)} 40=12");
        var part = DraftedPart.Build(DxfReader.Read(file).Sheet!, new("p", 1));
        Assert.Equal(30000 - (4 - Math.PI) * r * r - 144 * Math.PI, Volume(part), 6);
    }
}
