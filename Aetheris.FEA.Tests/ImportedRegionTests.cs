using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.FEA.Tests;

/// <summary>Named faces of a STEP part: the evidence is measured on every import, so a new export cannot move a support.</summary>
public sealed class ImportedRegionTests : IDisposable
{
    private static readonly string Root = FindRoot();
    private static readonly string Ctc01 = Path.Combine(Root, "testdata/step242/nist/CTC/nist_ctc_01_asme1_ap242-e1.stp");
    private readonly string folder = Directory.CreateTempSubdirectory("aetheris-regions-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d!.FullName, "Aetheris.slnx"))) d = d.Parent;
        return d.FullName;
    }

    // A small block with a bore along Z: #170 is x = -5 (48 mm2), #141 is x = +5, #191 the wall.
    private FirmamentAnalysisCompilation Lug(string regions, string conditions = "Fixed Wall { region: Source.Mount } Force Load { region: Source.face(#141); vector: [0N, -500N, 0N] }") =>
        FirmamentAnalysisCompiler.Compile($$"""
            Model Lug {
                units: mm
                InlineStep Source { path: "canonical-through-hole.step" }
                Recognize Source { {{regions}} }
                Analysis LinearElastic L {
                    body: Source
                    material: Standard.Materials.Aluminum.6061_T6
                    {{conditions}}
                    lattice: [8, 6, 3]
                }
            }
            """, "lug.firmament", Path.Combine(Root, "testdata/firmament/inline-step"));

    private const string Mount = "Region Mount { kind: Planar; stepFaceEntities: [\"#170\"]; evidence: { normal: [-1, 0, 0]; area: 48mm2 } }";

