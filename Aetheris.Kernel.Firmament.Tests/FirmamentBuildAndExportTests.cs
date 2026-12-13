using System.Text;
using System.Linq;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class FirmamentBuildAndExportTests
{
    private static string StageFixture(string path)
    {
        var directory = Directory.CreateDirectory(Path.Combine(FirmamentCorpusHarness.RepoRoot(),
            "artifacts", "local", "tests", "legacy-build", Guid.NewGuid().ToString("N")));
        var input = Path.Combine(directory.FullName, Path.GetFileName(path));
        File.Copy(FirmamentCorpusHarness.ResolveFixtureFullPath(path), input);
        return input;
    }

    [Fact]
    public void Run_BoxBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/box_basic.firmament",
            "box_basic.step",
            "base",
            0,
            "primitive",
            "box");
    }

    [Fact]
    public void Run_CylinderBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/cylinder_basic.firmament",
            "cylinder_basic.step",
            "post",
            0,
            "primitive",
            "cylinder");
    }


    [Fact]
    public void Run_SphereBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/sphere_basic.firmament",
            "sphere_basic.step",
            "ball",
            0,
            "primitive",
            "sphere");
    }

    [Fact]
    public void Run_TorusBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/torus_basic.firmament",
            "torus_basic.step",
            "donut1",
            0,
            "primitive",
            "torus");
    }

    [Fact]
    public void Run_TriangularPrismBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/triangular_prism_basic.firmament",
            "triangular_prism_basic.step",
            "tri1",
            0,
            "primitive",
            "triangularprism");
    }

    [Fact]
    public void Run_HexagonalPrismBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/hexagonal_prism_basic.firmament",
            "hexagonal_prism_basic.step",
            "hex1",
            0,
            "primitive",
            "hexagonalprism");
    }

    [Fact]
    public void Run_StraightSlotBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/straight_slot_basic.firmament",
            "straight_slot_basic.step",
            "slot1",
            0,
            "primitive",
            "straightslot");
    }

    [Fact]
    public void Run_ConeFrustumBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/cone_frustum_basic.firmament",
            "cone_frustum_basic.step",
            "frustum1",
            0,
            "primitive",
            "cone");
    }

    [Fact]
    public void Run_ConePointedTopZeroExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/cone_pointed_top_zero.firmament",
            "cone_pointed_top_zero.step",
            "pointed1",
            0,
            "primitive",
            "cone");
    }

    [Fact]
    public void Run_M4DraftBoxBasicExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/m4_draft_box_basic.firmament",
            "m4_draft_box_basic.step",
            "drafted",
            1,
            "boolean",
            "draft");
    }

    [Fact]
    public void Run_M5aChamferBoxEdgeExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/m5a_chamfer_box_edge_basic.firmament",
            "m5a_chamfer_box_edge_basic.step",
            "edge_break",
            1,
            "boolean",
            "chamfer");
    }

    [Fact]
    public void Run_M5aChamferBoxCornerE2Example_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/m5a_chamfer_box_corner_e2_basic.firmament",
            "m5a_chamfer_box_corner_e2_basic.step",
            "corner_break",
            1,
            "boolean",
            "chamfer");
    }

    [Fact]
    public void Run_M5aChamferTriangularPrismCornerE4Example_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/m5a_chamfer_triangular_prism_corner_e4_basic.firmament",
            "m5a_chamfer_triangular_prism_corner_e4_basic.step",
            "corner_break",
            1,
            "boolean",
            "chamfer");
    }

    [Fact]
    public void Run_P1BlindHoleOnFaceSemanticExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/p1_blind_hole_on_face_semantic.firmament",
            "p1_blind_hole_on_face_semantic.step",
            "blind_hole_tool",
            1,
            "primitive",
            "cylinder");
    }

    [Fact]
    public void Run_P1FlangeRadialHoleSemanticExample_Writes_Default_Export_Artifact()
    {
        AssertExampleBuildAndExport(
            "fixtures/Compatibility/LegacyV1/Examples/p1_flange_radial_hole_semantic.firmament",
            "p1_flange_radial_hole_semantic.step",
            "radial_hole_tool",
            1,
            "primitive",
            "cylinder");
    }

    [Fact]
    public void Semantic_Placement_Build_Is_Deterministic()
    {
        var fullSourcePath = StageFixture("fixtures/Compatibility/LegacyV1/Examples/p1_flange_radial_hole_semantic.firmament");
        var first = FirmamentBuildAndExport.Run(fullSourcePath);
        var second = FirmamentBuildAndExport.Run(fullSourcePath);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.Export.StepText, second.Value.Export.StepText);
    }

    private static void AssertExampleBuildAndExport(string sourcePath, string expectedFileName, string expectedFeatureId, int expectedOpIndex, string expectedBodyCategory, string expectedFeatureKind)
    {
        var fullSourcePath = StageFixture(sourcePath);
        var expectedOutputPath = Path.ChangeExtension(fullSourcePath, ".step");
        Assert.Equal(expectedFileName, Path.GetFileName(expectedOutputPath));

        var result = FirmamentBuildAndExport.Run(fullSourcePath);

        Assert.True(result.IsSuccess, string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(fullSourcePath, result.Value.SourcePath);
        Assert.Equal(expectedOutputPath, result.Value.OutputPath);
        Assert.Equal(expectedFeatureId, result.Value.Export.ExportedFeatureId);
        Assert.Equal(expectedOpIndex, result.Value.Export.ExportedOpIndex);
        Assert.Equal(expectedBodyCategory, result.Value.Export.ExportedBodyCategory);
        Assert.Equal(expectedFeatureKind, result.Value.Export.ExportedFeatureKind);
        Assert.True(File.Exists(expectedOutputPath));
        Assert.Equal(result.Value.Export.StepText, File.ReadAllText(expectedOutputPath, Encoding.UTF8));
    }
}
