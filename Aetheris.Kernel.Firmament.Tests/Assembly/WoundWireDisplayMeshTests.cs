using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>
/// A wound wire's faces run the whole helix and a quarter of the wire around: a
/// square sample grid cannot fit them within the display budget. They must still
/// mesh through the structured spline lane, closed and with outward winding.
/// </summary>
[Trait("Suite", "Assembly")]
public sealed class WoundWireDisplayMeshTests
{
    [Fact]
    public void HelixSpringMeshesThroughTheStructuredLaneClosedAndAccurately()
    {
        var path = Path.Combine(FirmamentCorpusHarness.RepoRoot(), "fixtures", "Canonical", "WireForm", "helix.firmament");
        var built = FirmamentBuildAndExport.CompileForMeasurement(File.ReadAllText(path), Path.GetDirectoryName(path));
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var mesh = AssemblyDisplayMeshExporter.PrepareDefinition("spring", "spring", built.Value.RuntimeBody!);

        Assert.Equal("StructuredSpline", mesh.MeshPipeline);
        Assert.InRange(mesh.Indices.Length / 3, 1000, 40000);

        var edges = new Dictionary<(string, string), int>();
        string Key(int i) => string.Join(",", mesh.Positions.Skip(i * 3).Take(3).Select(v => Math.Round(v, 7).ToString("G17", System.Globalization.CultureInfo.InvariantCulture)));
        Point3D At(int i) => new(mesh.Positions[i * 3], mesh.Positions[i * 3 + 1], mesh.Positions[i * 3 + 2]);
        var volume = 0d;
        for (var t = 0; t < mesh.Indices.Length; t += 3)
        {
            var ids = mesh.Indices.Skip(t).Take(3).ToArray();
            for (var i = 0; i < 3; i++)
            {
                var (a, b) = (Key(ids[i]), Key(ids[(i + 1) % 3]));
                var edge = string.CompareOrdinal(a, b) < 0 ? (a, b) : (b, a);
                edges[edge] = edges.GetValueOrDefault(edge) + 1;
            }
            var (pa, pb, pc) = (At(ids[0]), At(ids[1]), At(ids[2]));
            var normal = new Vector3D(mesh.Normals[ids[0] * 3], mesh.Normals[ids[0] * 3 + 1], mesh.Normals[ids[0] * 3 + 2]);
            Assert.True((pb - pa).Cross(pc - pa).Dot(normal) > 0, "Triangle winding must agree with the outward face normal.");
            var origin = new Point3D(0, 0, 0);
            volume += (pa - origin).Dot((pb - origin).Cross(pc - origin)) / 6;
        }
        Assert.All(edges.Values, uses => Assert.Equal(2, uses));

        // 2 mm wire, 8 turns of radius 12 mm at 5 mm pitch.
        var wire = Math.PI * 1 * 1 * 8 * Math.Sqrt(Math.Pow(2 * Math.PI * 12, 2) + 5 * 5);
        Assert.InRange(volume, wire * 0.98, wire * 1.01);
    }
}
