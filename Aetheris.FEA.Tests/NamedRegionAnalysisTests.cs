using System.Text.Json;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;

namespace Aetheris.FEA.Tests;

/// <summary>A Region or Datum name stands for the selector it was given: the analysis is the same and only the name is added.</summary>
public sealed class NamedRegionAnalysisTests
{
    private const string Beam = """
        Model Beam {
            units: mm
            Box Plate { size: [100mm, 30mm, 10mm] }
            REGIONS
            Analysis LinearElastic L {
                body: Plate
                material: Standard.Materials.Steel.ASTM_A36
                Fixed Root { region: ROOT }
                Force Tip { region: Plate.face(+X); vector: [0N, -100N, 0N] }
                lattice: [10, 3, 2]
            }
        }
        """;

    private static FirmamentAnalysisCompilation Compile(string regions, string root) =>
        FirmamentAnalysisCompiler.Compile(Beam.Replace("REGIONS", regions).Replace("ROOT", root), "beam.firmament");

    private static string Numbers(FirmamentAnalysisCompilation compiled)
    {
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var result = LinearElasticSolver.Solve(compiled.Analysis!);
        return JsonSerializer.Serialize(new { u = result.Displacements.Select(d => new[] { d.DisplacementMeters.X, d.DisplacementMeters.Y, d.DisplacementMeters.Z }),
            result.MaximumVonMisesPascal, paths = compiled.Analysis!.Constraints.Select(c => c.Region.Path).Concat(compiled.Analysis.Loads.Select(l => l.Region.Path)) });
    }

    [Theory]
    [InlineData("Region Clamp { faces: [Plate.face(-X)] }", "Clamp")]
    [InlineData("Region End { faces: Plate.face(-X) } Region Clamp { faces: [End, Plate.face(-X)] }", "Clamp")]
    [InlineData("Pmi { Datum A { target: face(-X) } }", "Datum(A)")]
    [InlineData("Region Clamp { faces: [Plate.face(-X)] } Pmi { Datum A { target: Clamp } }", "Datum(A)")]
    public void NamedFace_GivesTheSameBitsAsItsSelector(string regions, string root)
    {
        var named = Compile(regions, root);
        Assert.Equal(Numbers(Compile("", "Plate.face(-X)")), Numbers(named));
        Assert.Equal(root, named.Analysis!.Constraints.Single().Region.RegionName);
    }

