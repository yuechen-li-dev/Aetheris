using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Diagnostics;

namespace Aetheris.Kernel.Firmament.Tests.Integration;

/// <summary>Rounds that use a face or an edge up: full rounds, risers and lands narrower than the ball needs, strips that
/// end past a short edge. Volumes are closed forms or integrals of the inset outline, which OpenCascade also measures.</summary>
[Trait("Suite", "EdgeFinish")]
public sealed class UsedUpFaceTests
{
    private const string Plate = "Profile Pl = Rect2 { center: [0mm, 0mm]; size: [60mm, 40mm] }\n";
    private const string Base = "Base Plate { profile: Pl; from: 0mm; to: 12mm; role: Stock }\n";
    private const string Foot = "EdgeFinish<Fillet> Foot { where: Rib meets Plate; radius: 3mm }";

    private static string Rect(string size) => $"Profile G = Rect2 {{ center: [0mm, 0mm]; size: [{size}] }}\n";
    private static string Polygon(string name, string points) =>
        $"Concept Struct V{name} on XY {{ Polygon2 E{name} {{ points: [{points}] }} }}\nProfile {name} using V{name} {{ Loop Outer {{ E{name} |> TraceLoop }} }}\n";
    private static string Crest(double radius, string more = "") => $"EdgeFinish<Fillet> Crest {{ on: Rib.Top; target: Boundary; radius: {radius}mm; {more} }}";
    private static string Rib(string profile, string height, string finish, string after = "") =>
        $"Model M {{ units: mm\n{Plate}{profile}Compose Body {{ {Base} Boss Rib {{ on: Top; profile: G; height: {height} }} }}\nModify Body {{ {finish} }}\n{after} }}";

    public static TheoryData<string, string, double> Cases => new()
    {
        { "a full round: quarter spheres and cylinders meet along the crest", Rib(Rect("30mm, 6mm"), "8mm", Crest(3)), 30111.292007 },
        { "a dome", Rib("Profile G = Circle2 { center: [0mm, 0mm]; diameter: 6mm }\n", "8mm", Crest(3)), 28800 + 45 * double.Pi + 18 * double.Pi },
        { "a hemispherical pocket floor", $"Model M {{ units: mm\n{Plate}Profile G = Circle2 {{ center: [0mm, 0mm]; diameter: 6mm }}\nCompose Body {{ {Base} Pocket Slot {{ on: Top; profile: G; depth: 8mm }} }}\nModify Body {{ EdgeFinish<Fillet> Root {{ on: Slot.Floor; target: Boundary; radius: 3mm }} }} }}", 28800 - 63 * double.Pi },
        { "a riser of 2 mm under R4", Rib("Profile G = Circle2 { center: [0mm, 0mm]; diameter: 16mm }\n", "2mm", Crest(4)), 29065.908058 },
        { "a full round on a riser of 2 mm", Rib(Rect("30mm, 6mm"), "2mm", Crest(3)), 29035.338317 },
        { "a short edge of the cap, chamfered", $"Model M {{ units: mm\n{Polygon("Pl", "[-30mm, -20mm], [30mm, -20mm], [30mm, 19mm], [29mm, 20mm], [-30mm, 20mm]")}Compose Body {{ {Base} }}\nModify Body {{ EdgeFinish<Chamfer> Rim {{ on: Plate.Top; target: Boundary; distance: 3mm }} }} }}", 27931.215482 },
        { "flats narrower than the ball needs, on every corner", $"Model M {{ units: mm\n{Polygon("Pl", "[-30mm, -19mm], [-29mm, -20mm], [29mm, -20mm], [30mm, -19mm], [30mm, 19mm], [29mm, 20mm], [-29mm, 20mm], [-30mm, 19mm]")}Compose Body {{ {Base} }}\nModify Body {{ EdgeFinish<Fillet> Skin {{ target: ConvexEdges; radius: 3mm }} }} }}",
            54 * 34 * 6 + 6 * (54 * 34 + 34 * 6 + 54 * 6) + 9 * double.Pi * (54 + 34 + 6) + 36 * double.Pi },
        { "a foot that ends on a slanted wall", $"Model M {{ units: mm\n{Polygon("Pl", "[-30mm, -20mm], [30mm, -20mm], [40mm, 20mm], [-30mm, 20mm]")}{Polygon("G", "[-30mm, -5mm], [33.75mm, -5mm], [36.25mm, 5mm], [-30mm, 5mm]")}Compose Body {{ {Base} Boss Rib {{ on: Top; profile: G; height: 10mm }} }}\nModify Body {{ {Foot} }} }}", 37951.084149 },
        { "a foot that ends past a short edge", $"Model M {{ units: mm\n{Polygon("Pl", "[-30mm, -20mm], [30mm, -20mm], [30mm, 6mm], [28.5mm, 7.5mm], [28.5mm, 20mm], [-30mm, 20mm]")}{Rect("60mm, 10mm")}Compose Body {{ {Base} Boss Rib {{ on: Top; profile: G; height: 10mm }} }}\nModify Body {{ {Foot} }} }}",
            12 * (2400 - 1.5 * 12.5 - 1.125) + 6000 + 9 * (1 - double.Pi / 4) * 60 + ShortEdgeLoss() },
    };

