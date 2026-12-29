using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class RegionCutSequenceTests
{
    // Membership bits in order: A, B, shallow pocket, and the middle of the through cut.
    [Theory]
    [InlineData("A", null, 992, 2, 12, "0111")]
    [InlineData("Pocket", null, 996, 1, 11, "1101")]
    [InlineData("A", "Pocket", 988, 2, 17, "0101")]
    [InlineData("Pocket", "A", 988, 2, 17, "0101")]
    [InlineData("A", "B", 984, 3, 18, "0011")]
    [InlineData("B", "A", 984, 3, 18, "0011")]
    [InlineData("Through", null, 960, 1, 10, "1000")]
    [InlineData("A", "Through", 952, 2, 16, "0000")]
    [InlineData("Through", "A", 952, 2, 16, "0000")]
    [InlineData("Tangent", null, 1000, 1, 6, "1111")]
    public void CutsPreserveVoidsAndMaterialAcrossStep(string first, string? second, double volume, int shells, int faces, string material)
    {
        var source = File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Regression/Region/cut-sequence.firmament"));
        var expression = $"Except(Layout.Stock, Layout.{first})";
        if (second is not null) expression = $"Except({expression}, Layout.{second})";
        var built = FirmamentBuildAndExport.CompileForMeasurement(source.Replace(
            "Except(Except(Layout.Stock, Layout.A), Layout.Pocket)", expression, StringComparison.Ordinal));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var body = Check(built.Value.StepText);
        var exported = Step242Exporter.ExportBody(body);
        Assert.True(exported.IsSuccess, string.Join(" | ", exported.Diagnostics.Select(d => d.Message)));
        Check(exported.Value);

        BrepBody Check(string step)
        {
            var imported = Step242Importer.ImportBody(step);
            Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
            var solid = imported.Value;
            Assert.Single(solid.Topology.Bodies);
            Assert.Equal(shells, solid.Topology.Shells.Count());
            Assert.Equal(faces, solid.Topology.Faces.Count());
            Assert.True(BrepMassProperties.TryEvaluateExactVolume(solid, out var mass));
            Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
            Assert.Equal(volume, mass.SignedVolume, 7);
            char Sample(double x, double y, double z)
            {
                var result = BrepSpatialQueries.ClassifyPoint(solid, new(x, y, z));
                Assert.True(result.IsSuccess);
                return result.Value switch { PointContainment.Inside => '1', PointContainment.Outside => '0', _ => '?' };
            }
            Assert.Equal('1', Sample(1, 1, 1));
            Assert.Equal('0', Sample(11, 5, 5));
            Assert.Equal(material, new string([Sample(3, 3, 3), Sample(7, 7, 7), Sample(7, 7, 9.5), Sample(7, 7, 5)]));
            return solid;
        }
    }
}
