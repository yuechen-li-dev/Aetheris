namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Profiles as volumes of a region, and the rounds where volumes meet. The volumes are worked out by hand.</summary>
[Trait("Suite", "Language")]
public sealed class RegionProfileTests
{
    private const double Sliver = 1 - double.Pi / 4;

    private static string Fixture(string name, string use) =>
        File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath($"fixtures/Regression/Region/{name}.firmament")) + $"\nModel Probe = {use}\n";

    private static string Refusal(string source)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(built.IsSuccess);
        return string.Join(" | ", built.Diagnostics.Select(d => d.Code + " " + d.Message));
    }

    private static double Volume(string source) => RegionTemplateTests.Solid(source).Volume;

    private static string Part(string profiles, string guides, string region, string finishes = "") => $$"""
        Model Probe {
            units: mm
            {{profiles}}
            Concept Struct Part {
                Axis Main { origin: [0mm, 0mm, 0mm]; direction: +Z }
                {{guides}}
            }
            Compose Body { region: {{region}} }
            {{(finishes.Length == 0 ? "" : "Modify Body { " + finishes + " }")}}
        }
        """;

    /// <summary>What a round of the rim takes away from a plate with round corners, for one end.</summary>
    private static double Rim(double straight, double corner, double round)
    {
        // The center of the sliver between a square corner and its round lies this far from the wall.
        var off = round * (0.5 - (double.Pi / 4 - 1 / 3d)) / Sliver;
        return Sliver * round * round * (straight + double.Tau * (corner - off));
    }

    [Theory]
    [InlineData(3, 40, 30, 66, 2, 2, 1)]
    [InlineData(2, 25, 20, 50, 1, 3, 0.5)]
    [Trait("Category", "Slow")]
    public void ATrayIsASheetWithTurnedCups(double wall, double depth, double mouth, double pitch, int columns, int rows, double edge)
    {
        var volume = Volume(Fixture("cup-tray", FormattableString.Invariant($"CupTray<wall: {wall}mm, depth: {depth}mm, mouth: {mouth}mm, pitch: {pitch}mm, columns: {columns}, rows: {rows}, edge: {edge}mm>")));
        // The meridian of one cup inside its mouth, summed as thin rings between its two outlines.
        var lean = 9 * double.Pi / 180; var (wide, high) = (columns * pitch + 10, rows * pitch + 10); (double X, double Y) center = (mouth, -2 * wall); var normal = (X: -double.Cos(lean), Y: double.Sin(lean));
        var foot = (X: mouth - 2 * wall * double.Tan(40.5 * double.Pi / 180) - (depth - wall) * double.Tan(lean) - wall * double.Tan(40.5 * double.Pi / 180), Y: -depth + 2 * wall);
        IEnumerable<(double X, double Y)> Bend(double top, double bottom) =>
            Enumerable.Range(0, 2001).Select(i => 0.5 * double.Pi + i / 2000d * (0.5 * double.Pi - lean)).Select(t => (center.X + top * double.Cos(t), center.Y + top * double.Sin(t)))
                .Concat(Enumerable.Range(0, 2001).Select(i => -lean - i / 2000d * (0.5 * double.Pi - lean)).Select(t => (foot.X + bottom * double.Cos(t), foot.Y + bottom * double.Sin(t)))).Append((0, foot.Y - bottom));
        double Under(IEnumerable<(double X, double Y)> line) => line.Zip(line.Skip(1)).Sum(p => double.Pi / 3 * (p.Second.Y - p.First.Y) * (p.First.X * p.First.X + p.First.X * p.Second.X + p.Second.X * p.Second.X));
        var cup = double.Pi * mouth * mouth * wall - Under(Bend(wall, 2 * wall)) + Under(Bend(2 * wall, wall));
        var sheet = wall * (wide * high - (4 - double.Pi) * 100 - columns * rows * double.Pi * mouth * mouth) - 2 * Rim(2 * (wide + high) - 80, 10, edge);
        Assert.Equal(sheet + columns * rows * cup, volume, 2);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void ABracketHasALeaningBossAFullRoundAndRoundsThatCross()
    {
        // Each checked against a count of points on a 0.1 mm grid, which is good to about one part in 50 000.
        foreach (var (use, counted) in new[] { ("lean: 32deg, web: 11mm, rib: 23mm, inner: 26mm, reach: 146mm, fillet: 2mm", 278412.3), ("lean: 22deg, web: 14mm, rib: 19mm, inner: 16mm, reach: 164mm, fillet: 3mm", 322528.5) })
            Assert.InRange(Volume(Fixture("pivot-bracket", $"PivotBracket<{use}>")) / counted, 1 - 3e-5, 1 + 3e-5);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)] // Half the height: the two rounds make one.
    public void ThePlateOfARoundedOutlineTakesRoundRims(double round) => Assert.Equal(4 * (40 * 30 - (4 - double.Pi) * 25) - 2 * Rim(100, 5, round), Volume(Part(
        "Profile Outline = RoundedRect2 { center: [0mm, 0mm]; size: [40mm, 30mm]; radius: 5mm }", FormattableString.Invariant($"Extrude Plate {{ profile: Outline; from: 0mm; to: 4mm; round: {round}mm }}"), "Part.Plate")), 5);

    [Fact]
    public void AVolumeWithARecessIsNoCommonInsideOfItsSides() => Assert.Equal(10 * (20 * 20 - 10 * 10) - 10 * double.Pi * 4, Volume(Part(
        "Concept Struct Lines on XY { Polygon2 Ell { points: [[0mm, 0mm], [20mm, 0mm], [20mm, 10mm], [10mm, 10mm], [10mm, 20mm], [0mm, 20mm]] } } Profile Corner using Lines { Loop Outer { Ell |> TraceLoop } }",
        "Extrude Angle { profile: Corner; from: 0mm; to: 10mm } Cylinder Hole { axis: Axis([5mm, 5mm, 0mm], +Z); radius: 2mm; from: 0mm; to: 10mm }", "Except(Part.Angle, Part.Hole)")), 5);

    [Fact]
    public void ARoundRunsRoundASquarePostAndIsMitredAtItsCorners() => Assert.Equal(4000 + 1000 + 40 * Sliver * 4 + 4 * 8 * (5 / 3d - double.Pi / 2), Volume(Part("",
        "Box Plate { min: [-10mm, -20mm, 0mm]; max: [10mm, 20mm, 5mm] } Box Post { min: [-5mm, -5mm, 0mm]; max: [5mm, 5mm, 15mm] }", "AnyOf(Part.Plate, Part.Post)",
        "EdgeFinish<Fillet> Toe { where: Post meets Plate; radius: 2mm }")), 1e-4);

    [Fact]
    public void ARoundIsAddedInTheCornerRoundAPostAndTakenOffTheRimOfAHole()
    {
        const string guides = "Box Plate { min: [-20mm, -20mm, 0mm]; max: [20mm, 20mm, 5mm] } Cylinder Post { axis: Main; radius: 6mm; from: 0mm; to: 15mm }", finish = "EdgeFinish<Fillet> Ring { where: Post meets Plate; radius: 2mm }";
        var off = 2 * (0.5 - (double.Pi / 4 - 1 / 3d)) / Sliver; var ring = Sliver * 4 * double.Tau * (6 + off);
        Assert.Equal(8000 + 360 * double.Pi + ring, Volume(Part("", guides, "AnyOf(Part.Plate, Part.Post)", finish)), 5);
        // The hole has a rim on each side.
        Assert.Equal(8000 - 180 * double.Pi - 2 * ring, Volume(Part("", guides.Replace("from: 0mm; to: 15mm", "from: -5mm; to: 15mm"), "Except(Part.Plate, Part.Post)", finish)), 5);
    }

    [Theory]
    [InlineData("Cylinder Pipe { axis: Main; radius: 6mm; from: 0mm; to: 30mm } Cylinder Branch { axis: Axis([0mm, 0mm, 15mm], +X); radius: 4mm; from: 0mm; to: 20mm }", "Pipe meets Branch", "junction-round-inexact")]
    [InlineData("Box Pipe { min: [-9mm, -9mm, 0mm]; max: [9mm, 9mm, 4mm] } Cylinder Branch { axis: Main; radius: 4mm; from: 0mm; to: 20mm }", "Pipe meets Twig", "It has Pipe, Branch")]
    public void WhatCannotBeRoundedIsNamed(string guides, string where, string message) =>
        Assert.Contains(message, Refusal(Part("", guides, "AnyOf(Part.Pipe, Part.Branch)", $"EdgeFinish<Fillet> Ring {{ where: {where}; radius: 1mm }}")));

    [Fact]
    public void AGridLaysOutPointsAboutItsCenter() => Assert.Equal(40 * 30 * 4 - 6 * 4 * double.Pi * 4, Volume(Part("",
        """
        Box Plate { min: [-20mm, -15mm, 0mm]; max: [20mm, 15mm, 4mm] }
        Points<Point3> Sites { Grid { center: [0mm, 0mm, 0mm]; pitch: [12mm, 14mm]; columns: 3; rows: 2 } }
        Pattern Holes over Part.Sites { site => Cylinder Hole { axis: Axis(site, +Z); radius: 2mm; from: 0mm; to: 4mm } }
        """, "Except(Part.Plate, Part.Holes)")), 5);

    [Fact]
    public void AStaticMayUseTheSineOfAnother() => Assert.Equal(20 * double.Cos(double.Pi / 12) * 10 * 5, Volume("""
        Model Probe {
            units: mm
            Static lean: Angle = 30deg
            Static wide: Length = 20mm * Cos(lean / 2)
            Profile Outline = RoundedRect2 { center: [0mm, 0mm]; size: [wide, 10mm]; radius: 0mm }
            Extrude Body { profile: Outline; from: 0mm; to: 5mm }
        }
        """), 5);

    [Fact]
    public void ASideThatAPolygonHasNotIsAnsweredWithThoseItHas() => Assert.Contains("Vertex0_Vertex1, Vertex1_Vertex2, Vertex2_Vertex0", Refusal("""
        Model Probe {
            units: mm
            Concept Struct Lines on XY { Polygon2 Three { points: [[0mm, 0mm], [9mm, 0mm], [0mm, 9mm]] } }
            Profile Outline using Lines { Loop Outer { Three.Vertex1_Vertex2 |> Three.Vertex2_Vertex3 |> Three.Vertex3_Vertex1 |> Close } }
            Extrude Body { profile: Outline; from: 0mm; to: 5mm }
        }
        """));
}
