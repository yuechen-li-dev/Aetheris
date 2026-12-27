using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Holes that open into other holes, in a block and in a round tube, against volumes worked out without the kernel.</summary>
[Trait("Suite", "Holes")]
public sealed class CrossingHoleTests
{
    private const double Block = 70 * 70 * 90 - double.Pi * 13 * 13 * 90, Ring = double.Pi * (30 * 30 - 13 * 13) * 90;
    private const string Way = "Hole<Shaft> Way { on: +Z; center: Point2(0mm, 0mm); diameter: 26mm; end: ThroughAll }";

    private static string Box(string holes) => $"Model B {{ units: mm\n Box Body {{ size: [70mm, 70mm, 90mm] }}\n Modify Body {{ {holes} }} }}";
    private static string Extruded(string profile, string holes) => $$"""
        Model B {
            units: mm
            Rect2 Square { center: [0mm, 0mm]; size: [70mm, 70mm] }
            Circle2 Pipe { center: [0mm, 0mm]; diameter: 60mm }
            Circle2 Bore { center: [0mm, 0mm]; diameter: 26mm }
            Profile Section { Loop Outer { {{profile}} |> TraceLoop } Loop Inner { Bore |> TraceLoop } }
            Concept Struct L { Front: Plane { origin: [0mm, -40mm, 45mm]; normal: [0, 1, 0]; up: [0, 0, 1] } }
            Construction Plane Ahead { trace: L.Front }
            Compose Body { Base Stock { profile: Section; from: 0mm; to: 90mm } }
            Modify Body { {{holes}} }
        }
        """;

    // What a bore of radius r takes on its way from the flat side of the block, or from the outside of the tube, to the main bore.
    private static double Branch(double r, double aside = 0, double? pipe = null)
    {
        const int n = 4000; var sum = 0d;
        for (var i = 0; i < n; i++)
        {
            var t = double.Pi * (i + 0.5) / n; var y = aside - r * double.Cos(t); var from = pipe is { } p ? double.Sqrt(p * p - y * y) : 35;
            sum += 2 * r * double.Sin(t) * (from - double.Sqrt(double.Max(0, 169 - y * y))) * r * double.Sin(t) * double.Pi / n;
        }
        return sum;
    }

