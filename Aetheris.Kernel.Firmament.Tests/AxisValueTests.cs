using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>An Axis is a value, a point and a direction, so a volume can be placed by one and a Pattern can hand one out.</summary>
[Trait("Suite", "Language")]
public sealed class AxisValueTests
{
    private static string Layout(string guides, string region) => $$"""
        Model Probe {
            units: mm
            Concept Struct Layout {
                Axis Main { origin: [0mm, 0mm, 0mm]; direction: +Z }
                Cylinder Disc { axis: Main; radius: 18mm; from: 0mm; to: 6mm }
                {{guides}}
            }
            Compose Body { region: {{region}} }
        }
        """;

    private static double Volume(string source) => RegionTemplateTests.Solid(source).Volume;

    private static string Refusal(string source)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(built.IsSuccess);
        return string.Join(" | ", built.Diagnostics.Select(d => d.Code + " " + d.Message));
    }

    [Theory]
    [InlineData("Axis([0mm, 5mm, 0mm], +Z)", "0mm", "6mm")]
    [InlineData("Axis(Point3(0mm, 5mm, 6mm), -Z)", "0mm", "6mm")] // Stations run along the axis, so its sense counts.
    [InlineData("Axis([0mm, 5mm, 2mm], [0, 0, 7])", "-2mm", "4mm")]
    public void AVolumeMayBePlacedByAPointAndADirection(string axis, string from, string to) =>
        Assert.Equal(6 * double.Pi * (324 - 9), Volume(Layout($"Cylinder Hole {{ axis: {axis}; radius: 3mm; from: {from}; to: {to} }}", "Except(Layout.Disc, Layout.Hole)")), 5);

    [Fact]
    public void APatternOverPointsDrillsHoles() => Assert.Equal(6 * double.Pi * (324 - 5 * 4), Volume(Layout("""
        Points<Point3> Sites { Series { index: i; first: 0; count: 5; keyPrefix: Site; position: Point3(12mm * Cos(72deg * i), 12mm * Sin(72deg * i), 0mm) } }
        Pattern Holes over Layout.Sites { site => Cylinder Hole { axis: Axis(site, +Z); radius: 2mm; from: 0mm; to: 6mm } }
        """, "Except(Layout.Disc, Layout.Holes)")), 5);

    [Fact]
    public void APatternMayRunOverAxes()
    {
        const string source = """
            Model Probe {
                units: mm
                Static bores: Set<Axis> { Up => Axis([0mm, 0mm, 0mm], +Z); Across => Axis([0mm, 0mm, 40mm], +X) }
                Concept Struct Layout {
                    Box Block { min: [-10mm, -10mm, -10mm]; max: [10mm, 10mm, 60mm] }
                    Pattern Bores over bores { bore => Cylinder Bore { axis: bore; radius: 3mm; from: -10mm; to: 10mm } }
                }
                Compose Body { region: Except(Layout.Block, Layout.Bores) }
            }
            """;
        Assert.Equal(28000 - 360 * double.Pi, Volume(source), 5);
    }

    public static TheoryData<string, int, string, double> Volumes => new()
    {
        { "Cylinder Seed { axis: Axis([12mm, 0mm, 0mm], +Z); radius: 2mm; from: 0mm; to: 6mm }", 6, "full", 24 * double.Pi },
        { "Cone Seed { axis: Axis([12mm, 0mm, 1mm], +Z); radius: 3mm; from: 0mm; to: 5mm }", 4, "half", 15 * double.Pi },
        { "Frustum Seed { axis: Axis([12mm, 0mm, 0mm], +Z); bottomRadius: 2mm; topRadius: 3mm; from: 0mm; to: 6mm }", 5, "full", 38 * double.Pi },
        { "Torus Seed { axis: Axis([10mm, 0mm, 6mm], +Z); majorRadius: 4mm; minorRadius: 1mm }", 4, "full", 4 * double.Pi * double.Pi },
        { "Sphere Seed { center: [12mm, 0mm, 6mm]; radius: 3mm }", 3, "90deg", 18 * double.Pi },
        { "Box Seed { min: [8mm, -1mm, 0mm]; max: [12mm, 3mm, 6mm] }", 4, "full", 96 },
    };

    [Theory]
    [MemberData(nameof(Volumes))]
    public void ARadialPatternTurnsAnyVolume(string seed, int count, string angle, double each) => Assert.Equal(6 * 324 * double.Pi - count * each,
        Volume(Layout($"{seed} Radial Pattern Ring {{ source: Seed; about: Main; count: {count}; angle: {angle} }}", "Except(Layout.Disc, Layout.Ring)")), 5);

    [Fact]
    public void SpokesTurnTheirAxisToo()
    {
        // Three blind holes from the rim, all the same: each takes what one takes.
        string Drilled(int count) => Layout($"Cylinder Spoke {{ axis: Axis([0mm, 0mm, 3mm], +X); radius: 2mm; from: 10mm; to: 30mm }} Radial Pattern Spokes {{ source: Spoke; about: Main; count: {count}; angle: full }}",
            "Except(Layout.Disc, Layout.Spokes)");
        var whole = 6 * 324 * double.Pi;
        Assert.Equal(3 * (whole - Volume(Drilled(1))), whole - Volume(Drilled(3)), 4);
    }

    [Theory] // One axis for the body and for its ring of holes. It used to be gone once the holes were laid out.
    [InlineData("Axis Main { origin: [0mm, 0mm, 0mm]; direction: +Z }", "Main")]
    [InlineData("", "Axis([0mm, 0mm, 0mm], +Z)")]
    public void ARevolveAndItsHolesShareAnAxis(string declared, string axis)
    {
        var source = $$"""
            Model Flange {
                units: mm
                {{declared}}
                Concept Struct Section on XZ { Rect2 Wall { center: [20mm, 4mm]; size: [20mm, 8mm] } }
                Profile Ring using Section { Loop Outer { Wall |> TraceLoop } }
                Revolve Body { profile: Ring; about: {{axis}}; angle: full }
                Modify Body {
                    Hole<Shaft> Bolt { on: +Z; center: [20mm, 0mm]; diameter: 5mm; end: ThroughAll }
                    Radial Pattern Bolts { source: Bolt; about: {{axis}}; count: 6; angle: full }
                }
            }
            """;
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(Step242Importer.ImportBody(built.Value.StepText).Value, out var mass));
        Assert.Equal(8 * double.Pi * 800 - 300 * double.Pi, mass.AbsoluteVolume, 5);
    }

    [Theory]
    [InlineData("Cylinder Hole { axis: Axis(1mm, 2mm, 3mm); radius: 2mm; from: 0mm; to: 6mm }", "Axis(point, direction)")]
    [InlineData("Cylinder Hole { axis: Axis([0mm, 0mm, 0mm], [0, 0, 0]); radius: 2mm; from: 0mm; to: 6mm }", "nonzero direction")]
    [InlineData("Box Seed { min: [8mm, -1mm, 0mm]; max: [12mm, 3mm, 6mm] } Radial Pattern Hole { source: Seed; about: Main; count: 5; angle: full }", "quarter turns")]
    [InlineData("Radial Pattern Hole { source: Nothing; about: Main; count: 5; angle: full }", "one volume of the same Concept Struct")]
    [InlineData("Radial Pattern Hole { source: Disc; about: Mian; count: 5; angle: full }", "radial-axis-invalid")]
    public void WhatIsNotAnAxisIsNamed(string guides, string message) => Assert.Contains(message, Refusal(Layout(guides, "Except(Layout.Disc, Layout.Hole)")));
}