    private static string Messages(FirmamentAnalysisCompilation compiled) => string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message));

    [Theory]
    [InlineData("kind: Planar; stepFaceEntities: [\"#141\"]; evidence: { normal: [-1, 0, 0]; area: 48mm2 }", "firmament-recognize-evidence-mismatch", "#170 is the one face that fits")]
    [InlineData("kind: Planar; stepFaceEntities: [\"#170\"]; evidence: { normal: [-1, 0, 0]; area: 60mm2 }", "firmament-recognize-evidence-mismatch", "area states 60 mm2, measures 48 mm2")]
    [InlineData("kind: Planar; stepFaceEntities: [\"#170\"]; evidence: { normal: [-1, 0, 0]; area: 48mm2; center: Point3(-5mm, 1mm, 0mm) }", "firmament-recognize-evidence-mismatch", "center states")]
    [InlineData("kind: Cylindrical; stepFaceEntities: [\"#191\"]; evidence: { radius: 2mm; area: 37.7mm2 }", "firmament-recognize-evidence-mismatch", "radius states 2 mm, #191 measures 1 mm")]
    [InlineData("kind: HoleShaft; stepFaceEntities: [\"#170\"]; evidence: { radius: 999mm; through: true }", "firmament-recognize-evidence-mismatch", "#170 is Planar, not Cylindrical")]
    [InlineData("kind: Planar; stepFaceEntities: [\"#170\"]", "firmament-recognize-evidence-missing", "normal: [-1, 0, 0]; area: 48mm2")]
    [InlineData("kind: FaceSet; stepFaceEntities: [\"#170\", \"#141\"]", "firmament-recognize-evidence-missing", "96mm2")]
    public void EvidenceThatDoesNotHold_IsRefusedWithTheMeasuredValue(string region, string code, string said)
    {
        var compiled = Lug($"Region Mount {{ {region} }}");
        Assert.False(compiled.IsSuccess);
        var found = Assert.Single(compiled.Diagnostics);
        Assert.Equal(code, found.Code);
        Assert.Contains(said, found.Message);
        Assert.True(found.Provenance is { Length: > 0 });
    }

    [Fact]
    public void ANamedFaceIsTheSameAsItsNumber_WhichWarns()
    {
        var named = Lug(Mount); var raw = Lug(Mount, "Fixed Wall { region: Source.face(#170) } Force Load { region: Source.face(#141); vector: [0N, -500N, 0N] }");
        Assert.True(named.IsSuccess, Messages(named)); Assert.True(raw.IsSuccess, Messages(raw));
        Assert.Equal(raw.Analysis!.Constraints.Single().Region.ExactBrepFaceId, named.Analysis!.Constraints.Single().Region.ExactBrepFaceId);
        Assert.Equal("Source.Mount", named.Analysis.Constraints.Single().Region.RegionName);
        Assert.Equal(["Source.face(#141)"], named.Diagnostics.Where(d => d.Code == "fea-region-unnamed").Select(d => Regex.Match(d.Message, "'(.*?)'").Groups[1].Value));
        Assert.Contains("Region Name { kind: Planar; stepFaceEntities: [\"#170\"]; evidence: { normal: [-1, 0, 0]; area: 48mm2 } }", string.Join("\n", raw.Diagnostics.Select(d => d.Message)));
        Assert.Contains("Write Source.Mount", Messages(Lug(Mount, "Fixed Wall { region: Mount } Force Load { region: Source.face(#141); vector: [0N, -500N, 0N] }")));
    }

    [Fact]
    public void ARegionOfSeveralFaces_IsOneConditionOnAll()
    {
        // 48 mm2 at each end. The total goes half to each.
        var compiled = Lug(Mount + " Region Ends { kind: FaceSet; stepFaceEntities: [\"#124\", \"#158\"]; evidence: { area: 120mm2 } }",
            "Fixed Wall { region: Source.Mount } Force Load { region: Source.Ends; vector: [0N, 0N, -500N] }");
        Assert.True(compiled.IsSuccess, Messages(compiled));
        Assert.Equal([-250, -250], compiled.Analysis!.Loads.Select(l => double.Round(l.VectorSi.Z, 9)));
        var result = LinearElasticSolver.Solve(compiled.Analysis, new MechanicsSolveOptions(CellOrder: SolidCellOrder.Quadratic));
        Assert.Equal(500, Assert.Single(result.Reactions).ForceNewton.Z, 5);
    }

    [Fact]
    public void ABearingOnAnImportedBore_CarriesItsWholeLoad()
    {
        const string bore = " Region Bore { kind: Cylindrical; stepFaceEntities: [\"#191\"]; evidence: { radius: 1mm; area: 37.69911mm2 } }";
        var compiled = Lug(Mount + bore, "Fixed Wall { region: Source.Mount } Bearing Pin { region: Source.Bore; vector: [300N, 100N, 0N] }");
        Assert.True(compiled.IsSuccess, Messages(compiled));
        var result = LinearElasticSolver.Solve(compiled.Analysis!, new MechanicsSolveOptions(CellOrder: SolidCellOrder.Quadratic));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var reaction = Assert.Single(result.Reactions).ForceNewton;
        Assert.Equal(-300, reaction.X, 4); Assert.Equal(-100, reaction.Y, 4);
        // The same block as a native plate has a load of its own for its opening.
        var native = FirmamentAnalysisCompiler.Compile("""
            Model Lug {
                units: mm
                Box Plate { size: [10mm, 8mm, 6mm] }
                Modify Plate { Hole<Shaft> Pin { on: +Z; center: Point2(0mm, 0mm); diameter: 2mm; end: ThroughAll } }
                Analysis LinearElastic L { body: Plate; material: Standard.Materials.Aluminum.6061_T6; Fixed Wall { region: Plate.face(-X) } Bearing Pin { region: Plate.Pin; vector: [300N, 100N, 0N] } lattice: [8, 6, 3] }
            }
            """);
        var plate = LinearElasticSolver.Solve(native.Analysis!, new MechanicsSolveOptions(CellOrder: SolidCellOrder.Quadratic));
        Assert.InRange(result.LargestDisplacement!.DisplacementMeters.Length / plate.LargestDisplacement!.DisplacementMeters.Length, .99, 1.01);
        Assert.Contains("fea-bearing-invalid", Messages(Lug(Mount + bore, "Fixed Wall { region: Source.Mount } Bearing Pin { region: Source.Bore; vector: [0N, 0N, 100N] }")));
        Assert.Contains("fea-bearing-invalid", Messages(Lug(Mount + bore, "Fixed Wall { region: Source.Mount } Bearing Pin { region: Source.face(#141); vector: [100N, 0N, 0N] }")));
    }

    // CTC-01's top is #861 and its underside #766.
    private FirmamentAnalysisCompilation Bracket(string step, string top = "#861")
    {
        File.WriteAllText(Path.Combine(folder, "bracket.stp"), step);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(step.Replace("\r\n", "\n")))).ToLowerInvariant();
        return FirmamentAnalysisCompiler.Compile($$"""
            Model Bracket {
                units: mm
                InlineStep Source { path: "bracket.stp"; textSha256: "{{hash}}"; importTolerance: 0.01mm; geometryOnly: true }
                Recognize Source {
                    Region Top { kind: Planar; stepFaceEntities: ["{{top}}"]; evidence: { normal: [0, 0, 1]; area: 222955.4mm2 } }
                    Region Foot { kind: Planar; stepFaceEntities: ["#813"]; evidence: { normal: [0, 0, -1]; area: 12964.88mm2; center: Point3(-325mm, -171.7862mm, -100mm) } }
                }
                Analysis LinearElastic L {
                    body: Source
                    material: Standard.Materials.Steel.ASTM_A36
                    Fixed Ground { region: Source.Foot }
                    Pressure Snow { region: Source.Top; value: 0.01MPa }
                }
            }
            """, "bracket.firmament", folder);
    }

    [Fact]
    public void ARenumberedExport_IsRefusedAndSaysWhereTheFaceWent()
    {
        var step = File.ReadAllText(Ctc01);
        var known = Bracket(step);
        Assert.True(known.IsSuccess, Messages(known));
        // The same part written again: the two numbers have changed places, and both are still faces.
        var revised = Regex.Replace(step, @"#(861|766)\b", m => m.Groups[1].Value == "861" ? "#766" : "#861");
        var refused = Assert.Single(Bracket(revised).Diagnostics);
        Assert.Equal("firmament-recognize-evidence-mismatch", refused.Code);
        Assert.Contains("'Source.Top' names #861", refused.Message);
        Assert.Contains("#766 is the one face that fits the evidence now", refused.Message);
        Assert.True(Bracket(revised, "#766").IsSuccess);
    }

    [Fact]
    public void AFaceWithATwin_NeedsItsCenter()
    {
        var step = File.ReadAllText(Ctc01);
        File.WriteAllText(Path.Combine(folder, "bracket.stp"), step);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(step.Replace("\r\n", "\n")))).ToLowerInvariant();
        var parsed = FirmamentV2Parser.Parse($$"""
            Model Bracket {
                units: mm
                InlineStep Source { path: "bracket.stp"; textSha256: "{{hash}}"; importTolerance: 0.01mm; geometryOnly: true }
                Recognize Source { Region Foot { kind: Planar; stepFaceEntities: ["#813"]; evidence: { normal: [0, 0, -1]; area: 12964.88mm2 } } }
            }
            """, folder);
        Assert.Contains(parsed.SyntaxDiagnostics!, d => d.Code == "firmament-recognize-evidence-ambiguous" && d.Message.Contains("center: Point3(-325mm, -171.7862mm, -100mm)"));
    }

    [Theory]
    [InlineData("testdata/step242/nist/CTC/nist_ctc_01_asme1_ap242-e1.stp", 0)]
    [InlineData("testdata/firmament/inline-step/canonical-through-hole.step", 280 - 2 * Math.PI + 12 * Math.PI + 96)]
    public void FaceAreasAddUpToTheBody(string file, double exact)
    {
        var body = Step242Importer.ImportBody(File.ReadAllText(Path.Combine(Root, file)), new ImportPolicy(PreferredLane: ImportLaneKind.ExactBRep, PcurveQualificationToleranceMillimetres: .01)).Value!;
        var faces = ImportedFaceMeasurement.All(body);
        Assert.All(faces, f => Assert.True(f.Area > 0));
        var total = faces.Sum(f => f.Area!.Value);
        if (exact > 0) Assert.Equal(exact, total, 1e-6);
        var mesh = BrepMassProperties.EvaluateEnclosure(body, new(.01, Math.PI / 36, 1, MaximumSegments: 256)).SurfaceArea;
        Assert.InRange(total / mesh, .9999, 1.001);
        // Every line it writes names exactly the face it was written for.
        Assert.All(faces, f => Assert.Contains(f.StepEntity!, f.Declaration("Name", faces)));
    }
}
