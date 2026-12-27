using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary><c>Declare</c> types a part another CAD tool built and checks the built body against it.</summary>
[Trait("Suite", "Import")]
public sealed class DeclaredPartTests
{
    private static string Read(string name) => File.ReadAllText(Path.Combine(Root(), "fixtures", "Canonical", "DeclaredParts", name)).Replace("\r", "");
    private static string Root()
    {
        var at = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(at!.FullName, "Aetheris.slnx"))) at = at.Parent;
        return at.FullName;
    }
    private static readonly string Drive = Read("pedestal-drive.firmasm"), Step = Read("parts/pedestal.step"), Names = Read("parts/pedestal.faces.json"), Part = Read("parts/pedestal.part");
    private static AssemblyM1CompilationResult Build(string? source = null, string? step = null, string? names = null, string? part = null) => new AssemblyM1Pipeline().CompileProject(
        new("drive.firmasm", new Dictionary<string, string> { ["parts/pedestal.part"] = part ?? Part, ["drive.firmasm"] = source ?? Drive, ["parts/pedestal.step"] = step ?? Step, ["parts/pedestal.faces.json"] = names ?? Names }));
    private static string Accepted(AssemblyM1CompilationResult result)
    {
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var step = AssemblyIrAp242Exporter.Export(result);
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(d => d.Message)));
        return step.Value;
    }
    private static AssemblyDiagnostic Refused(AssemblyM1CompilationResult result, string code)
    {
        Assert.False(result.IsSuccess);
        var found = Assert.Single(result.Diagnostics, d => d.Code == code);
        Assert.NotNull(found.SourceSpan);
        return found;
    }

    [Fact]
    public void AForeignPartIsPlacedAndCheckedByItsOwnFaceNames()
    {
        var result = Build();
        var step = Accepted(result);
        var shaft = result.Ir!.Instances.Single(i => i.Path.ToString() == "Drive.Shaft").ResolvedTransform!.Matrix;
        Assert.Equal([0d, 0d, -25d], new[] { shaft[12], shaft[13], shaft[14] }.Select(v => double.Round(v, 9) + 0d)); // boss top 40 mm, shoulder 65 mm up the shaft
        var kinds = Step242SemanticPmiInspector.Inspect(step).Items.Select(i => i.Kind).Order(StringComparer.Ordinal);
        Assert.Equal(["Datum", "Dimension", "Position"], kinds);
    }

    [Fact]
    public void DiskAndSnapshotBuildsAgree()
    {
        var path = Path.Combine(Root(), "fixtures", "Canonical", "DeclaredParts", "pedestal-drive.firmasm");
        var disk = new AssemblyM1Pipeline().Compile(File.ReadAllText(path), path);
        Assert.Equal(Accepted(Build()).Length, Accepted(disk).Length);
    }

    [Fact]
    public void AWrongParameterMeansThePartIsStale() =>
        Assert.Contains("built with bore_d = 30mm, not 32mm", Refused(Build(Drive.Replace("bore_d: Length = 30mm", "bore_d: Length = 32mm")), "firmament-declare-param-stale").Message);

    [Fact]
    public void AChangedSourceMeansTheStepFileIsStale()
    {
        Accepted(Build(part: Part.Replace("\n", "\r\n")));
        Assert.Contains("'parts/pedestal.part' has changed", Refused(Build(part: Part.Replace("bore_d: length = 30", "bore_d: length = 32")), "firmament-declare-source-changed").Message);
        Refused(Build(names: Names.Replace("\"pedestal.part\"", "\"../pedestal.part\"")), "firmament-declare-names-invalid");
    }

    [Fact]
    public void ARequirementIsMeasuredOnTheBody()
    {
        var message = Refused(Build(Drive.Replace("Bore.Diameter == bore_d", "Bore.Diameter == bore_d + 1mm")), "firmament-declare-require-failed").Message;
        Assert.Contains("BoreSize", message); Assert.Contains("30mm against 31mm", message);
    }

    [Theory]
    [InlineData("Bore: Face(\"bore.wall\")", "Bore: Face(\"rim\")", "firmament-declare-face-unsupported", "not one plane, one cylinder")]
    [InlineData("Bore: Face(\"bore.wall\")", "Bore: Face(\"bore.wal\")", "firmament-declare-name-unknown", "bore.wall")]
    [InlineData("Seat: Datum(\"A\")", "Seat: Datum(\"B\")", "firmament-declare-annotation-missing", "no datum 'B'")]
    [InlineData("Seat: Datum(\"A\")", "", "firmament-declare-contract-member-missing", "requires Seat: Plane")]
    [InlineData("Seat: Datum(\"A\")", "Seat: Face(\"boss.sides\")", "firmament-declare-contract-mismatch", "requires Seat to be a Plane, but on this body it is a Cylinder")]
    [InlineData("Seat: Datum(\"A\")", "Seat: Datum(\"A\")\n    Rim: Face(\"base.top\")", "firmament-declare-contract-member-extra", "'Rim'")]
    [InlineData("at: Face }", "at: Bore }", "firmament-declare-frame-invalid", "a plane for at:")]
    [InlineData(": BearingHousing {", ": Housing {", "firmament-declare-contract-unknown", "Housing")]
    [InlineData("bore_d: Length = 30mm", "bored: Length = 30mm", "firmament-declare-param-unknown", "bore_d")]
    [InlineData("=> Bore.Diameter == bore_d", "=> Seat.Diameter == bore_d", "firmament-declare-require-invalid", "BoreSize")]
    [InlineData("Heads: Cylinder[]", "Heads: Cylinder", "firmament-declare-contract-mismatch", "it is a Cylinder[]")]
    [InlineData("Opens(Heads, Deck)", "Opens(Deck, Heads)", "firmament-declare-require-invalid", "a cylinder member and a plane member")]
    [InlineData("from: Step(\"parts/pedestal\")", "", "firmament-declare-source-invalid", "from: Step")]
    public void ABrokenContractIsRefusedByName(string before, string after, string code, string text)
    {
        Assert.Contains(before, Drive);
        Assert.Contains(text, Refused(Build(Drive.Replace(before, after)), code).Message);
    }

    [Fact]
    public void AFilletThatRunsThroughTheScrewSeatsIsRefused()
    {
        // A 9 mm round on the base: a valid solid, but the four M5 heads no longer enter through the flat deck.
        var (step, names) = (Data("pedestal-fillet9.step"), Data("pedestal-fillet9.faces.json"));
        var message = Refused(Build(step: step, names: names), "firmament-declare-require-failed").Message;
        Assert.Contains("HeadsSeat", message); Assert.Contains("4 of 4", message); Assert.Contains("(-40, -20,", message);
        // Without that requirement it is an ordinary part, and its foot round, cut by the big fillet, keeps its side.
        var solid = Accepted(Build(Drive.Replace(" && Opens(Heads, Deck)", ""), step, names));
        Assert.Contains(solid.Split('\n'), line => line.Contains("=ADVANCED_FACE(") && line.TrimEnd().EndsWith(".F.);")
            && solid.Contains("\n#" + line.Split(',')[^2].TrimStart('#') + "=TOROIDAL_SURFACE("));
    }

    [Fact]
    public void HolesOpenOnlyInTheFaceTheirRimIsOn() =>
        Assert.Contains("does not open there", Refused(Build(Drive.Replace("Opens(Heads, Deck)", "Opens(Heads, Face)")), "firmament-declare-require-failed").Message);

    [Fact]
    public void NamesNeverApplyToAnotherFile()
    {
        Refused(Build(step: Step.Replace("Bearing pedestal", "Bearing pedestal 2")), "firmament-declare-names-stale");
        Refused(Build(names: Names.Replace("face-names/v1", "face-names/v9")), "firmament-declare-names-invalid");
        Accepted(Build(step: Step.Replace("\n", "\r\n"))); // a checkout's line endings are not another version
    }

    [Fact]
    public void WithoutANamesFileDatumsTolerancesAndEntitiesStillWork()
    {
        var source = Drive.Replace("    Param bore_d: Length = 30mm\n", "").Replace("== bore_d", "== 30mm")
            .Replace("Face(\"bore.wall\")", "Tolerance(\"bore_square\")").Replace("Face(\"boss.top\")", "Face(\"#392\")")
            .Replace("Deck: Plane; Heads: Cylinder[]; ", "").Replace("    Deck: Face(\"base.top\")\n    Heads: Face(\"bolts.counterbore_wall\")\n", "")
            .Replace("    Require HeadsSeat => Heads.Diameter == 10mm && Opens(Heads, Deck)\n", "");
        AssemblyM1CompilationResult Plain(string text) => new AssemblyM1Pipeline().CompileProject(new("drive.firmasm", [new("drive.firmasm", text), new("parts/pedestal.step", Step)]));
        Assert.Equal(Accepted(Build()).Length, Accepted(Plain(source)).Length);
        Refused(Plain(source.Replace("Tolerance(\"bore_square\")", "Face(\"bore.wall\")")), "firmament-declare-names-missing");
    }

    [Fact]
    public void GeometryOnlyLeavesTheAnnotationsOut() => Assert.Empty(Step242SemanticPmiInspector.Inspect(
        Accepted(Build(Drive.Replace("Step(\"parts/pedestal\")", "Step(\"parts/pedestal\", geometryOnly: true)")))).Items);

    [Fact]
    public void AToleranceOnOneHoleOfAGroupIsNotOnTheOthers()
    {
        // The probe export has a tolerance on all four bolt holes and another on the third alone.
        var probe = File.ReadAllText(Path.Combine(Root(), "Aetheris.Partdown.Tests", "data", "pedestal-probe.step"));
        var faces = Step242SemanticPmiInspector.Inspect(probe).Items.Select(i => i.GeometricFaceEntityIds).ToArray();
        Assert.Contains(faces, f => f.SequenceEqual([533, 561, 582, 603]));
        Assert.Contains(faces, f => f.SequenceEqual([582]));
    }

    private static string Data(string name) => File.ReadAllText(Path.Combine(Root(), "Aetheris.Partdown.Tests", "data", name)).Replace("\r", "");
    private static readonly string Family = Read("pedestal-family.firmasm");
    private static string Member(int bore) => $"parts/pedestal.variants/bore_d={bore},boss_d={bore + 14},bolt_x={bore + 50},width={bore + 70}";
    private static Dictionary<string, string> FamilyFiles(string? source = null)
    {
        var files = new Dictionary<string, string> { ["family.firmasm"] = source ?? Family, ["parts/pedestal.part"] = Part };
        foreach (var name in new[] { 24, 30, 34 }.Select(Member)) foreach (var kind in new[] { ".step", ".faces.json" }) files[name + kind] = Read(name + kind);
        return files;
    }
    private static AssemblyM1CompilationResult BuildFamily(Dictionary<string, string> files) => new AssemblyM1Pipeline().CompileProject(new("family.firmasm", files));

    [Fact]
    public void EachSizeOfAFamilyIsAPartOfItsOwn()
    {
        var step = Accepted(BuildFamily(FamilyFiles()));
        Assert.Equal(9, Step242SemanticPmiInspector.Inspect(step).Items.Count); // each member keeps its own three
        Accepted(BuildFamily(FamilyFiles("Static small: Length = 20mm\n" + Family.Replace("bore: 24mm", "bore: small + 4mm"))));
        Assert.Contains("gap of 2.02 mm", Refused(BuildFamily(FamilyFiles(Family.Replace("33.96mm", "29.96mm"))), "assembly-contact-clearance-mismatch").Message);
    }

    [Fact]
    public void AMissingMemberIsAskedForWithItsValuesAndFaces()
    {
        var files = FamilyFiles();
        files.Remove(Member(34) + ".step");
        var project = new FirmamentProjectSnapshot("family.firmasm", files);
        var request = Assert.Single(Modules.DeclaredPartFamilies.Inspect(project).Requested);
        Assert.Equal((Member(34) + ".step", "parts/pedestal", "Pedestal<bore: 34mm, wall: 7mm>"), (request.StepFile, request.Source, request.Name));
        Assert.Equal([34d, 48d, 84d, 104d], request.Parameters.Values);
        Assert.Contains("bolts.counterbore_wall", request.Faces);
        Assert.Equal("Pedestal<bore: 34mm>", Family.Substring(Refused(BuildFamily(files), "firmament-declare-variant-missing").SourceSpan!.Start, 20));

        files = FamilyFiles();
        files["parts/pedestal.part"] += " ";
        Assert.Equal(3, Modules.DeclaredPartFamilies.Inspect(new FirmamentProjectSnapshot("family.firmasm", files)).Requested.Count);
    }

    [Fact]
    public void ARequirementOnParametersIsRefusedBeforeAnythingIsBuilt()
    {
        var project = new FirmamentProjectSnapshot("family.firmasm", FamilyFiles(Family.Replace("bore: 34mm", "bore: 34mm, wall: 5mm")));
        var (requested, diagnostics) = Modules.DeclaredPartFamilies.Inspect(project);
        Assert.Empty(requested);
        Assert.StartsWith("Pedestal<bore: 34mm, wall: 5mm>: Require Wall does not hold", Assert.Single(diagnostics).Message);
    }

    [Fact]
    public void OneSizeOfAFamilyCanBeAWrongPart()
    {
        // At 36 mm the foot round of the boss reaches the bolt heads. The solid is valid.
        var files = FamilyFiles(Family.Replace("boss_d + 36mm", "60mm").Replace("width: Length = bolt_x + 20mm", "bolt_y: Length = 30mm").Replace("bore: 34mm", "bore: 36mm").Replace("33.96", "35.96"));
        foreach (var kind in new[] { ".step", ".faces.json" }) files["parts/pedestal.variants/bore_d=36,boss_d=50,bolt_x=60,bolt_y=30" + kind] = Data("pedestal-tight36" + kind);
        var message = Assert.Single(Modules.DeclaredPartFamilies.Inspect(new FirmamentProjectSnapshot("family.firmasm", files)).Diagnostics, d => d.Code == "firmament-declare-require-failed").Message;
        Assert.StartsWith("Pedestal<bore: 36mm, wall: 7mm>: Require HeadsSeat does not hold: 4 of 4", message);
    }

    [Theory]
    [InlineData("<bore: 34deg>", "takes bore: Length")]
    [InlineData("<dia: 34mm>", "takes bore: Length, wall: Length")]
    [InlineData("<bore: 34mm, bore: 34mm>", "given twice")]
    [InlineData("", "needs bore: Length")]
    [InlineData("<bore: unknown>", "must be a number known here")]
    public void AFamilyChecksItsArguments(string arguments, string message) =>
        Assert.Contains(message, Refused(BuildFamily(FamilyFiles(Family.Replace("Pedestal<bore: 34mm>", "Pedestal" + arguments))), "firmament-declare-template-argument").Message);

    private static readonly string Units = Read("drive-units.firmasm");
    private const string Pair = """
        Template<small: Length, step: Length>
        Subassembly Pair {
            <Assembly Pair>
                <Assembly First = DriveUnit<bore: small>> Placement { from: Origin; to: World; } </Assembly>
                <Assembly Second = DriveUnit<bore: small + step>> Placement { from: Origin; to: World; translateLocal: [130mm, 0mm, 0mm]; } </Assembly>
            </Assembly>
            anchor: Pair;
        }
        Assembly Line {
            <Assembly Line>
                <Assembly Front = Pair<small: 24mm, step: 6mm>> Placement { from: Origin; to: World; } </Assembly>
                <Assembly Back = Pair<small: 30mm, step: 4mm>> Placement { from: Origin; to: World; translateLocal: [0mm, 100mm, 0mm]; } </Assembly>
            </Assembly>
            anchor: Line;
        }
        """;
    private static string PairOfUnits => Units[..Units.IndexOf("Assembly Drives {", StringComparison.Ordinal)] + Pair;

    [Fact]
    public void AGenericUnitPicksItsOwnParts()
    {
        var unit = BuildFamily(FamilyFiles(Units));
        var flat = BuildFamily(FamilyFiles());
        Assert.Equal(9, Step242SemanticPmiInspector.Inspect(Accepted(unit)).Items.Count);
        static string[] Placed(AssemblyM1CompilationResult built) => built.Geometry!.Artifact.Instances.Select(i => $"{i.Metrics.Faces}: {string.Join(" ", i.Metrics.Minimum.Concat(i.Metrics.Maximum).Select(v => double.Round(v, 6) + 0d))}").Order().ToArray();
        Assert.Equal(Placed(flat), Placed(unit));
        Assert.Equal(3, unit.Ir!.Contacts.Count);
        // The shaft follows the bore, so a wrong play is wrong at every size.
        Assert.Equal(3, BuildFamily(FamilyFiles(Units.Replace("bore - play", "bore - 1mm"))).Diagnostics.Count(d => d.Code == "assembly-contact-clearance-mismatch"));
    }

    [Fact]
    public void UnitsNestAndShareTheMembersTheyHaveInCommon()
    {
        var built = BuildFamily(FamilyFiles(PairOfUnits));
        Accepted(built);
        var housings = built.Ir!.Instances.Where(i => i.Path.Segments[^1] == "Housing").ToArray();
        Assert.Equal((4, 3), (housings.Length, housings.Select(h => h.DefinitionIdentity).Distinct().Count())); // 24, 30, 30, 34
    }

    [Fact]
    public void AUnitFromAnotherFileBringsItsFamilyWithIt()
    {
        var files = FamilyFiles("Inventory Record Units { drive: Subassembly = Firmament(\"units\").DriveUnit }\nAssembly Use { <Assembly Use> <Assembly One = Units.drive<bore: 30mm>> Placement { from: Origin; to: World; } </Assembly> </Assembly> anchor: Use; }");
        files["units.firmasm"] = Units;
        Accepted(BuildFamily(files));
        files.Remove(Member(30) + ".step");
        Assert.Equal(Member(30) + ".step", Assert.Single(Modules.DeclaredPartFamilies.Inspect(new FirmamentProjectSnapshot("family.firmasm", files)).Requested).StepFile);
    }

    [Fact]
    public void AUnitsPartIsRefusedByNameAndNothingElseIsReported()
    {
        var files = FamilyFiles(Units.Replace("DriveUnit<bore: 34mm>", "DriveUnit<bore: 38mm>"));
        var refused = Assert.Single(BuildFamily(files).Diagnostics);
        Assert.Equal("firmament-declare-variant-missing", refused.Code);
        Assert.StartsWith("Pedestal<bore: 38mm, wall: 7mm>", refused.Message);
        Assert.Equal("Pedestal<bore: bore>", files["family.firmasm"].Substring(refused.SourceSpan!.Start, 20));
    }

    [Fact]
    public void AUnitThatPlacesItselfIsRefusedAndAsksForNothing()
    {
        var project = new FirmamentProjectSnapshot("family.firmasm", FamilyFiles(PairOfUnits.Replace("DriveUnit<bore: small + step>", "Pair<small: small + step, step: step>")));
        var (requested, diagnostics) = Modules.DeclaredPartFamilies.Inspect(project);
        Assert.Empty(requested);
        Assert.Contains(diagnostics, d => d.Code == "firmament-template-recursion" && d.Message.Contains("'Pair' places itself"));
    }

    [Fact]
    public void TheLockCoversPartsThatATemplateBringsIn()
    {
        var files = FamilyFiles(Units);
        var manifest = Modules.FirmamentDependencies.InspectProject(new("family.firmasm", files)).Manifest!;
        Assert.Equal(new[] { 24, 30, 34 }.Select(b => Member(b) + ".step"), manifest.Dependencies.Select(d => d.Path).Order(StringComparer.Ordinal));
        files[Modules.FirmamentDependencyLock.FileName] = manifest.ToToml();
        Accepted(BuildFamily(files));
        files[Modules.FirmamentDependencyLock.FileName] = manifest.ToToml().Replace(manifest.Dependencies[0].Sha256, new string('0', 64));
        Assert.Contains(BuildFamily(files).Diagnostics, d => d.Code == "firmament-lock-dependency-mismatch");
    }

    private static readonly string AnyHousing = Read("any-housing.firmasm");
    private static Dictionary<string, string> AnyFiles(string? source = null)
    {
        var files = FamilyFiles(source ?? AnyHousing);
        files["parts/pedestal.step"] = Step; files["parts/pedestal.faces.json"] = Names;
        return files;
    }
    private static AssemblyDiagnostic RefusedArgument(string from, string to, string code)
    {
        Assert.Contains(from, AnyHousing);
        return Refused(BuildFamily(AnyFiles(AnyHousing.Replace(from, to))), code);
    }

    [Fact]
    public void AUnitTakesAnyHousingThatMeetsItsContract()
    {
        var built = BuildFamily(AnyFiles());
        var step = Accepted(built);
        Assert.Equal(6, Step242SemanticPmiInspector.Inspect(step).Items.Count); // the two pedestals keep their own
        // The shaft was sized from each housing's bore, and the product names say what each thing is.
        foreach (var name in new[] { "Shaft<D: 23.96mm>", "Shaft<D: 27.96mm>", "Shaft<D: 29.96mm>", "Pedestal<bore: 24mm, wall: 7mm>", "RoundHousing<bore: 28mm>", "Bought", "DriveUnit<H: RoundHousing<bore: 28mm>>" })
            Assert.Contains($",'{name}',", step);
        Assert.DoesNotContain("__Module_", step);
        Assert.Equal(3, built.Ir!.Contacts.Count);
        Assert.All(built.Ir.Contacts, c => Assert.Equal(0.02, c.GapMm!.Value, 6));
    }

    [Theory]
    [InlineData("H: Bought", "H: Shaft<D: 20mm>", "Shaft<D: 20mm> does not satisfy BearingHousing: it publishes no Bore: Cylinder; it publishes no Face: Plane; it publishes no Mount: DatumFrame.")]
    [InlineData("        Region Face;\n", "", "RoundHousing<bore: 28mm> does not satisfy BearingHousing: it publishes no Face: Plane.")]
    [InlineData("Region Bore { faces: [Body.Side(\"profile:Section.Inner.Hole_Curve\")] }", "Region Bore { faces: [Body.face(-Z)] }", "Bore must be a Cylinder, but on this body it is a Plane.")]
    public void APartThatDoesNotMeetTheContractIsRefusedWithWhatItLacks(string from, string to, string message) =>
        Assert.Contains(message, RefusedArgument(from, to, "firmament-part-argument-unsatisfied").Message);

    [Fact]
    public void ARefusedArgumentIsReportedWhereItIsWritten()
    {
        var source = AnyHousing.Replace("H: Bought", "H: Shaft<D: 20mm>");
        var span = Refused(BuildFamily(AnyFiles(source)), "firmament-part-argument-unsatisfied").SourceSpan!;
        Assert.Equal(("family.firmasm", "Shaft<D: 20mm>"), (span.Source, source.Substring(span.Start, span.Length)));
    }

    [Theory]
    [InlineData("DriveUnit<H: Bought>", "DriveUnit<play: 0.04mm>", "firmament-part-argument-missing", "needs one part for H")]
    [InlineData("H: Bought", "H: Borrowed", "firmament-part-argument-unresolved", "'Borrowed' is not one")]
    [InlineData("H: Bought", "H: 30mm", "firmament-part-argument-unresolved", "'30mm' is not one")]
    [InlineData("H: Bought", "H: DriveUnit", "firmament-part-argument-unresolved", "'DriveUnit' is not one")]
    [InlineData("H.Bore.Diameter", "H.Bore.Length", "firmament-part-argument-member-unknown", "'H.Bore.Length'")]
    [InlineData("H.Bore.Diameter", "H.Face.Diameter", "firmament-part-argument-member-unknown", "'H.Face.Diameter'")]
    [InlineData("satisfies BearingHousing", "satisfies Unknown", "firmament-part-argument-contract-missing", "'Unknown'")]
    [InlineData("H: Pedestal<bore: 24mm>", "H: Pedestal<bore: 26mm>", "firmament-declare-variant-missing", "Pedestal<bore: 26mm, wall: 7mm>")]
    [InlineData("clearance: play / 2", "clearance: play", "assembly-contact-clearance-mismatch", "0.02 mm")]
    public void APartArgumentIsChecked(string from, string to, string code, string message)
    {
        Assert.Contains(from, AnyHousing);
        Assert.Contains(BuildFamily(AnyFiles(AnyHousing.Replace(from, to))).Diagnostics, d => d.Code == code && d.Message.Contains(message));
    }

    [Fact]
    public void AUnitPassesItsPartOnAndMayChooseOne()
    {
        var start = AnyHousing.IndexOf("Assembly Drives {", StringComparison.Ordinal);
        var source = AnyHousing[..start] + """
            Template<type H satisfies BearingHousing, small: Length>
            Subassembly Pair {
                <Assembly Pair>
                    <Assembly First = DriveUnit<H: H>> Placement { from: Origin; to: World; } </Assembly>
                    <Assembly Second = DriveUnit<H: Pedestal<bore: small + 6mm>>> Placement { from: Origin; to: World; translateLocal: [130mm, 0mm, 0mm]; } </Assembly>
                    <Assembly Third = DriveUnit<H: RoundHousing<bore: H.Bore.Diameter + 1mm>>> Placement { from: Origin; to: World; translateLocal: [260mm, 0mm, 0mm]; } </Assembly>
                </Assembly>
                anchor: Pair;
            }
            Assembly Line { <Assembly Line> <Assembly One = Pair<H: Bought, small: 24mm>> Placement { from: Origin; to: World; } </Assembly> </Assembly> anchor: Line; }
            """;
        var step = Accepted(BuildFamily(AnyFiles(source)));
        foreach (var name in new[] { "Bought", "Pedestal<bore: 30mm, wall: 7mm>", "RoundHousing<bore: 31mm>", "Shaft<D: 30.96mm>" }) Assert.Contains($",'{name}',", step);
    }

    [Fact]
    public void AUnitAndItsPartMayComeFromDifferentFiles()
    {
        // The two files share no Concept. What counts is what the part has.
        var files = AnyFiles("""
            Inventory Record Lib { drive: Subassembly = Firmament("units").DriveUnit
                                   housing: Part = Firmament("housing").Cup }
            Assembly Use { <Assembly Use> <Assembly One = Lib.drive<H: Lib.housing>> Placement { from: Origin; to: World; } </Assembly> </Assembly> anchor: Use; }
            """);
        files["units.firmasm"] = AnyHousing;
        files["housing.firmament"] = AnyHousing[AnyHousing.IndexOf("Template<bore: Length> Struct RoundHousing", StringComparison.Ordinal)..AnyHousing.IndexOf("// A STEP file", StringComparison.Ordinal)]
            .Replace("Template<bore: Length> Struct RoundHousing", "Struct Cup").Replace("bore / 2", "13mm");
        var step = Accepted(BuildFamily(files));
        Assert.Contains(",'DriveUnit<H: Cup>',", step);
        Assert.Contains(",'Shaft<D: 25.96mm>',", step);
    }
}
