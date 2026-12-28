using System.Text.RegularExpressions;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Assembly")]
public sealed class AssemblyRouteTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("route-").FullName;
    public void Dispose() => Directory.Delete(folder, true);

    private static readonly string Skid = Regex.Replace(File.ReadAllText(FirmamentCorpusHarness.ResolveFixtureFullPath("fixtures/Canonical/Piping/pump-skid.firmament")).ReplaceLineEndings("\n"), @" +Corner .*\n", "");

    // Two machines 1.3 m apart that face each other, and whatever stands between them.
    private static string Room(string between, string path = "from: A.Port\n            to: B.Port", string b = "[1500mm, 0mm, 0mm]; rotateLocal: { axis: Z; angle: 180deg }", string require = "Require Clear => Clearance(Run) >= 20mm;", string more = "") => $$"""
        Use Standard.Piping;
        Template<w: Length, d: Length, h: Length> Struct Block { Box Body { size: [w, d, h] } Region Top { faces: [Body.face(+Z)] } expose { Region Top; } }
        Template<r: Length, h: Length> Struct Post { Cylinder Body { radius: r; height: h } }
        Template<w: Length, t: Length, hole: Length>
        Struct Wall {
            Rect2 Out { center: [0mm, 0mm]; size: [w, w] }
            Circle2 Win { center: [120mm, 300mm]; diameter: hole }
            Profile Section { Loop Outer { Out |> TraceLoop } Loop Inner { Win |> TraceLoop } }
            Extrude Body { profile: Section; from: 0mm; to: t }
        }
        Assembly Top {
            Concept Struct lines {
                Path3 Main {
                    {{path}}
                }
            }
            {{require}}
            <Assembly Top>
                <Part A = EquipmentBlock<width: 200mm, depth: 200mm, height: 400mm, port: 200mm>> Placement { from: Origin; to: World } </Part>
                <Part B = EquipmentBlock<width: 200mm, depth: 200mm, height: 400mm, port: 200mm>> Placement { from: Origin; to: World; translateLocal: {{b}} } </Part>
                {{between}}
                <Assembly Run = PipeRun<spec: NPS_1_Sch40>> Placement { along: lines.Main } </Assembly>
            </Assembly>
            {{more}}
        }
        """;
    private static string At(double x, double y, double z, string turn = "") => $"Placement {{ from: Origin; to: World; translateLocal: [{x}mm, {y}mm, {z}mm]{turn} }} </Part>";
    private static readonly string Post = "<Part P = Post<r: 100mm, h: 900mm>> " + At(700, 20, 0);

    private AssemblyRouteResult Route(string source, string path = "lines.Main", double? clearance = null, (string, string)? between = null, double? above = null)
    {
        var file = Path.Combine(folder, "room.firmament"); File.WriteAllText(file, source);
        var result = AssemblyRoute.Find(file, path, clearance, between, above); Assert.Equal(source, File.ReadAllText(file)); return result;
    }
    private AssemblyRouteResult Routed(string source, string path = "lines.Main", double? clearance = null, (string, string)? between = null)
    { var result = Route(source, path, clearance, between); Assert.True(result.Source is not null, result.Error); return result; }
    private static AssemblyM1CompilationResult Built(string source)
    { var result = new AssemblyM1Pipeline().Compile(source, "room.firmament"); Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message))); return result; }

    [Fact]
    public void TwoPipesAreRoutedOneAfterTheOtherAndFollowTheirMachines()
    {
        // The way across is straight through the motor for both of them.
        var one = Routed(Skid, "lines.Supply"); var both = Routed(one.Source!, "lines.Return");
        Assert.Equal([
            "Corner Front { at: Pump.Low.At(0mm, 0mm, 48mm) }",
            "Corner Right { at: Point3(Pump.Low.X + 48mm, -157mm, Pump.Low.Z) }",
            "Corner Back { at: Point3(Tank.High.X - 303mm, -157mm, Pump.Low.Z) }",
            "Corner Right2 { at: Tank.High.At(0mm, 0mm, 303mm) }"], one.Lines);
        Assert.True(one.LeastMm >= 30); Assert.Equal("PumpSkid.Motor", one.Nearest);
        // The clearance came from the Require. The path is 900 + 2 x 77 less what four elbows save.
        Assert.Equal((30, 900 + 2 * 77 - 4 * (2 - Math.PI / 2) * 38), (one.ClearanceMm, Math.Round(one.LengthMm, 3)), (x, y) => x.Item1 == y.Item1 && Math.Abs(x.Item2 - y.Item2) < 1e-3);
        Built(both.Source!);
        // Again changes nothing. Moving the tank does not break it.
        Assert.Equal(both.Source, Routed(both.Source!, "lines.Supply").Source);
        Built(both.Source!.ReplaceRequired("[1200mm, 0mm, 0mm]", "[1350mm, 0mm, 0mm]"));
    }

    [Fact]
    public void ItGoesThroughAnOpeningThatIsWideEnough()
    {
        var wall = "<Part W = Wall<w: 3000mm, t: 40mm, hole: {0}mm>> " + At(700, 0, 0, "; rotateLocal: { axis: Y; angle: 90deg }");
        var through = Routed(Room(wall.Replace("{0}", "160", StringComparison.Ordinal))); Assert.InRange(through.LeastMm!.Value, 20, 25); Assert.InRange(through.LengthMm, 1300, 2500);
        // 33.4 + 2 x 20 does not go through 70, so it has to go all the way round.
        Assert.True(Routed(Room(wall.Replace("{0}", "70", StringComparison.Ordinal))).LengthMm > 3500);
    }

    [Fact]
    public void ItMeasuresTheSolidAndNotTheBoxRoundIt()
    {
        // A turned block of 300 mm is 410 wide across, and round a post there is room at the corners of its box.
        var turned = Routed(Room("<Part P = Block<w: 300mm, d: 300mm, h: 900mm>> " + At(700, 20, 0, "; rotateLocal: { axis: Z; angle: 30deg }")));
        Assert.InRange(turned.LeastMm!.Value, 20, 21.5);
        Assert.InRange(Routed(Room(Post)).LeastMm!.Value, 20, 21.5);
    }

    [Fact]
    public void ASlantedPortGetsACornerInFrontOfIt()
    {
        var slanted = Routed(Room("", b: "[1500mm, 300mm, 0mm]; rotateLocal: { axis: Z; angle: 150deg }"));
        Assert.Contains("B.Port.At(0mm, 0mm, 69mm)", slanted.Lines[^1]);
        Assert.Equal(3, slanted.Lines.Count); Built(slanted.Source!);
    }

    [Fact]
    public void OnlyWhatIsBetweenChanges()
    {
        const string path = """
            from: A.Port
                        Corner Up { at: A.Port.At(0mm, 0mm, 100mm) } // a riser
                        Corner Over_ { at: Point3(200mm, 0mm, 600mm); radius: 60mm }
                        Corner Old { at: Point3(700mm, 0mm, 600mm) }
                        Corner Down { at: Point3(1300mm, 0mm, 600mm) }
                        Corner In { at: B.Port.At(0mm, 0mm, 100mm) }
                        to: B.Port
            """;
        var room = Room(Post, path); var result = Routed(room, between: ("Over_", "Down"));
        Assert.DoesNotContain("Corner Old", result.Source); Assert.Contains("Corner Up { at: A.Port.At(0mm, 0mm, 100mm) } // a riser", result.Source);
        // The new corners stand between the two, on lines of their own. Up and Down are taken.
        Assert.Matches(@"radius: 60mm \}\r?\n( +Corner [A-Z][a-z]+\d? \{ at: Point3\(.*\r?\n)+ +Corner Down ", result.Source);
        Assert.DoesNotMatch(@"\n\s*\n", result.Source![..result.Source!.IndexOf("Require", StringComparison.Ordinal)]);
        Assert.InRange(result.LeastMm!.Value, 20, 60); Built(result.Source!);
        Assert.Contains("'Down' has to come before 'Up'", Route(room, between: ("Down", "Up")).Error);
        Assert.Contains("no step 'Nope'", Route(room, between: ("Up", "Nope")).Error);
    }

    [Fact]
    public void APathOnOneLineAndWindowsLineEndings()
    {
        var one = Routed(Room(Post, "from: A.Port to: B.Port")); Assert.Contains("from: A.Port Corner ", one.Source); Built(one.Source!);
        var windows = Routed(Room(Post).ReplaceLineEndings("\r\n")); Assert.DoesNotMatch("[^\r]\n", windows.Source!); Built(windows.Source!);
    }

    [Fact]
    public void WhatTheAssemblySaysTouchesThePipeIsNotInItsWay()
    {
        var clamp = Room("<Part S = Clamp<bore: 33.4mm>> " + At(700, 0, 0), more: "Interface<Contact> Held { a: Run; b: S.Bore; kind: Seated }")
            .ReplaceRequired("<Assembly Run = PipeRun<spec: NPS_1_Sch40>> Placement { along: lines.Main } </Assembly>", "<Part Run = PipeRun<spec: NPS_1_Sch40>> Placement { along: lines.Main } </Part>")
            .ReplaceRequired("Template<r: Length", """
                Template<bore: Length>
                Struct Clamp {
                    Rect2 Out { center: [-200mm, 0mm]; size: [80mm, 80mm] }
                    Circle2 Eye { center: [-200mm, 0mm]; diameter: bore }
                    Profile Section { Loop Outer { Out |> TraceLoop } Loop Inner { Eye |> TraceLoop } }
                    Extrude Body { profile: Section; from: 0mm; to: 30mm }
                    Region Bore { faces: [Body.Side("profile:Section.Inner.Eye_Curve")] }
                    expose { Region Bore; }
                }
                Template<r: Length
                """).ReplaceRequired(At(700, 0, 0), At(700, 0, 0, "; rotateLocal: { axis: Y; angle: 90deg }"));
        var held = Routed(clamp); Assert.Empty(held.Lines);
        Assert.NotEmpty(Routed(clamp.ReplaceRequired("Interface<Contact> Held { a: Run; b: S.Bore; kind: Seated }", "")).Lines);
    }

    [Fact]
    public void AnotherPipeKeepsTheRoomThatItAsksFor()
    {
        var other = Skid.ReplaceRequired("Clearance(Return, Motor) >= 30mm", "Clearance(Return) >= 90mm");
        var both = Routed(Routed(other, "lines.Return").Source!, "lines.Supply"); Built(both.Source!);
    }

    [Theory]
    [InlineData("lines.Nope", null, null, "there is no Path3 'lines.Nope'")]
    [InlineData("Main", null, null, "does not name a path")]
    [InlineData("lines.Main", 700d, null, "nearer than 700 mm")]
    [InlineData("lines.Main", null, 500d, "not above 500 mm")]
    public void Refused(string path, double? clearance, double? above, string why) => Assert.Contains(why, Route(Room(Post), path, clearance, null, above).Error);

    [Fact]
    public void RefusedForWhatTheSourceLacks()
    {
        Assert.Contains("Add --clearance 30mm", Route(Room(Post, require: "")).Error);
        Assert.NotNull(Route(Room(Post, require: ""), clearance: 10).Source);
        Assert.Contains("nothing stands along 'lines.Main'", Route(Room(Post).ReplaceRequired("<Assembly Run = PipeRun<spec: NPS_1_Sch40>> Placement { along: lines.Main } </Assembly>", "").ReplaceRequired("Require Clear => Clearance(Run) >= 20mm;", ""), clearance: 10).Error);
        var follow = Room(Post, "from: A.Port\nCorner Up { at: A.Port.At(0mm, 0mm, 100mm) }\nFollow Tray { along: Rail }\nCorner In { at: B.Port.At(0mm, 0mm, 100mm) }\nto: B.Port").ReplaceRequired("Path3 Main", "Line3 Rail { from: Point3(400mm, 300mm, 500mm); to: Point3(900mm, 300mm, 500mm) }\nPath3 Main");
        Assert.Contains("'Tray' is a Follow", Route(follow).Error);
        Assert.Contains("could not be built", Route(Room("<Part W = Wall<w: 100mm, t: -40mm, hole: 20mm>> " + At(700, 0, 0))).Error);
    }
}
