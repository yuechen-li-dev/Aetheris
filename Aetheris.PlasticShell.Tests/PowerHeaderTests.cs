using Xunit;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament;

namespace Aetheris.PlasticShell.Tests;

/// <summary>A small part with a round on every corner: nothing in it is a finding, and the two halves of its tool fill the block.</summary>
public sealed class PowerHeaderTests
{
    private static string Housing()
    {
        for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
            if (Path.Combine(at.FullName, "fixtures", "Canonical", "PowerHeader", "housing.firmament") is var file && File.Exists(file)) return file;
        throw new FileNotFoundException("housing.firmament");
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void TheHousingMoldsWithAStraightPullAndNoFindings()
    {
        var result = MoldFixtures.Compile(Housing());
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        Assert.Empty(result.Diagnostics);
        var (report, measured) = (result.Report!, result.Report!.Measurements!);
        Assert.Equal(0, report.Summary.UndercutFaces);
        Assert.Equal(0, report.Summary.DraftFailures);
        Assert.Equal(0, measured.Actions);
        // Tangent rounds are no corners, and the tip of a rounded key is no thin wall.
        Assert.Empty(report.InsideCorners!);
        Assert.InRange(measured.MinimumWall, 0.75, 0.85);
        Assert.Equal(1d, measured.NominalWall, 3);
        Assert.NotNull(result.CavityStep);
        Assert.NotNull(result.CoreStep);
    }

    /// <summary>The same shapes with a wall too thin to fill: rounding its corners does not hide it.</summary>
    [Theory]
    [InlineData("0.5mm", true)]
    [InlineData("1mm", false)]
    public void AThinWallBetweenRoundsIsStillFound(string wall, bool thin)
    {
        var result = MoldFirmament.Compile($$"""
            Model Cup {
                units: mm
                Static wall: Length = {{wall}}
                Profile Outside = RoundedRect2 { center: [0mm, 0mm]; size: [20mm, 12mm]; radius: 2mm }
                Profile Inside = RoundedRect2 { center: [0mm, 0mm]; size: [20mm - 2 * wall, 12mm - 2 * wall]; radius: 1mm }
                Compose Body {
                    Base Shell { profile: Outside; from: 0mm; to: 8mm; neutral: 8mm; draft: -1deg; role: Stock }
                    Remove Cavity { profile: Inside; from: 1mm; to: 8mm; draft: 1deg }
                }
                Modify Body { EdgeFinish<Fillet> Floor { on: face(Cavity.Floor); target: Boundary; radius: 0.4mm } }
            }
            Mold Tool { part: Cup; material: PA66_GF30; stage: Concept; pull: -Z; parting: Plane { at: face(+Z) } }
            """);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(thin, result.Diagnostics.Any(d => d.Code == MoldDiagnosticCodes.WallTooThin));
        Assert.Equal(0, result.Report!.Measurements!.SharpInsideCorners);
    }

    /// <summary>The corner of a small round is a few hundred triangles at a fine chord, not a hundred thousand.</summary>
    [Fact]
    public void ACornerOfASmallRoundIsMeshedByItsSize()
    {
        var built = FirmamentBuildAndExport.CompileSource("""
            Model Pad {
                units: mm
                Profile Outline = RoundedRect2 { center: [0mm, 0mm]; size: [10mm, 6mm]; radius: 1mm }
                Compose Body { Base Stock { profile: Outline; from: 0mm; to: 3mm; role: Stock } }
                Modify Body { EdgeFinish<Fillet> Rim { on: Stock.Top; target: Boundary; radius: 0.15mm } }
            }
            """);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        var body = Step242Importer.ImportBody(built.Value.StepText).Value;
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.Default with { ChordTolerance = 0.002, AngularToleranceRadians = Math.PI / 36, MaximumSegments = 1024 }).Value;
        var corners = mesh.FacePatches.Where(p => body.TryGetFaceSurfaceGeometry(p.FaceId, out var surface) && surface!.Kind == SurfaceGeometryKind.Torus).ToArray();
        Assert.Equal(4, corners.Length);
        Assert.All(corners, patch => Assert.InRange(patch.TriangleIndices.Count / 3, 50, 5000));
    }
}
