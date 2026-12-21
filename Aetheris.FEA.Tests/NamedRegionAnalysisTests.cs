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
    [InlineData("Region Ends { faces: [Plate.face(-X), Plate.face(+Y)] }", "Ends", "fea-region-multiple-faces")]
    [InlineData("", "Datum(Q)", "fea-region-datum-unknown")]
    [InlineData("Region Clamp { faces: [Plat.face(-X)] }", "Clamp", "firmament-region-body-unknown")]
    public void AConditionThatCannotUseItsRegion_RejectsAtTheCondition(string regions, string root, string code)
    {
        var result = Compile(regions, root);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == code && d.Provenance is { Length: > 0 });
    }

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
