using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Core.Diagnostics;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>A recipe that draws its own outline repeats over points, an addition a cut takes away is said so, and the
/// underside of what stands out from a wall belongs to what stands out.</summary>
[Trait("Suite", "Language")]
public sealed class RepeatedRecipeTests
{
    private static FirmamentStepExportResult Build(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics));
        warnings = built.Diagnostics.Where(d => d.Severity == KernelDiagnosticSeverity.Warning).Select(d => d.Message).ToArray();
        return built.Value;
    }
    [ThreadStatic] private static string[]? warnings;
    private static double Volume(string step)
    {
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(Step242Importer.ImportBody(step).Value, out var mass));
        return mass.AbsoluteVolume;
    }

    private const string Posts = """
        Feature Post(center: Point2, across: Length, height: Length, base: Length) -> RESULT {
            Circle2 outline { center: center; radius: across / 2 }
            Profile section { Loop Outer { outline |> TraceLoop } }
            return RESULT { profile: section; from: FROM; to: TO }
        }
        Model Plate {
            units: mm
            Static thick: Length = 4mm
            Static tall: Length = 3mm
            Static left: Length = -thick
            Concept Struct Layout { Points<Point2> Sites { Grid { center: [left, 0mm]; pitch: [10mm, 10mm]; columns: 3; rows: 2 } } }
            Profile Outline = Rect2 { center: [0mm, 0mm]; size: [60mm, 40mm] }
            Compose Body {
                Base Stock { profile: Outline; from: 0mm; to: thick; role: Stock }
                Pattern Posts over Layout.Sites { site => Post(center: site, across: 2 * tall, height: tall, base: thick) }
            }
        }
        """;

    [Theory]
    [InlineData("Add", "base", "base + height", 1)]
    [InlineData("Remove", "base - height", "base", -1)]
    public void ARecipeWithItsOwnOutlineRepeatsOverPoints(string result, string from, string to, int sign)
    {
        var step = Build(Posts.Replace("RESULT", result).Replace("FROM", from).Replace("TO", to)).StepText;
        Assert.Equal(60 * 40 * 4 + sign * 6 * Math.PI * 9 * 3, Volume(step), 6);
        // The grid is centred 4 mm to the left: a minus sign in front of a name is a value.
        var posts = Step242Importer.ImportBody(step).Value.Geometry.Surfaces.Select(s => s.Value.Cylinder).Where(c => c is not null).Select(c => Math.Round(c!.Value.Origin.X, 6)).Distinct().Order();
        Assert.Equal([-14d, -4d, 6d], posts);
    }

    private static string Tray(string rib) => $$"""
        Model Tray {
            units: mm
            Profile Block = Rect2 { center: [0mm, 0mm]; size: [20mm, 20mm] }
            Profile Well = Rect2 { center: [0mm, 0mm]; size: [16mm, 16mm] }
            Profile Web = Rect2 { center: [{{rib}}, 0mm]; size: [1mm, 10mm] }
            Compose Body {
                Base Stock { profile: Block; from: 0mm; to: 10mm; role: Stock }
                Remove Cavity { profile: Well; from: 2mm; to: 10mm }
                Add Rib { profile: Web; from: 2mm; to: 8mm }
            }
        }
        """;

    [Fact]
    public void AnAdditionThatACutTakesAwayIsReported()
    {
        Build(Tray("-2mm"));
        var said = Assert.Single(warnings!);
        Assert.Contains("compose-add-lost:Rib", said);
        Assert.Contains("'Cavity' removes it", said);
        // Outside the block it stands, and there is nothing to say.
        Build(Tray("10mm"));
        Assert.Empty(warnings!);
    }

    [Fact]
    public void AJunctionRoundTakesTheUndersideOfALedge()
    {
        const string source = """
            Model Cup {
                units: mm
                Profile Outside = Rect2 { center: [0mm, 0mm]; size: [20mm, 10mm] }
                Profile Ledge = Rect2 { center: [0mm, 5mm]; size: [6mm, 4mm] }
                Compose Body {
                    Base Shell { profile: Outside; from: 0mm; to: 10mm; neutral: 10mm; draft: -1deg; role: Stock }
                    Add Latch { profile: Ledge; from: 8mm; to: 10mm; neutral: 10mm; draft: -1deg }
                }
                Modify Body { EdgeFinish<Fillet> Hook { where: Latch meets Shell; radius: 0.5mm } }
            }
            """;
        var body = Step242Importer.ImportBody(Build(source).StepText).Value;
        // Two upright corners and the long edge below, which used to stay sharp without a word.
        var rounds = body.Geometry.Surfaces.Select(s => s.Value.Cylinder).Where(c => c is { } r && Math.Abs(r.Radius - 0.5) < 1e-9).Select(c => c!.Value.Axis.ToVector()).ToArray();
        Assert.Contains(rounds, axis => Math.Abs(axis.X) > 0.999);
        Assert.Equal(3, rounds.Length);
    }

    private static AssemblyM1CompilationResult Header(string columns, string pitch)
    {
        string Read(string name) => FirmamentCorpusHarness.ReadFixtureText("fixtures/Canonical/PowerHeader/" + name);
        return new AssemblyM1Pipeline().CompileProject(new("power-header.firmament", [new("power-header.firmament", Read("power-header.firmament")),
            new("housing.firmament", Read("housing.firmament")), new("contact.firmament", Read("contact.firmament")),
            new("size.firmament", Read("size.firmament").Replace("columns: 5", "columns: " + columns).Replace("pitch: 3mm", "pitch: " + pitch))]));
    }

    /// <summary>The housing's file also holds its Mold. An assembly takes the part and leaves the tool.</summary>
    [Theory]
    [InlineData("5", "3mm", 11)]
    [InlineData("4", "3.5mm", 9)]
    public void TheHeaderFollowsItsSize(string columns, string pitch, int parts)
    {
        var header = Header(columns, pitch);
        Assert.DoesNotContain(header.Diagnostics, d => d.Severity == AssemblyDiagnosticSeverity.Error);
        Assert.Equal(parts, header.Geometry!.InstanceBodies.Count);
    }

    [Fact]
    public void AHeaderTooTightForItsBossesIsRefused() =>
        Assert.Contains(Header("5", "2.5mm").Diagnostics, d => d.Message.Contains("contactsFitApart") && d.Message.Contains("2.5mm >= 0.8mm"));
}
