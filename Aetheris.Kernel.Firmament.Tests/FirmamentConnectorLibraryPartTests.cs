using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Firmament.Connectors;
using Aetheris.Kernel.Firmament.Lanes;
using Aetheris.Kernel.Firmament.Lowering;
using Aetheris.Kernel.Firmament.ParsedModel;
using Aetheris.Kernel.StandardLibrary;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class FirmamentConnectorLibraryPartTests
{
    [Fact]
    public void StandardLibrary_CubeWithHole_Part_IsACentredCubeWithOneBoreWall()
    {
        var result = FirmamentLibraryParts.TryCreate(FirmamentLibraryParts.CubeWithCylindricalHolePartName)!;

        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        // Six cube faces and one seamed bore wall, radius 3, centred on the origin.
        Assert.Equal(7, result.Value.Topology.Faces.Count());
        var bore = Assert.Single(result.Value.Topology.Faces, face => result.Value.TryGetFaceSurfaceGeometry(face.Id, out var surface)
            && surface?.Kind == SurfaceGeometryKind.Cylinder);
        Assert.True(result.Value.TryGetFaceSurfaceGeometry(bore.Id, out var cylinder));
        Assert.Equal(3d, cylinder!.Cylinder!.Value.Radius, 9);
        var z = result.Value.Topology.Vertices.Select(v => result.Value.TryGetVertexPoint(v.Id, out var p) ? p.Z : double.NaN).ToArray();
        Assert.Equal(-10d, z.Min(), 9);
        Assert.Equal(10d, z.Max(), 9);
    }

    [Fact]
    public void Firmament_Connector_Resolves_StandardLibrary_Part()
    {
        var result = FirmamentPartLibraryConnector.ResolvePart("standard_library/cube_with_cylindrical_hole");

        Assert.True(result.IsSuccess);
        Assert.NotEmpty(result.Value.Topology.Faces);
    }

    [Fact]
    public void Firmament_Uses_CubeWithHole_LibraryPart_EndToEnd()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Examples/library_part_cube_with_hole_basic.firmament");

        var compile = FirmamentCorpusHarness.Compile(source);

        Assert.True(compile.Compilation.IsSuccess);
        var execution = compile.Compilation.Value.PrimitiveExecutionResult!;
        var primitive = Assert.Single(execution.ExecutedPrimitives);
        Assert.Equal("lib_part_1", primitive.FeatureId);
        Assert.Equal(FirmamentLoweredPrimitiveKind.LibraryPart, primitive.Kind);
    }

    [Fact]
    public void ConnectorPart_With_SlotCut_Composition_Succeeds()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Examples/composed_part_with_slot.firmament");

        var compile = FirmamentCorpusHarness.Compile(source);

        Assert.True(compile.Compilation.IsSuccess);
        Assert.DoesNotContain(
            compile.Compilation.Diagnostics,
            diagnostic => diagnostic.Message.Contains("slot_carve", StringComparison.Ordinal));
    }

    [Fact]
    public void Firmament_Composed_Model_Export_Succeeds()
    {
        var source = FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Examples/composed_part_with_slot.firmament");

        var compile = FirmamentCorpusHarness.Compile(source);
        Assert.True(compile.Compilation.IsSuccess);

        var export = FirmamentStepExporter.Export(new FirmamentCompileRequest(new FirmamentSourceDocument(source)));
        Assert.True(export.IsSuccess);
    }

    [Fact]
    public void LaneConnectorResponsibility_Is_Not_Blurred()
    {
        Assert.False(FirmamentLaneOperationCatalog.IsLaneRoutedOperation(FirmamentKnownOpKind.LibraryPart));
        Assert.True(FirmamentLaneOperationCatalog.IsLaneRoutedOperation(FirmamentKnownOpKind.RoundedCornerBox));
        Assert.True(FirmamentLaneOperationCatalog.IsLaneRoutedOperation(FirmamentKnownOpKind.SlotCut));
    }
}