    [Fact]
    public void PinPlate_WithRegionsIsTheSelectorPlate()
    {
        FirmamentAnalysisCompilation Fixture(string name)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(d!.FullName, "Aetheris.slnx"))) d = d.Parent;
            return FirmamentAnalysisCompiler.Compile(File.ReadAllText(Path.Combine(d.FullName, "fixtures/Canonical/FEA", name)), name);
        }
        var named = Fixture("pin-plate-regions.firmament");
        Assert.Equal(Numbers(Fixture("pin-plate.firmament")), Numbers(named));
        Assert.Equal(["Clamp", "PinBore"], new[] { named.Analysis!.Constraints.Single().Region.RegionName, named.Analysis.Loads.Single().Region.RegionName });
    }

    [Theory]
    [InlineData("", "Clamp", "fea-region-unknown")]
    [InlineData("Region Clamp { faces: [Plate.face(-X)] }", "Clmp", "fea-region-unknown")]
    [InlineData("", "Datum(Q)", "fea-region-datum-unknown")]
    [InlineData("Region Clamp { faces: [Plat.face(-X)] }", "Clamp", "firmament-region-body-unknown")]
    public void AConditionThatCannotUseItsRegion_RejectsAtTheCondition(string regions, string root, string code)
    {
        var result = Compile(regions, root);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == code && d.Provenance is { Length: > 0 });
    }

    private static FirmamentAnalysisCompilation Conditions(string body) => FirmamentAnalysisCompiler.Compile($$"""
        Model Block {
            units: mm
            Box Plate { size: [100mm, 30mm, 10mm] }
            Region Sides { faces: [Plate.face(+Y), Plate.face(-Y)] }
            Region Corner { faces: [Plate.face(+X), Plate.face(+Z)] }
            Region Base { faces: [Plate.face(-X), Plate.face(-Z), Plate.face(-X)] }
            Analysis LinearElastic L { body: Plate; material: Standard.Materials.Steel.ASTM_A36; {{body}} lattice: [10, 3, 2] }
        }
        """, "block.firmament");

    [Fact]
    public void AConditionOnSeveralFaces_IsTheSameAsOnePerFace()
    {
        // +X is 300 mm2 and +Z is 3000 mm2, so the 1100 N total goes 100 to 1000.
        var one = Conditions("Fixed Base { region: Base } Force Push { region: Corner; vector: [0N, 0N, -1100N] } Pressure Squeeze { region: Sides; value: 2MPa }");
        var each = Conditions("Fixed A { region: Plate.face(-X) } Fixed B { region: Plate.face(-Z) } Force P { region: Plate.face(+X); vector: [0N, 0N, -100N] } Force Q { region: Plate.face(+Z); vector: [0N, 0N, -1000N] } "
            + "Pressure S { region: Plate.face(+Y); value: 2MPa } Pressure T { region: Plate.face(-Y); value: 2MPa }");
        Assert.True(one.IsSuccess, string.Join("\n", one.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Equal([-100, -1000], one.Analysis!.Loads.Where(l => l.Condition == "Push").Select(l => double.Round(l.VectorSi.Z, 9)));
        Assert.Equal(["Base[face(-X)]", "Base[face(-Z)]"], one.Analysis.Constraints.Select(c => c.Id));
        var a = LinearElasticSolver.Solve(one.Analysis); var b = LinearElasticSolver.Solve(each.Analysis!);
        Assert.True(a.IsSuccess, string.Join("\n", a.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        double scale = b.Displacements.Max(d => d.DisplacementMeters.Length);
        Assert.All(a.Displacements.Zip(b.Displacements), p => Assert.True((p.First.DisplacementMeters - p.Second.DisplacementMeters).Length < 1e-9 * scale));
        // One reaction for the one authored condition, carrying the whole load.
        var reaction = Assert.Single(a.Reactions);
        Assert.Equal("Base", reaction.ConstraintId);
        Assert.Equal(1100, reaction.ForceNewton.Z, 5);
    }

    [Theory]
    [InlineData("Fixed Base { region: Base } Fixed Base { region: Plate.face(+Y) } Force F { region: Plate.face(+X); vector: [0N, 1N, 0N] }", "fea-duplicate-condition-id")]
    [InlineData("Fixed Base { region: Base } Fixed Other { region: Plate.face(-Z) } Force F { region: Plate.face(+X); vector: [0N, 1N, 0N] }", "fea-duplicate-restraint")]
    [InlineData("Fixed Base { region: Base } Bearing F { region: Corner; vector: [1N, 0N, 0N] }", "fea-region-multiple-faces")]
    public void SeveralFaces_KeepTheOrdinaryChecks(string body, string code) =>
        Assert.Contains(Conditions(body).Diagnostics, d => d.Code == code);

    [Fact]
    public void DeclaredImportedBody_SelectsStepFacesLikeTheInlineForm()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Aetheris.slnx"))) root = root.Parent;
        FirmamentAnalysisCompilation Run(string body, string declarations, string mount, string pad) => FirmamentAnalysisCompiler.Compile($$"""
            Model Imported {
                units: mm
                {{declarations}}
                Analysis LinearElastic L {
                    body: {{body}}
                    material: Standard.Materials.Aluminum.6061_T6
                    Fixed Mount { region: {{mount}} }
                    Force Load { region: {{pad}}; vector: [0N, -500N, 0N] }
                    lattice: [6, 4, 3]
                }
            }
            """, "imported.firmament", Path.Combine(root.FullName, "testdata/firmament/inline-step"));
        var inline = Run("inlineSTEP(\"canonical-through-hole.step\")", "", "body.face(#170)", "body.face(#141)");
        var declared = Run("Source", "InlineStep Source { path: \"canonical-through-hole.step\" } Region Mount { faces: [Source.face(#170)] }", "Mount", "Source.face(#141)");
        Assert.True(declared.IsSuccess, string.Join("\n", declared.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Equal(inline.Analysis!.Constraints.Single().Region.ExactBrepFaceId, declared.Analysis!.Constraints.Single().Region.ExactBrepFaceId);
        Assert.Equal(inline.Analysis.Loads.Single().Region.ExactBrepFaceId, declared.Analysis.Loads.Single().Region.ExactBrepFaceId);
    }
}
