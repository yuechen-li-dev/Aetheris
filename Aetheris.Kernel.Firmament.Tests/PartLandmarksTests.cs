using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Decompile;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>An imported part read back as construction geometry, and a rebuild scored against it.</summary>
[Trait("Suite", "Import")]
public sealed class PartLandmarksTests
{
    // A leaning tray with a boss under it, drilled along its rim. Every number here has to come back.
    private const string Tray = """
        Model Tray {
          units: mm
          Polygon2 Edge { points: [[-60mm, -40mm], [60mm, -40mm], [60mm, 20mm], [30mm, 40mm], [-60mm, 40mm]] }
          Profile Body { Loop Outer { Edge |> TraceLoop } }
          Profile Cavity { Loop Outer { Edge |> TraceLoop |> Inset(12mm / Cos(2deg)) } }
          Profile Foot = Rect2 { center: [0mm, 0mm]; size: [40mm, 30mm] }
          Concept Struct Rim { Points<Point2> Sites { A: Point2(-54mm, -34mm); B: Point2(0mm, -34mm); C: Point2(54mm, -34mm); D: Point2(-54mm, 34mm); } }
          Feature Tap(site: Point2) -> Hole<Shaft> { return Hole<Shaft> { on: +Z; center: site; diameter: 4mm; end: ShaftDepth(8mm) } }
          Compose Part {
            Base Shell { profile: Body; from: -40mm; to: 0mm; neutral: 0mm; draft: -2deg; role: Stock }
            Add Pad { profile: Foot; from: -50mm; to: -40mm; draft: 0deg }
            Pocket Inside { on: Top; profile: Cavity; depth: 28mm; draft: 2deg }
          }
          Modify Part {
            Pattern Taps over Rim.Sites { site => Tap(site: site) }
            FINISH
          }
        }
        """;

    private static BrepBody Body(string finish = "", string? source = null)
    {
        var built = FirmamentBuildAndExport.CompileSource((source ?? Tray).Replace("FINISH", finish), "");
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        return Step242Importer.ImportBody(built.Value.StepText).Value;
    }

    private const string FloorRound = "EdgeFinish<Fillet> Floor { on: Inside.Floor; target: Boundary; radius: 5mm }";

    [Theory]
    [InlineData("")]
    [InlineData(FloorRound)] // the rounds come off again: the outline is where the walls would meet
    public void OutlinesComeBackWhereTheyWereDrawn(string finish)
    {
        var part = PartLandmarks.Read(Body(finish))!;
        Assert.Empty(part.Unexplained);
        var shell = part.Blocks[0];
        Assert.True(shell.Material); Assert.Equal(0, shell.Station, 9);
        Assert.All(shell.Walls, wall => Assert.Equal(2, double.Abs(wall.Draft), 6));
        Assert.Equal(new[] { (-60d, -40d), (60d, -40d), (60d, 20d), (30d, 40d), (-60d, 40d) }, shell.Corners.Select(c => (double.Round(c.X, 6) + 0d, double.Round(c.Y, 6) + 0d)));
        var cavity = Assert.Single(part.Blocks, b => b.Offset is not null);
        Assert.False(cavity.Material);
        Assert.Equal(shell.Name, cavity.Offset!.Value.From); Assert.Equal(12, cavity.Offset.Value.Distance, 4);
        if (finish != "") Assert.Equal(5, Assert.Single(cavity.Caps, c => c.Round is not null).Round!.Value, 6);
    }

    [Fact]
    public void TheTextIsConstructionGeometryThatAModelCanUseAsItStands()
    {
        var original = Body(FloorRound); var part = PartLandmarks.Read(original)!;
        var text = LandmarkWriter.Write(part, "tray.step", original.Topology.Faces.Count());
        Assert.Contains("maybe a hollow: all 5 flat walls run 12 mm from the walls of Block1.", text);
        Assert.Contains("maybe laid out from Block1Outline: 4 of 4 sit 6 mm from its sides.", text);
        Assert.Contains("Every face is explained", text);
        var foot = Assert.Single(part.Blocks, b => b.Material && b.Name != "Block1").Name;
        var rebuilt = Body(source: "Model Again {\n units: mm\n" + text + $$"""
            Profile Body using Block1 { Loop Outer { Block1Outline |> TraceLoop } }
            Profile Cavity using Block1 { Loop Outer { Block1Outline |> TraceLoop |> Inset(12mm / Cos(2deg)) } }
            Profile Foot using {{foot}} { Loop Outer { {{foot}}Outline |> TraceLoop } }
            Feature Tap(site: Point2) -> Hole<Shaft> { return Hole<Shaft> { on: +Z; center: site; diameter: 4mm; end: ShaftDepth(8mm) } }
            Compose Part {
              Base Shell { profile: Body; from: -40mm; to: 0mm; neutral: 0mm; draft: -2deg; role: Stock }
              Add Pad { profile: Foot; from: -50mm; to: -40mm; draft: 0deg }
              Pocket Inside { on: Top; profile: Cavity; depth: 28mm; draft: 2deg }
            }
            Modify Part { Pattern Taps over Hole1.Sites { site => Tap(site: site) } {{FloorRound}} }
            }
            """);
        var report = LandmarkCheck.Run(part, rebuilt)!;
        Assert.True(report.SourceCovered > .9999 && report.RebuildCovered > .9999, LandmarkCheck.Write(report));
    }