    private static void Holds(string source, double volume)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(source); Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        Assert.Equal(volume, BrepMassProperties.EvaluatePreferredVolume(built.Value.RuntimeBody!).AbsoluteVolume, 2);
        // It also comes back from STEP, and has a closed mesh.
        var again = Step242Importer.ImportBody(built.Value.StepText); Assert.True(again.IsSuccess, string.Join("\n", again.Diagnostics.Select(d => d.Message)));
        Assert.Equal(volume, BrepMassProperties.EvaluatePreferredVolume(again.Value).AbsoluteVolume, 2);
        var body = built.Value.RuntimeBody!; Assert.True(SurfaceMeshIrTessellator.TryBuild(body, SurfaceMeshPolicy.ForMeshExport(body), out var mesh, out var why), why);
        Assert.True(SurfaceMeshIrTessellator.TryLowerToTriangleMesh(mesh, out _, out var report), report.ToString());
    }

    public static TheoryData<string, double> Blocks => new()
    {
        { "Hole<Shaft> Tap { on: +Y; center: Point2(0mm, 45mm); diameter: 15mm; end: ThroughNext }", Block - Branch(7.5) },
        { "Hole<Shaft> Tap { on: +Y; center: Point2(0mm, 45mm); diameter: 15mm; end: ThroughAll }", Block - 2 * Branch(7.5) },
        { "Hole<Shaft> Tap { on: +X; center: Point2(3mm, 45mm); diameter: 15mm; end: ThroughNext }", Block - Branch(7.5, 3) },
        // Of one size, from the side where the seam of the main bore is and from the side beside it.
        { "Hole<Shaft> Tap { on: +X; center: Point2(0mm, 45mm); diameter: 26mm; end: ThroughNext }", Block - Branch(13) },
        { "Hole<Shaft> Tap { on: +Y; center: Point2(0mm, 45mm); diameter: 26mm; end: ThroughNext }", Block - Branch(13) },
        // A drilled depth that ends in the open middle of the main bore.
        { "Hole<Shaft> Tap { on: -Y; center: Point2(2mm, 45mm); diameter: 15mm; end: Blind 35mm }", Block - Branch(7.5, 2) },
        { "Hole<Counterbore> Tap { on: +Y; center: Point2(0mm, 45mm); diameter: 12mm; counterboreDiameter: 20mm; counterboreDepth: 5mm; end: ThroughNext }", Block - Branch(6) - double.Pi * 64 * 5 },
        { "Hole<Countersink> Tap { on: -X; center: Point2(0mm, 45mm); diameter: 12mm; countersinkDiameter: 20mm; countersinkAngle: 90deg; end: ThroughNext }", Block - Branch(6) - double.Pi * 4 * (196 / 3d - 36) },
        // Four round the main bore, whose tops lie on one line of it, and a wider one below.
        { string.Concat(new[] { "+X", "-X", "+Y", "-Y" }.Select((f, i) => $"Hole<Shaft> T{i} {{ on: {f}; center: Point2(0mm, 45mm); diameter: 12mm; end: ThroughNext }} ")) + "Hole<Shaft> Low { on: -Y; center: Point2(0mm, 15mm); diameter: 20mm; end: ThroughNext }", Block - 4 * Branch(6) - Branch(10) },
    };

    [Theory, MemberData(nameof(Blocks))]
    public void AHoleOpensIntoAnotherInABlock(string holes, double volume) => Holds(Box(Way + " " + holes), volume);

    [Fact]
    public void BlindHolesGoIntoTheSideOfABox() =>
        Holds(Box("Hole<Shaft> A { on: +X; center: Point2(10mm, 20mm); diameter: 8mm; end: Blind 25mm } Hole<Shaft> B { on: +X; center: Point2(-10mm, 20mm); diameter: 8mm; end: Blind 25mm; termination: Flat }"),
            70 * 70 * 90 - 2 * double.Pi * 16 * 25 - double.Pi * 16 / 3 * 4 / double.Tan(59 * double.Pi / 180));

    [Fact]
    public void AHoleOpensIntoTheBoreOfAnExtrude() =>
        Holds(Extruded("Square", "Hole<Shaft> A { on: face(Body.Side(\"profile:Section.Outer.Right\")); center: Point2(35mm, 45mm); diameter: 15mm; end: ThroughNext } Hole<Shaft> B { on: face(Body.Side(\"profile:Section.Outer.Left\")); center: Point2(33mm, 45mm); diameter: 12mm; end: ThroughNext }"),
            Block - Branch(7.5) - Branch(6, 2));

    [Theory]
    [InlineData("ThroughNext", 1)]
    [InlineData("ThroughAll", 2)]
    public void AHoleGoesThroughTheWallOfARoundTube(string end, int walls) =>
        Holds(Extruded("Pipe", $"Hole<Shaft> A {{ from: Ahead; center: Point2(0mm, 0mm); diameter: 15mm; end: {end} }}"), Ring - walls * Branch(7.5, 0, 30));

    [Theory]
    [InlineData("center: Point2(9mm, 45mm); diameter: 15mm; end: ThroughNext", "only partly meets")]
    [InlineData("center: Point2(0mm, 45mm); diameter: 40mm; end: ThroughNext", "wider than the round face")]
    [InlineData("center: Point2(0mm, 45mm); diameter: 26mm; end: ThroughAll", "of one size")]
    [InlineData("center: Point2(2mm, 45mm); diameter: 15mm; end: Blind 20mm", "or deeper than 26.126 mm, or use ThroughNext")]
    [InlineData("center: Point2(0mm, 88mm); diameter: 15mm; end: ThroughNext", "runs along a flat face")]
    public void WhatHasNoCleanOpeningIsRefusedWithTheReason(string tap, string says)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(Box(Way + $" Hole<Shaft> Tap {{ on: +Y; {tap} }}")); Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => d.Message.Contains(says, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Box Body { size: [70mm, 70mm, 90mm] }", "on: +Y; center: Point2(0mm, 45mm)")]
    [InlineData("Rect2 R { center: [0mm, 0mm]; size: [70mm, 70mm] } Profile P { Loop Outer { R |> TraceLoop } } Compose Body { Base S { profile: P; from: 0mm; to: 90mm } }", "on: face(Body.Side(\"profile:P.Outer.Top\")); center: Point2(35mm, 45mm)")]
    public void AHoleFromTheTopEndsInTheOneAcrossAndIsNamedByItsWall(string body, string side)
    {
        var source = $$"""
            Model B {
                units: mm
                {{body}}
                Modify Body {
                    Hole<Shaft> Way { {{side}}; diameter: 26mm; end: ThroughAll }
                    Hole<Shaft> Tap { on: +Z; center: Point2(0mm, 0mm); diameter: 15mm; end: ThroughNext }
                }
                Region Port { feature: Body.Tap }
                Pmi { Dimension Bore { target: Port; tolerance: PlusMinus(0mm, 0.1mm) } }
            }
            """;
        // The main bore lies 45 mm down, through 70 mm.
        Holds(source, 70 * 70 * 90 - double.Pi * 169 * 70 - Branch(7.5) - double.Pi * 7.5 * 7.5 * 10);
    }

    [Fact]
    public void TheOrderInWhichHolesAreWrittenDoesNotMatter()
    {
        const string tap = "Hole<Shaft> Tap { on: +Y; center: Point2(0mm, 45mm); diameter: 15mm; end: ThroughNext }";
        Holds(Box(tap + " " + Way), Block - Branch(7.5));
    }
}
