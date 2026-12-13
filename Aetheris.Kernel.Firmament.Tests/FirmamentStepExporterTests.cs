using System.Linq;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Execution;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Kernel.Firmament.Diagnostics;
using Aetheris.Kernel.Firmament.Lowering;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Import")]
public sealed class FirmamentStepExporterTests
{
    [Fact]
    public void Export_SingleBoxFixture_Returns_Explicit_Metadata_And_Persisted_Artifact()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Corpus/valid/m10a-valid-single-box-export.firmament");

        var first = Export(source);
        var second = Export(source);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(FirmamentStepExporter.LastExecutedGeometricBodyPolicy, first.Value.ExportBodyPolicy);
        Assert.Equal(FirmamentStepExporter.LastExecutedGeometricBodySelectionReason, first.Value.ExportBodySelectionReason);
        Assert.Equal("base", first.Value.ExportedFeatureId);
        Assert.Equal(0, first.Value.ExportedOpIndex);
        Assert.Equal("primitive", first.Value.ExportedBodyCategory);
        Assert.Equal("box", first.Value.ExportedFeatureKind);
        Assert.NotEmpty(first.Value.StepText);
        Assert.Contains("ISO-10303-21", first.Value.StepText, StringComparison.Ordinal);
        Assert.Contains("MANIFOLD_SOLID_BREP", first.Value.StepText, StringComparison.Ordinal);
        Assert.Equal(first.Value.StepText, second.Value.StepText);