    [Fact]
    public void WhatIsMissingAndWhatIsTooMuchAreBothNamed()
    {
        var part = PartLandmarks.Read(Body(FloorRound))!;
        var report = LandmarkCheck.Run(part, Body())!;
        Assert.Equal("round", report.Landmarks[0].Landmark);
        Assert.True(report.Landmarks[0].Share < .2);
        Assert.True(report.RebuildCovered < .999);
        Assert.Equal(1, report.Landmarks.Single(s => s.Landmark == "Hole1").Share, 9);
        Assert.Equal(1, report.Landmarks.Single(s => s.Landmark == "Block1 wall").Share, 9);
    }

    [Fact]
    public void UprightCornersOfOneOperationAreWhereItMeetsItself()
    {
        var part = PartLandmarks.Read(Body("EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 4mm }"))!;
        Assert.All(part.Blocks[0].Radii, r => Assert.Equal(4, r!.Value, 6));
        // Rims and the cavity's own corners keep their edges.
        Assert.All(part.Blocks.Single(b => b.Offset is not null).Radii, r => Assert.Null(r));
        Assert.Empty(part.Rounds);
    }

    [Theory]
    [InlineData("-54mm, -34mm", "0mm, 0mm", "covers a hole", false)] // drilled in the floor, clear of the round
    [InlineData("-54mm, -34mm", "-44.5mm, 0mm", "covers a hole", true)] // its whole mouth lies under the round
    [InlineData("-54mm, -34mm", "-57.9mm, 0mm", "a leaning wall comes within the drill", true)] // breaks out of the edge
    public void ADrillClearsLeaningWallsAndRoundsOrIsRefused(string was, string now, string reason, bool refused)
    {
        var built = FirmamentBuildAndExport.CompileSource(Tray.Replace(was, now).Replace("FINISH", FloorRound), "");
        Assert.Equal(!refused, built.IsSuccess);
        if (refused) Assert.Contains(built.Diagnostics, d => d.Message.Contains(reason, StringComparison.Ordinal));
        else Assert.True(Step242Importer.ImportBody(built.Value.StepText).IsSuccess);
    }

    [Fact]
    [Trait("Category", "SlowCorpus")]
    public void TheDraftedCastingIsFullyExplainedAndRebuilt()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent;
        var part = PartLandmarks.Read(Step242Importer.ImportBody(File.ReadAllText(Path.Combine(root!.FullName, "testdata/step242/nist/CTC/nist_ctc_02_asme1_ap242-e2.stp"))).Value)!;
        Assert.Empty(part.Unexplained); Assert.Equal(11, part.Blocks.Count);
        Assert.Equal((250d, 400d), part.Blocks[0].Corners.Select(c => (double.Round(c.X, 6), double.Round(c.Y, 6))).Single(c => c.Item1 > 0 && c.Item2 == 400));
        var fixture = Path.Combine(root.FullName, "fixtures/Regression/Decompile/ctc-02.firmament");
        var report = LandmarkCheck.Run(part, Body(source: File.ReadAllText(fixture)))!;
        Assert.InRange(report.SourceCovered, .999, 1); Assert.InRange(report.RebuildCovered, .998, 1);
        foreach (var done in new[] { "Block1 wall", "Opening2 wall", "Block3 wall", "Opening6 wall", "Opening9 wall", "Opening4 wall", "Block5 wall", "Oval1 wall", "Turned1", "Turned2",
            "Block7 wall", "Block8 wall", "Block10 wall", "Block11 wall", "Hole1", "Hole2", "Hole3", "Hole4", "Hole5", "Hole6", "Hole7", "Hole10" })
            Assert.True(report.Landmarks.Single(s => s.Landmark == done).Share > .999, done);
    }
}
