using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>
/// Manufacturing policies checked on the built body: faces and edges against the process's smallest feature,
/// concave faces against the smallest cutter. Documents with no policy build whatever geometry they describe.
/// </summary>
[Trait("Suite", "Language")]
public sealed class BuiltBodyDfmTests
{
    private const string CncContract = """
        Concept CncManufacturingPolicy {
            MinimumToolRadius: Length
            MinimumFeatureSize: Length
        }

        """;

    private static string Policy(string toolRadius, string featureSize) => CncContract + $$"""
        Concept Struct Shop: CncManufacturingPolicy {
            MinimumToolRadius: {{toolRadius}}
            MinimumFeatureSize: {{featureSize}}
        }

        """;

    private static string DomedPost(string round) => $$"""
        Model PostDome {
          units: mm
          Concept Struct Layout {
            Axis Z { origin: [0mm, 0mm, 0mm]; direction: [0, 0, 1] }
            Plane Foot { origin: [0mm, 0mm, 0mm]; normal: [0, 0, 1] }
            Cylinder Post { axis: Z; from: 0mm; to: 6mm; radius: 4mm }
            Sphere Ball { center: [0mm, 0mm, 3mm]; radius: 5mm }
          }
          Compose Body {
            axis: Layout.Z
            Face Base { trace: Layout.Foot; from: 0mm; to: 4mm }
            Face Wall { trace: Layout.Post; from: 0mm; to: 6mm }
            Face Dome { trace: Layout.Ball; from: 6mm; to: 8mm }
          }
          Modify Body {
            EdgeFinish<Fillet> Rim { where: Wall meets Dome; radius: {{round}} }
          }
        }
        """;

    private static string Plate(string holeDiameter) => $$"""
        Model PinPlate {
            units: mm
            Box Plate { size: [40mm, 20mm, 10mm] }
            Modify Plate {
                Hole<Shaft> Pin {
                    On: +Z
                    Center: Point2(0mm, 0mm)
                    Diameter: {{holeDiameter}}
                    End: ThroughAll
                }
            }
        }
        """;

    [Fact]
    public void RoundNearItsLimit_BuildsWithoutAPolicy()
    {
        var built = FirmamentBuildAndExport.CompileSource(DomedPost("3.999mm"));
        Assert.True(built.IsSuccess, Messages(built.Diagnostics));
    }

    [Fact]
    public void RoundNearItsLimit_LeavesADomeNarrowerThanTheProcessResolves()
    {
        var built = FirmamentBuildAndExport.CompileSource(Policy("0.5mm", "0.05mm") + DomedPost("3.999mm"));

        Assert.False(built.IsSuccess);
        var dome = Assert.Single(built.Diagnostics, d => d.Message.StartsWith(FirmamentV2Parser.DfmFeatureBelowProcessResolution, StringComparison.Ordinal)
            && d.Message.Contains(": 'Dome' is ", StringComparison.Ordinal) && d.Message.Contains(" wide ", StringComparison.Ordinal));
        Assert.Contains("policy 'Shop' requires MinimumFeatureSize 0.05 mm", dome.Message, StringComparison.Ordinal);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains("an edge of 'Rim' and 'Dome'", StringComparison.Ordinal));
    }

    [Fact]
    public void ModerateRound_SatisfiesTheSamePolicy()
    {
        var built = FirmamentBuildAndExport.CompileSource(Policy("0.5mm", "0.05mm") + DomedPost("3.9mm"));
        Assert.True(built.IsSuccess, Messages(built.Diagnostics));
    }

    [Fact]
    public void HoleTighterThanTheCutter_IsAConcaveRadiusViolation()
    {
        var built = FirmamentBuildAndExport.CompileSource(Policy("1mm", "0.05mm") + Plate("1.5mm"));

        Assert.False(built.IsSuccess);
        var hole = Assert.Single(built.Diagnostics, d => d.Message.StartsWith(FirmamentV2Parser.DfmConcaveRadiusBelowToolRadius, StringComparison.Ordinal));
        Assert.Contains("concave with radius 0.75 mm", hole.Message, StringComparison.Ordinal);
        Assert.Contains("MinimumToolRadius 1 mm", hole.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void HoleTheCutterReaches_Builds()
    {
        var built = FirmamentBuildAndExport.CompileSource(Policy("1mm", "0.05mm") + Plate("4mm"));
        Assert.True(built.IsSuccess, Messages(built.Diagnostics));
    }

    [Fact]
    public void PolicyWithoutTheBuiltMembers_ChecksNothingHere()
    {
        var source = """
            Concept CncManufacturingPolicy {
                MinimumWallThickness: Length
            }
            Concept Struct Shop: CncManufacturingPolicy {
                MinimumWallThickness: 1mm
            }

            """ + DomedPost("3.999mm");
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, Messages(built.Diagnostics));
    }

    private static string Messages(IEnumerable<Aetheris.Kernel.Core.Diagnostics.KernelDiagnostic> diagnostics) =>
        string.Join(Environment.NewLine, diagnostics.Select(d => d.Message));
}