        var artifactPath = WriteExportArtifact("m10a-box.step", first.Value.StepText);
        Assert.True(File.Exists(artifactPath));
        Assert.Equal(first.Value.StepText, File.ReadAllText(artifactPath));
    }

    [Fact]
    public void Export_PlacedPrimitiveFixture_Exports_Successfully_With_Metadata_And_Deterministic_Text()
    {
        var first = ExportFixture("fixtures/Compatibility/LegacyV1/Corpus/valid/m10a-valid-placed-box-export.firmament");
        var second = ExportFixture("fixtures/Compatibility/LegacyV1/Corpus/valid/m10a-valid-placed-box-export.firmament");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal("placed_box", first.Value.ExportedFeatureId);
        Assert.Equal(0, first.Value.ExportedOpIndex);
        Assert.Equal("primitive", first.Value.ExportedBodyCategory);
        Assert.Equal("box", first.Value.ExportedFeatureKind);
        Assert.Equal(first.Value.StepText, second.Value.StepText);
        Assert.Contains("CARTESIAN_POINT", first.Value.StepText, StringComparison.Ordinal);
    }

    [Fact]
    public void FirmamentStepExporter_CirOnlyTranslatedBoxCylinder_ExportsViaSemanticRecovery()
    {
        var plan = new FirmamentPrimitiveLoweringPlan(
            [new FirmamentLoweredPrimitive(0, "base", FirmamentLoweredPrimitiveKind.Box, new FirmamentLoweredBoxParameters(20, 20, 10), new FirmamentLoweredPlacement(new FirmamentLoweredPlacementOriginAnchor(), true, [4d, 1d, 3d], null, null, null, []))],
            [new FirmamentLoweredBoolean(1, "hole", FirmamentLoweredBooleanKind.Subtract, "from", "base", new FirmamentLoweredToolOp("cylinder", new Dictionary<string, string> { { "op", "cylinder" }, { "radius", "3" }, { "height", "20" } }, "op cylinder radius=3 height=20"), new FirmamentLoweredPlacement(new FirmamentLoweredPlacementOriginAnchor(), true, [4d, 1d, 3d], null, null, null, []))],
            []);
        var cirOnlyState = new NativeGeometryState(NativeGeometryExecutionMode.CirOnly, NativeGeometryMaterializationAuthority.PendingRematerialization, null, "hole", BuildReplayLogForTranslatedBoxMinusCylinder(), [], new NativeGeometryCirMirrorState(CirMirrorStatus.NotAttempted, null, []));
        var cirOnlyArtifact = new FirmamentCompilationArtifact(
            PrimitiveLoweringPlan: plan,
            PrimitiveExecutionResult: new FirmamentPrimitiveExecutionResult([], [], cirOnlyState));

        var export = FirmamentStepExporter.Export(cirOnlyArtifact);
        Assert.True(export.IsSuccess, string.Join(" | ", export.Diagnostics.Select(d => d.Message)));
        Assert.Contains("ISO-10303-21", export.Value.StepText, StringComparison.Ordinal);
        Assert.Contains("MANIFOLD_SOLID_BREP", export.Value.StepText, StringComparison.Ordinal);
        Assert.Contains("ADVANCED_FACE", export.Value.StepText, StringComparison.Ordinal);
        Assert.Contains("CYLINDRICAL_SURFACE", export.Value.StepText, StringComparison.Ordinal);

        var remat = NativeGeometryRematerializer.TryRematerialize(plan, cirOnlyState);
        Assert.True(remat.IsSuccess, string.Join(" | ", remat.Diagnostics.Select(d => d.Message)));
        Assert.Contains(remat.Value.TransitionEvents, e => e.Message.Contains("semantic recovery policy", StringComparison.Ordinal));
    }


    [Fact]
    public void CirOnly_BoxMinusBox_ExportSucceedsAfterRematerialization()
    {
        var plan = new FirmamentPrimitiveLoweringPlan(
            [new FirmamentLoweredPrimitive(0, "base", FirmamentLoweredPrimitiveKind.Box, new FirmamentLoweredBoxParameters(20, 20, 10), null)],
            [new FirmamentLoweredBoolean(1, "notch", FirmamentLoweredBooleanKind.Subtract, "from", "base", new FirmamentLoweredToolOp("box", new Dictionary<string, string> { { "op", "box" }, { "size", "[6,20,10]" } }, "op box size=[6,20,10]"), new FirmamentLoweredPlacement(new FirmamentLoweredPlacementOriginAnchor(), true, [7d, 0d, 0d], null, null, null, []))],
            []);
        var cirOnlyState = new NativeGeometryState(NativeGeometryExecutionMode.CirOnly, NativeGeometryMaterializationAuthority.PendingRematerialization, null, "notch", BuildReplayLogForBoxMinusBox(), [], new NativeGeometryCirMirrorState(CirMirrorStatus.NotAttempted, null, []));
        var cirOnlyArtifact = new FirmamentCompilationArtifact(
            PrimitiveLoweringPlan: plan,
            PrimitiveExecutionResult: new FirmamentPrimitiveExecutionResult([], [], cirOnlyState));

        var export = FirmamentStepExporter.Export(cirOnlyArtifact);
        Assert.True(export.IsSuccess, string.Join(" | ", export.Diagnostics.Select(d => d.Message)));
        Assert.Contains("PRODUCT_DEFINITION", export.Value.StepText, StringComparison.Ordinal);
    }

    private static NativeGeometryReplayLog BuildReplayLogForBoxMinusBox()
        => new([
            new NativeGeometryReplayOperation(0, "base", "primitive:box", null, null, null, null, new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.None, null, null, Vector3D.Zero, Vector3D.Zero, true, null), null),
            new NativeGeometryReplayOperation(1, "notch", "boolean:subtract", "base", "box", "tool", null, new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.None, null, null, Vector3D.Zero, Vector3D.Zero, true, null), null)
        ]);
    private static NativeGeometryReplayLog BuildReplayLogForTranslatedBoxMinusCylinder()
        => new([
            new NativeGeometryReplayOperation(0, "base", "primitive:box", null, null, null, null, new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.Offset, null, null, Vector3D.Zero, new Vector3D(4d, 1d, 3d), true, null), null),
            new NativeGeometryReplayOperation(1, "hole", "boolean:subtract", "base", "cylinder", "tool", null, new NativeGeometryResolvedPlacement(NativeGeometryPlacementKind.Offset, null, null, Vector3D.Zero, new Vector3D(4d, 1d, 3d), true, null), null)
        ]);

    [Fact]
    public void Export_SchemaPresent_Model_Still_Exports_With_Stable_Metadata_And_Deterministic_Text()
    {
        var first = ExportFixture("fixtures/Compatibility/LegacyV1/Corpus/valid/m10b-valid-schema-box-export.firmament");
        var second = ExportFixture("fixtures/Compatibility/LegacyV1/Corpus/valid/m10b-valid-schema-box-export.firmament");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal("schema_box", first.Value.ExportedFeatureId);
        Assert.Equal(0, first.Value.ExportedOpIndex);
        Assert.Equal("primitive", first.Value.ExportedBodyCategory);
        Assert.Equal("box", first.Value.ExportedFeatureKind);
        Assert.Equal(first.Value.ExportBodyPolicy, second.Value.ExportBodyPolicy);
        Assert.Equal(first.Value.ExportBodySelectionReason, second.Value.ExportBodySelectionReason);
        Assert.Equal(first.Value.StepText, second.Value.StepText);
    }

    [Fact]
    public void Export_CylinderExample_Exports_Successfully_With_Metadata_Deterministic_Text_And_Persisted_Artifact()
    {
        var first = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/cylinder_basic.firmament");
        var second = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/cylinder_basic.firmament");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal("post", first.Value.ExportedFeatureId);
        Assert.Equal(0, first.Value.ExportedOpIndex);
        Assert.Equal("primitive", first.Value.ExportedBodyCategory);
        Assert.Equal("cylinder", first.Value.ExportedFeatureKind);
        Assert.NotEmpty(first.Value.StepText);
        Assert.Equal(first.Value.StepText, second.Value.StepText);
        Assert.Contains("CYLINDRICAL_SURFACE", first.Value.StepText, StringComparison.Ordinal);

        var artifactPath = WriteExportArtifact("m10c-cylinder.step", first.Value.StepText);
        Assert.True(File.Exists(artifactPath));
        Assert.Equal(first.Value.StepText, File.ReadAllText(artifactPath));
    }


    [Fact]
    public void Export_SphereExample_Exports_Successfully_With_Metadata_Deterministic_Text_And_Persisted_Artifact()
    {
        var first = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/sphere_basic.firmament");
        var second = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/sphere_basic.firmament");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal("ball", first.Value.ExportedFeatureId);
        Assert.Equal(0, first.Value.ExportedOpIndex);
        Assert.Equal("primitive", first.Value.ExportedBodyCategory);
        Assert.Equal("sphere", first.Value.ExportedFeatureKind);
        Assert.NotEmpty(first.Value.StepText);
        Assert.Equal(first.Value.StepText, second.Value.StepText);
        Assert.Contains("SPHERICAL_SURFACE", first.Value.StepText, StringComparison.Ordinal);

        var artifactPath = WriteExportArtifact("m10d-sphere.step", first.Value.StepText);
        Assert.True(File.Exists(artifactPath));
        Assert.Equal(first.Value.StepText, File.ReadAllText(artifactPath));
    }

    [Fact]
    public void Export_TorusExample_Exports_Successfully_With_Metadata_Deterministic_Text_And_Persisted_Artifact()
    {
        var first = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/torus_basic.firmament");
        var second = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/torus_basic.firmament");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal("donut1", first.Value.ExportedFeatureId);
        Assert.Equal(0, first.Value.ExportedOpIndex);
        Assert.Equal("primitive", first.Value.ExportedBodyCategory);
        Assert.Equal("torus", first.Value.ExportedFeatureKind);
        Assert.NotEmpty(first.Value.StepText);
        Assert.Equal(first.Value.StepText, second.Value.StepText);
        Assert.Contains("TOROIDAL_SURFACE", first.Value.StepText, StringComparison.Ordinal);

        var artifactPath = WriteExportArtifact("m10g2-torus.step", first.Value.StepText);
        Assert.True(File.Exists(artifactPath));
        Assert.Equal(first.Value.StepText, File.ReadAllText(artifactPath));
    }

    [Fact]
    public void Export_Placed_Sphere_And_Torus_Remain_Supported()
    {
        const string sphereSource = """
firmament:
  version: 1

model:
  name: placed_sphere_export
  units: mm

ops[2]:
  -
    op: box
    id: base
    size[3]:
      8
      8
      4

  -
    op: sphere
    id: ball
    radius: 3
    place:
      on: base.top_face
      offset[3]:
        0
        0
        0
""";

        const string torusSource = """
firmament:
  version: 1

model:
  name: placed_torus_export
  units: mm

ops[2]:
  -
    op: box
    id: base
    size[3]:
      8
      8
      4

  -
    op: torus
    id: donut
    major_radius: 5
    minor_radius: 2
    place:
      on: base.top_face
      offset[3]:
        0
        0
        0
""";

        var sphereExport = Export(sphereSource);
        var torusExport = Export(torusSource);

        Assert.True(sphereExport.IsSuccess);
        Assert.True(torusExport.IsSuccess);
        Assert.Equal("ball", sphereExport.Value.ExportedFeatureId);
        Assert.Equal("sphere", sphereExport.Value.ExportedFeatureKind);
        Assert.Contains("SPHERICAL_SURFACE", sphereExport.Value.StepText, StringComparison.Ordinal);
        Assert.Equal("donut", torusExport.Value.ExportedFeatureId);
        Assert.Equal("torus", torusExport.Value.ExportedFeatureKind);
        Assert.Contains("TOROIDAL_SURFACE", torusExport.Value.StepText, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_ConeExample_Exports_Successfully_With_Metadata_Deterministic_Text_And_Persisted_Artifact()
    {
        var first = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/cone_frustum_basic.firmament");
        var second = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/cone_frustum_basic.firmament");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal("frustum1", first.Value.ExportedFeatureId);
        Assert.Equal(0, first.Value.ExportedOpIndex);
        Assert.Equal("primitive", first.Value.ExportedBodyCategory);
        Assert.Equal("cone", first.Value.ExportedFeatureKind);
        Assert.NotEmpty(first.Value.StepText);
        Assert.Equal(first.Value.StepText, second.Value.StepText);
        Assert.Contains("CONICAL_SURFACE", first.Value.StepText, StringComparison.Ordinal);

        var artifactPath = WriteExportArtifact("m10e-cone.step", first.Value.StepText);
        Assert.True(File.Exists(artifactPath));
        Assert.Equal(first.Value.StepText, File.ReadAllText(artifactPath));
    }

    [Fact]
    public void Export_PointedConeExample_Exports_Successfully_With_Metadata_Deterministic_Text_And_Persisted_Artifact()
    {
        var first = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/cone_pointed_top_zero.firmament");
        var second = ExportFixture("fixtures/Compatibility/LegacyV1/Examples/cone_pointed_top_zero.firmament");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal("pointed1", first.Value.ExportedFeatureId);
        Assert.Equal(0, first.Value.ExportedOpIndex);
        Assert.Equal("primitive", first.Value.ExportedBodyCategory);
        Assert.Equal("cone", first.Value.ExportedFeatureKind);
        Assert.NotEmpty(first.Value.StepText);
        Assert.Equal(first.Value.StepText, second.Value.StepText);
        Assert.Contains("CONICAL_SURFACE", first.Value.StepText, StringComparison.Ordinal);

        var artifactPath = WriteExportArtifact("m10f2-pointed-cone.step", first.Value.StepText);
        Assert.True(File.Exists(artifactPath));
        Assert.Equal(first.Value.StepText, File.ReadAllText(artifactPath));
    }

    [Fact]
    public void Export_ValidationOps_Do_Not_Become_Export_Bodies_When_Final_Geometric_Body_Precedes_Validation()
    {
        const string source = """
firmament:
  version: 1

model:
  name: validation_after_geometry
  units: mm

ops[3]:
  -
    op: box
    id: base
    size[3]:
      2
      3
      4

  -
    op: box
    id: cap
    size[3]:
      5
      6
      7

  -
    op: expect_exists
    target: cap
""";

        var result = Export(source);

        Assert.True(result.IsSuccess);
        Assert.Equal("cap", result.Value.ExportedFeatureId);
        Assert.Equal(1, result.Value.ExportedOpIndex);
        Assert.Equal("primitive", result.Value.ExportedBodyCategory);
        Assert.Equal("box", result.Value.ExportedFeatureKind);
    }

    [Fact]
    public void Export_NoExecutedGeometricBody_Fails_Deterministically()
    {
        var first = ExportFixture("fixtures/Compatibility/LegacyV1/Corpus/valid/m10a-no-export-body.firmament");
        var second = ExportFixture("fixtures/Compatibility/LegacyV1/Corpus/valid/m10a-no-export-body.firmament");

        Assert.False(first.IsSuccess);
        Assert.False(second.IsSuccess);
        var firstDiagnostic = Assert.Single(first.Diagnostics);
        var secondDiagnostic = Assert.Single(second.Diagnostics);
        Assert.Equal(firstDiagnostic, secondDiagnostic);
        Assert.Contains("requires at least one executed primitive or boolean body", firstDiagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_ValidationFailure_Prevents_Export()
    {
        var result = ExportFixture("fixtures/Compatibility/LegacyV1/Corpus/invalid/m1a-invalid-sphere-missing-radius.firmament");

        Assert.False(result.IsSuccess);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Contains("[FIRM-STRUCT-0009]", diagnostic.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Export_SchemaPresence_Does_Not_Change_Step_Semantics_For_Equivalent_Geometry()
    {
        const string baseline = """
firmament:
  version: 1

model:
  name: schema_semantics_baseline
  units: mm

ops[1]:
  -
    op: box
    id: base
    size[3]:
      5
      6
      7
""";

        const string withSchema = """
firmament:
  version: 1

model:
  name: schema_semantics_with_schema
  units: mm

schema:
  process: additive
  printer_resolution: 0.1

ops[1]:
  -
    op: box
    id: base
    size[3]:
      5
      6
      7
""";

        var first = Export(baseline);
        var second = Export(withSchema);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Equal(first.Value.ExportedFeatureId, second.Value.ExportedFeatureId);
        Assert.Equal(first.Value.ExportedOpIndex, second.Value.ExportedOpIndex);
        Assert.Equal(first.Value.ExportedBodyCategory, second.Value.ExportedBodyCategory);
        Assert.Equal(first.Value.ExportedFeatureKind, second.Value.ExportedFeatureKind);
        Assert.Equal(first.Value.StepText, second.Value.StepText);
    }

    private static Aetheris.Kernel.Core.Results.KernelResult<FirmamentStepExportResult> ExportFixture(string fixturePath) =>
        Export(FirmamentCorpusHarness.ReadFixtureText(fixturePath));

    private static Aetheris.Kernel.Core.Results.KernelResult<FirmamentStepExportResult> Export(string source)
    {
        var request = new FirmamentCompileRequest(new FirmamentSourceDocument(source));
        return FirmamentStepExporter.Export(request);
    }

    private static string WriteExportArtifact(string fileName, string stepText)
    {
        var path = Path.Combine(
            FirmamentCorpusHarness.RepoRoot(),
            "artifacts", "local", "tests", "legacy-step", fileName);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, stepText);
        return path;
    }
}
