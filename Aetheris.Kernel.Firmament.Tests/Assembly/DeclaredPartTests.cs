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
        string Data(string name) => File.ReadAllText(Path.Combine(Root(), "Aetheris.Partdown.Tests", "data", name)).Replace("\r", "");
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
}