    // The fillet's height a mm out from the wall, over the width the plate still has there.
    private static double ShortEdgeLoss()
    {
        const int n = 200000; var sum = 0d;
        for (var i = 0; i < n; i++)
        {
            var a = 3d * (i + 0.5) / n; var height = 3 - double.Sqrt(9 - (3 - a) * (3 - a));
            sum += height * (60 - double.Clamp(a - 1, 0, 1.5)) * 3 / n;
        }
        return sum;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Builds_ClosedAndExact(string what, string source, double volume)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, what + ": " + string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var body = Aetheris.Kernel.Core.Step242.Step242Importer.ImportBody(built.Value.StepText).Value;
        Assert.All(body.Topology.Coedges.GroupBy(c => c.EdgeId), uses => Assert.Equal(2, uses.Count()));
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var exact));
        Assert.InRange(exact.AbsoluteVolume, volume - 0.005, volume + 0.005);
    }

    [Fact]
    public void Reports_WhatWasUsedUp_UntilItIsAccepted()
    {
        var unstated = Assert.Single(Diagnose(Rib(Rect("30mm, 6mm"), "2mm", Crest(3))));
        Assert.Equal(KernelDiagnosticSeverity.Warning, unstated.Severity);
        Assert.Contains("uses up Rib.Top, which survives below 3 mm and Rib.Wall, which survives below 2 mm", unstated.Message);
        Assert.Contains("add mayConsume: [Rib.Top, Rib.Wall]", unstated.Message);
        Assert.Empty(Diagnose(Rib(Rect("30mm, 6mm"), "2mm", Crest(3, "mayConsume: [Rib.Top, Rib.Wall]"))));
        // A face that may go and does not is no error: a Template can build either way.
        Assert.Empty(Diagnose(Rib(Rect("30mm, 20mm"), "8mm", Crest(3, "mayConsume: [Rib.Top]"))));
    }

    [Theory]
    [InlineData("Datum A { target: face(Rib.Top) }", "Datum A")]
    [InlineData("Reference H { between: [face(Rib.Top), face(-Z)] }", "Reference H")]
    public void AFaceStillReferredTo_IsAnError_EvenWhenAccepted(string pmi, string user)
    {
        var refused = Assert.Single(Diagnose(Rib(Rect("30mm, 6mm"), "8mm", Crest(3, "mayConsume: [Rib.Top]"), $"Pmi {{ {pmi} }}")));
        Assert.Equal(KernelDiagnosticSeverity.Error, refused.Severity);
        Assert.Contains($"uses up Rib.Top, which {user} refers to", refused.Message);
    }

    [Theory]
    [InlineData("6.02mm", "leaves only a sliver of Rib.Top, 0.02 mm wide", KernelDiagnosticSeverity.Warning)]
    [InlineData("5mm", "the largest that fits is 2.5 mm, which uses a face up whole", KernelDiagnosticSeverity.Error)]
    public void NearTheLimit_SaysSo(string width, string expected, KernelDiagnosticSeverity severity)
    {
        var found = Assert.Single(Diagnose(Rib(Rect($"30mm, {width}"), "8mm", Crest(3))));
        Assert.Equal(severity, found.Severity);
        Assert.Contains(expected, found.Message);
    }

    [Theory]
    [InlineData("mayConsume: true", "mayConsume takes a list of faces")]
    [InlineData("mayConsume: [Rob.Top]", "'Rob.Top', which is not a face of Compose Body")]
    public void MayConsume_NamesFacesOfTheCompose(string field, string expected) =>
        Assert.Contains(expected, Assert.Single(Diagnose(Rib(Rect("30mm, 6mm"), "8mm", Crest(3, field)))).Message);

    /// <summary>The ball may dip through the far side of a thin plate: what it cuts away does not.</summary>
    [Fact]
    public void ABallLargerThanHalfThePlate_Fits() =>
        Assert.Empty(Diagnose("Model M { units: mm\nProfile G = Circle2 { center: [0mm, 0mm]; diameter: 20mm }\nCompose Body { Base Rib { profile: G; from: 0mm; to: 2mm; role: Stock } }\nModify Body { "
            + Crest(1.5) + " } }"));

    private static IReadOnlyList<KernelDiagnostic> Diagnose(string source) => FirmamentBuildAndExport.CompileSource(source).Diagnostics;
}
