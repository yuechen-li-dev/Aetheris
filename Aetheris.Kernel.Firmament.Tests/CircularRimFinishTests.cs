using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Step242;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>A chamfer or fillet on a circular rim, in every way a body can have one, against the closed-form volume.</summary>
[Trait("Suite", "EdgeFinish")]
public sealed class CircularRimFinishTests
{
    private const string Ring = "Profile ring = Circle2 { center: [0mm, 0mm]; radius: 22mm }";
    private const string Plate = "Profile plan = Rect2 { center: [0mm, 0mm]; size: [100mm, 60mm] }";
    private const string Bore = "Hole<Shaft> bore { on: +Z; center: [0mm, 0mm]; diameter: 30mm; end: ThroughAll }";
    private const string Named = "on: face(hub.Top); target: Boundary";
    private const string Direct = "on: hub.Top; target: Boundary";
    private const string Top = "target: ring.Outer; on: Top";
    private const string Bottom = "target: ring.Outer; on: Bottom";
    private const string Host = "face: +Z; target: Boundary";

    private static readonly double Disc = Math.PI * 22 * 22 * 28, Boss = 100 * 60 * 12 + Disc, Hole = Math.PI * 15 * 15;

    private static (string Body, double Volume) Body(string host) => host switch
    {
        "cylinder" => ("Cylinder Body { radius: 22mm; height: 28mm }", Disc),
        "extrude" => (Ring + " Extrude Body { profile: ring; from: 0mm; to: 28mm }", Disc),
        "disc" => (Ring + " Compose Body { Base hub { profile: ring; from: 0mm; to: 28mm; role: Stock } }", Disc),
        "tube" => (Ring + " Compose Body { Base hub { profile: ring; from: 0mm; to: 28mm; role: Stock } " + Bore + " }", Disc - Hole * 28),
        "boss" => (Plate + " " + Ring + " Compose Body { Base plate { profile: plan; from: 0mm; to: 12mm; role: Stock } Boss hub { on: Top; profile: ring; height: 28mm } }", Boss),
        _ => (Plate + " " + Ring + " Compose Body { Base plate { profile: plan; from: 0mm; to: 12mm; role: Stock } Boss hub { on: Top; profile: ring; height: 28mm } " + Bore + " }", Boss - Hole * 40),
    };

    public static TheoryData<string, string, bool> Rims()
    {
        var data = new TheoryData<string, string, bool>();
        foreach (var fillet in new[] { false, true })
        {
            data.Add("cylinder", Host, fillet);
            foreach (var selector in new[] { Top, Bottom, Host }) data.Add("extrude", selector, fillet);
            foreach (var host in new[] { "disc", "tube" })
                foreach (var selector in new[] { Named, Direct, Top, Bottom, Host }) data.Add(host, selector, fillet);
            foreach (var host in new[] { "boss", "bored boss" })
                foreach (var selector in new[] { Named, Direct, Top }) data.Add(host, selector, fillet);
        }
        return data;
    }

    private static KernelBuild Build(string body, string finishes)
    {
        var result = FirmamentBuildAndExport.CompileSource($"Model M {{ units: mm {body} Modify Body {{ {finishes} }} }}");
        return new(result.IsSuccess ? result.Value.StepText : null, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
    }

    private sealed record KernelBuild(string? Step, string Messages);

    private static double Volume(KernelBuild build)
    {
        Assert.True(build.Step is not null, build.Messages);
        var imported = Step242Importer.ImportBody(build.Step!);
        Assert.True(imported.IsSuccess);
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(imported.Value, out var mass));
        return mass.SignedVolume;
    }

    // The ring a chamfer or fillet of size s removes from a convex rim of radius r; around a hole, sign is -1.
    private static double Removed(double r, double s, bool fillet, int sign = 1)
    {
        var area = fillet ? s * s * (1 - Math.PI / 4) : s * s / 2;
        var offset = fillet ? (s * s * s / 2 - Math.PI * s * s / 4 * (s - 4 * s / (3 * Math.PI))) / area : s / 3;
        return 2 * Math.PI * (r - sign * offset) * area;
    }

