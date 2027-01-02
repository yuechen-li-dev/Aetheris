using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Features on one flat face of a finished Compose, rounds that follow a wall both ways, and a hollow body's
/// inside rounds. Volumes are compared with their closed forms.</summary>
[Trait("Suite", "Profile")]
public sealed class FaceFeatureTests
{
    private static BrepBody Body(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source, "");
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        // Measured on what was written: the file has to hold the rounds exactly, and its trims are what the integral runs on.
        using var exact = Step242Importer.PreserveRationalSurfaces();
        var read = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(read.IsSuccess);
        return read.Value;
    }

    private static double Volume(BrepBody body)
    {
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
        Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent && mass.SignedVolume > 0);
        return mass.SignedVolume;
    }

    private static void Refused(string source, string reason)
    {
        var built = FirmamentBuildAndExport.CompileSource(source, "");
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(reason, StringComparison.Ordinal));
    }

    private static double Tan(double degrees) => double.Tan(degrees * double.Pi / 180);

    // A block whose +X wall leans by LEAN degrees about its bottom edge, with a plane 12 mm off that edge looking at it.
    private static string Block(string add, string modify = "", string lean = "0deg", string profiles = "") => $$"""
        Model Block {
          units: mm
          Concept Struct Ends {
            Right: Plane { Origin: [62mm, 0mm, 20mm]; Normal: [-1, 0, 0]; Up: [0, 0, 1] }
          }
          Construction Plane RightEnd { Trace: Ends.Right }
          Profile Outline = Rect2 { center: [0mm, 0mm]; size: [100mm, 60mm] }
          Profile Disc = Circle2 { center: [0mm, 0mm]; radius: 10mm }
          Profile Oval = Ellipse2 { center: [0mm, 0mm]; axisLengths: [30mm, 16mm] }
          Profile Square = Rect2 { center: [0mm, 0mm]; size: [12mm, 12mm] }
          Profile Pill = RoundedRect2 { center: [0mm, 0mm]; size: [30mm, 16mm]; radius: 4mm }
          {{profiles}}
          Compose Part {
            Base Stock { profile: Outline; from: 0mm; to: 40mm; draft: {{lean}} }
            {{add}}
          }
          {{(modify.Length == 0 ? "" : $"Modify Part {{ {modify} }}")}}
        }
        """;

    [Fact]
    public void ABossWithAFootRoundIsTheExactFrustumAndRing()
    {
        var plain = Volume(Body(Block("")));
        var boss = Volume(Body(Block("Boss Pad { from: RightEnd; to: Stock; profile: Disc; draft: 3deg }")));
        var (small, large) = (10d, 10 + 12 * Tan(3));
        Assert.Equal(double.Pi * 12 / 3 * (small * small + small * large + large * large), boss - plain, 3);

        var footed = Volume(Body(Block("Boss Pad { from: RightEnd; to: Stock; profile: Disc; draft: 3deg }", "EdgeFinish<Fillet> Foot { where: Pad meets Stock; radius: 2mm }")));
        var (sin, cos) = double.SinCos(3 * double.Pi / 180);
        var centre = large - 2 * Tan(3) + 2 / cos; var top = 2 * (1 - sin);
        double Ring(double y) { var round = centre - double.Sqrt(double.Max(0, 4 - (y - 2) * (y - 2))); var wall = large - y * Tan(3); return double.Pi * (round * round - wall * wall); }
        const int n = 20000; var sum = Enumerable.Range(0, n).Sum(i => Ring((i + .5) * top / n)) * top / n;
        Assert.Equal(sum, footed - boss, 2);
    }

    [Fact]
    public void ABossGrowsToALeaningWall()
    {
        // The leaning wall cuts the cone in an ellipse: a cone on an oblique base less the tip above the flat end.
        var plain = Volume(Body(Block("", lean: "4deg")));
        var boss = Volume(Body(Block("Boss Pad { from: RightEnd; to: Stock; profile: Disc; draft: 3deg }", lean: "4deg")));
        var apex = 62 + 10 / Tan(3); // on the axis, at z = 20
        // Wall: x = 50 - z tan 4. Along the axis the cone is cut at x0; its section there is an ellipse.
        var (sin, cos) = double.SinCos(4 * double.Pi / 180);
        var distance = (apex - 50 + 20 * Tan(4)) * cos;
        var k = Tan(3); var (near, far) = (distance / cos * k / (cos + k * sin), distance / cos * k / (cos - k * sin));
        var major = (near + far) / 2; var offset = (far - near) / 2;
        // Half width square to the slope at the ellipse's centre: the cone's radius there.
        var along = distance / cos; var depthAtCentre = along + offset * sin; var minor = double.Sqrt(depthAtCentre * k * (depthAtCentre * k) - offset * cos * (offset * cos));
        var whole = double.Pi * major * minor * distance / 3; var tip = double.Pi * 100 * (10 / Tan(3)) / 3;
        Assert.Equal(whole - tip, boss - plain, 2);
        foreach (var outline in new[] { "Oval", "Pill" })
            Assert.True(Volume(Body(Block($"Boss Pad {{ from: RightEnd; to: Stock; profile: {outline}; draft: 3deg }}",
                "EdgeFinish<Fillet> Foot { where: Pad meets Stock; radius: 2mm }", "4deg"))) > plain + 12 * double.Pi * 15 * 8);
    }

    [Fact]
    public void ASteppedBoreRunsFromABossOutThroughALeaningWall()
    {
        const string pad = "Boss Pad { from: RightEnd; to: Stock; profile: Disc; draft: 3deg }";
        var solid = Volume(Body(Block(pad, lean: "4deg")));
        var bored = Volume(Body(Block(pad, "Hole<Stepped> Bore { from: RightEnd; center: [0mm, 0mm]; steps: [[12mm, 3mm], [5mm, 20mm], [9mm, Through]] }", "4deg")));
        // The axis leaves at x = -(50 - 20 tan 4); a cylinder cut by a slope holds as much as one cut square at its axis.
        var length = 62 + 50 - 20 * Tan(4) - 23;
        Assert.Equal(double.Pi * (36 * 3 + 6.25 * 20 + 20.25 * length), solid - bored, 3);
    }

    [Theory]
    [InlineData("Boss Pad { from: RightEnd; to: Stock; profile: Disc; draft: 3deg }", "EdgeFinish<Fillet> Foot { where: Pad meets Stock; radius: 15mm }", "The boss")]
    [InlineData("Boss Pad { from: RightEnd; to: Nothing; profile: Disc }", "", "to names the Base or Add")]
    [InlineData("Boss Pad { from: RightEnd; to: Stock; profile: Square }", "", "sharp corner")]
    [InlineData("Boss Pad { from: RightEnd; to: Stock; profile: Disc }", "Hole<Stepped> B { from: RightEnd; center: [0mm, 0mm]; steps: [[24mm, 3mm], [5mm, Through]] }", "mouth may reach")]
    [InlineData("Boss Pad { from: RightEnd; to: Stock; profile: Disc }", "Hole<Stepped> B { from: RightEnd; center: [0mm, 0mm]; steps: [[12mm, 3mm], [5mm, 8mm]] }", "steps from the mouth")]
    public void AFeatureThatDoesNotFitItsFaceSaysWhy(string add, string modify, string reason) => Refused(Block(add, modify), reason);

    private const string Plate = """
        Model Plate {
          units: mm
          Profile Outline = Rect2 { center: [0mm, 0mm]; size: [100mm, 60mm] }
          Profile Window = Rect2 { center: [6mm, 2mm]; size: [20mm, 12mm] }
          Profile Seal = RoundedRect2 { center: [6mm, 2mm]; size: [60mm, 40mm]; radius: 8mm }
          Compose Part {
            Base Stock { profile: Outline; from: 0mm; to: 20mm }
            Remove Opening { profile: Window; from: 0mm; to: 9mm }
          }
          Modify Part { GROOVE }
        }
        """;

    [Theory]
    [InlineData("Bottom")]
    [InlineData("Top")]
    public void AClosedGroovePartsItsFaceAndKeepsWhatIsInside(string side)
    {
        var plain = Volume(Body(Plate.Replace("  Modify Part { GROOVE }\n", "")));
        var body = Body(Plate.Replace("GROOVE", $"Groove<Rectangular> Channel {{ on: face(Stock.{side}); path: Seal.Outer; width: 4mm; depth: 3mm }}"));
        Assert.Equal((2 * (44 + 24) + 2 * double.Pi * 8) * 4 * 3, plain - Volume(body), 3);
        var level = side == "Top" ? 20d : 0d;
        var faces = body.Topology.Faces.Where(f => body.GetFaceSurface(f.Id).Plane is { } p && double.Abs(p.Normal.ToVector().Z) > .9 && double.Abs(p.Origin.Z - level) < 1e-9).ToArray();
        Assert.Equal(2, faces.Length);
        // The window opens in the island, so at the bottom both parts have a hole; at the top only the outer one does.
        Assert.Equal(side == "Top" ? 3 : 4, faces.Sum(f => f.LoopIds.Count));
    }

    [Theory]
    [InlineData("width: 30mm; depth: 3mm", "firmament-")]
    [InlineData("width: 4mm; depth: 12mm", "")]
    public void AGrooveClearsWhatIsUnderIt(string size, string reason)
    {
        var source = Plate.Replace("GROOVE", $"Groove<Rectangular> Channel {{ on: face(Stock.Bottom); path: Seal.Outer; {size} }}");
        if (reason.Length > 0) Refused(source, reason);
        else Assert.True(Volume(Body(source)) > 0); // the window ends at 9 mm, but well inside the ring
    }

    // An L-shaped tray with leaning walls: its waist turns in where the others turn out.
    private static string Tray(string finishes, string hollow = "Compose<Hollow> Tray { wallThickness: 3mm\n openings: [Top]", string extra = "", string after = "") => $$"""
        Model Tray {
          units: mm
          Polygon2 Plan { points: [[0mm, 0mm], [80mm, 0mm], [80mm, 30mm], [35mm, 30mm], [35mm, 60mm], [0mm, 60mm]] }
          Profile Outside { Loop Outer { Plan |> TraceLoop } }
          Profile Cavity { Loop Outer { Plan |> TraceLoop |> Inset(3mm / Cos(2deg)) } }
          Profile Lug = Rect2 { center: [60mm, 15mm]; size: [12mm, 12mm] }
          {{hollow}}
            Base Shell { profile: Outside; from: 0mm; to: 30mm; neutral: 30mm; draft: -2deg }
            {{extra}}
          }
          Modify Tray { {{finishes}} }
          {{after}}
        }
        """;

    private static double[] Radii(BrepBody body) => [.. body.Topology.Faces.Select(f => body.GetFaceSurface(f.Id).Cylinder?.Radius).OfType<double>().Select(r => double.Round(r, 6)).Distinct().Order()];

    [Fact]
    public void AHollowBodysOutsideRoundsCarryThroughItsWall()
    {
        const string corners = "EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 8mm }\n EdgeFinish<Fillet> Heel { on: face(Shell.Bottom); target: Boundary; radius: 8mm }";
        var body = Body(Tray(corners));
        // One wall all the way round: 8 - 3 where it turns out, 8 + 3 at the waist, where it turns in.
        Assert.Equal([5d, 8d, 11d], Radii(body));
        Assert.True(Volume(body) > 0);

        Assert.Equal([7d, 8d], Radii(Body(Tray(corners.Replace("radius: 8mm }\n", "radius: 8mm; inside: 7mm }\n").Replace("Boundary; radius: 8mm", "Boundary; radius: 2mm")))).Where(r => r > 2).ToArray());
        // No larger than the wall: the cavity stays sharp where the wall turns out.
        Assert.Equal([2d, 5d], Radii(Body(Tray(corners.Replace("radius: 8mm", "radius: 2mm")))));
    }

    [Fact]
    public void WhatStaysSolidIsLeftOutOfTheHollowing()
    {
        var tray = Volume(Body(Tray("EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 8mm }")));
        var footed = Volume(Body(Tray("EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 8mm }", extra: "Add Foot { profile: Lug; from: -5mm; to: 0mm; draft: 0deg; hollow: false }")));
        Assert.Equal(12 * 12 * 5, footed - tray, 3);
        Refused(Tray("EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 8mm }", extra: "Add Foot { profile: Lug; from: -5mm; to: 0mm; draft: 0deg }"), "Add hollow: false");
        Refused(Tray("EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 8mm }", "Compose Tray {", "Add Foot { profile: Lug; from: -5mm; to: 0mm; draft: 0deg; hollow: false }"), "compose-hollow-field-invalid");
        Refused(Tray("EdgeFinish<Fillet> Corners { where: Shell meets Shell; radius: 8mm; inside: 5mm }", "Compose Tray {"), "inside belongs to an outside round of a hollow body");
    }

    // A lug out of a wall that narrows downward: its underside leans, and is faced round a hole.
    private const string Lug = """
        Model Bracket {
          units: mm
          Concept Struct Levels {
            Under: Plane { Origin: [60mm, 0mm, -8mm]; Normal: [0.08715574, 0, -0.9961947]; Up: [0, 1, 0] }
            Face: Plane { Origin: [0mm, 0mm, -7mm]; Normal: [0, 0, 1]; Up: [0, 1, 0] }
          }
          Construction Plane Underside { Trace: Levels.Under }
          Construction Plane SpotFloor { Trace: Levels.Face }
          Profile Outline = Rect2 { center: [0mm, 0mm]; size: [80mm, 60mm] }
          Profile Ear = Rect2 { center: [45mm, 0mm]; size: [30mm, 30mm] }
          Compose Part {
            Base Stock { profile: Outline; from: -30mm; to: 0mm; neutral: 0mm; draft: -2deg }
            Add Lug { profile: Ear; from: Underside; to: 0mm; draft: 0deg }
          }
          FINISH
        }
        """;

    [Fact]
    public void ALugStartsOnALeaningPlaneAndTakesASpotface()
    {
        var lug = Volume(Body(Lug.Replace("FINISH", "")));
        // Above the plane z = -8 + tan 5 (x - 60), out of the wall x = 40 + z tan 2, over y = -15..15.
        const int n = 4000; var added = 0d;
        for (var i = 0; i < n; i++)
        {
            var x = 38 + (i + .5) * 22 / n; var under = -8 + Tan(5) * (x - 60);
            var wall = (x - 40) / Tan(2); // the wall reaches x at this height; below it the lug is in the open
            added += double.Max(0, double.Min(0, wall) - under) * 22 / n;
        }
        // For x beyond 40 the whole height stands clear of the wall.
        var stock = Enumerable.Range(0, n).Sum(i => { var z = -(i + .5) * 30 / n; return (80 + 2 * z * Tan(2)) * (60 + 2 * z * Tan(2)) * 30 / n; });
        Assert.InRange(lug - stock - added * 30, -2, 2);

        var faced = Volume(Body(Lug.Replace("FINISH", "Modify Part { Hole<Spotface> Seat { from: SpotFloor; center: [50mm, 0mm]; diameter: 14mm } }")));
        // The floor is above the underside over the whole disc: a cylinder cut by a slope, as high as at its axis.
        Assert.Equal(double.Pi * 49 * (-7 - (-8 + Tan(5) * -10)), lug - faced, 2);
        Refused(Lug.Replace("FINISH", "Modify Part { Hole<Spotface> Seat { from: SpotFloor; center: [52mm, 12mm]; diameter: 14mm } }"), "compose-hole-unfit:Seat");
    }

    [Fact]
    public void RoundsFollowALugIntoItsWallWhateverOrderTheyAreWrittenIn()
    {
        string[] finishes = [
            "EdgeFinish<Fillet> Root { where: Lug meets Stock; radius: 3mm }",
            "EdgeFinish<Fillet> Under { on: face(Lug.Bottom); target: Boundary; radius: 3mm }",
            "EdgeFinish<Fillet> Corners { where: Lug meets Lug; radius: 3mm }"];
        var one = Volume(Body(Lug.Replace("FINISH", $"Modify Part {{ {string.Join("\n", finishes)} }}")));
        var other = Volume(Body(Lug.Replace("FINISH", $"Modify Part {{ {string.Join("\n", finishes.Reverse())} }}")));
        Assert.Equal(one, other, 6);
        Refused(Lug.Replace("FINISH", "Modify Part { EdgeFinish<Fillet> Root { where: Lug meets Stock; radius: 30mm } }"), "firmament-junction-fillet");
    }
}