    [Theory]
    [MemberData(nameof(Rims))]
    public void RimFinishHasItsExactVolume(string host, string selector, bool fillet)
    {
        var (body, volume) = Body(host);
        var built = Build(body, $"EdgeFinish<{(fillet ? "Fillet" : "Chamfer")}> rim {{ {selector}; {(fillet ? "radius" : "distance")}: 1.5mm }}");
        Assert.Equal(volume - Removed(22, 1.5, fillet), Volume(built), 5);
    }

    [Theory]
    [InlineData("Entry", false)]
    [InlineData("Exit", false)]
    [InlineData("Entry", true)]
    public void HoleRimFinishHasItsExactVolume(string rim, bool fillet)
    {
        var (body, volume) = Body("bored boss");
        var built = Build(body, $"EdgeFinish<{(fillet ? "Fillet" : "Chamfer")}> lead {{ target: bore.{rim}; {(fillet ? "radius" : "distance")}: 1mm }}");
        Assert.Equal(volume - Removed(15, 1, fillet, -1), Volume(built), 5);
    }

    [Theory]
    [InlineData("Rect2 { center: [0mm, 0mm]; size: [30mm, 20mm] }", 77951.33333333333)]
    [InlineData("RoundedRect2 { center: [0mm, 0mm]; size: [30mm, 20mm]; radius: 4mm }", 77817.1356515112)]
    public void NamedCapChamferFollowsStraightAndArcRims(string outline, double expected)
    {
        var built = Build($"{Plate} Profile pad = {outline} Compose Body {{ Base plate {{ profile: plan; from: 0mm; to: 12mm; role: Stock }} Boss hub {{ on: Top; profile: pad; height: 10mm }} }}",
            $"EdgeFinish<Chamfer> rim {{ {Named}; distance: 1mm }}");
        Assert.Equal(expected, Volume(built), 5);
    }

    [Fact]
    public void PedestalTakesARimChamferAndAFootFilletTogether()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent;
        var build = FirmamentBuildAndExport.CompileSource(File.ReadAllText(Path.Combine(root!.FullName, "fixtures/Regression/Chamfer/round-boss-rim.firmament")));
        Assert.True(build.IsSuccess, string.Join("; ", build.Diagnostics.Select(d => d.Message)));
        Assert.Equal(83721.52019036701, Volume(new(build.Value.StepText, "")), 5);
        var kinds = build.Value.RuntimeBody!.Geometry.Surfaces.Select(s => s.Value.Kind).ToArray();
        Assert.Contains(SurfaceGeometryKind.Cone, kinds);
        Assert.Contains(SurfaceGeometryKind.Torus, kinds);
    }

    [Theory]
    [InlineData("EdgeFinish<Chamfer> rim { target: ring.Outer; on: Top; distance: 23mm }", "distance 23 mm does not fit")]
    [InlineData("EdgeFinish<Chamfer> rim { target: ring.Outer; on: Top; distance: 0mm }", "needs one positive distance")]
    [InlineData("EdgeFinish<Fillet> a { target: ring.Outer; on: Top; radius: 1mm } EdgeFinish<Chamfer> b { on: face(hub.Top); target: Boundary; distance: 1mm }", "different size or kind")]
    [InlineData("EdgeFinish<Chamfer> foot { target: ring.Outer; on: Bottom; distance: 1mm }", "where: Base meets Boss")]
    [InlineData("EdgeFinish<Chamfer> rim { on: Top; distance: 1mm }", "target: section.Outer")]
    public void UnusableRimFinishSaysWhatToWrite(string finishes, string expected)
    {
        var built = Build(Body("boss").Body, finishes);
        Assert.Null(built.Step);
        Assert.Contains(expected, built.Messages, StringComparison.Ordinal);
    }
}
