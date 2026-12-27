using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>What a fabricator does to a member beside sawing it: drill it, and cope its end to a round one.</summary>
[Trait("Suite", "Assembly")]
public sealed class MemberHoleAndCopeTests
{
    private const string Square = "Rect2 O { center: [0mm,0mm]; size: [40mm,40mm] } Profile S { Loop Outer { O |> TraceLoop } Loop Inner { O |> TraceLoop |> Inset(3mm, Round) } }",
        Bar = "Rect2 O { center: [0mm,0mm]; size: [40mm,40mm] } Profile S { Loop Outer { O |> TraceLoop } }",
        Round = "Circle2 O { center: [0mm,0mm]; radius: 20mm } Circle2 I { center: [0mm,0mm]; radius: 17mm } Profile S { Loop Outer { O |> TraceLoop } Loop Inner { I |> TraceLoop } }";
    private const string Miters = "from: Ends.A; to: Ends.B", Across = "Hole<Shaft> H { on: face(Body.Side(\"profile:S.Outer.Bottom\")); center: [20mm, 100mm]; diameter: 8mm; end: ThroughAll }";

    private static string Part(string shape, string ends, string features, string axis = "[0, 1, 0]", string radius = "25mm") => $$"""
        Model M {
          units: mm
          {{shape}}
          Concept Struct Ends {
            Plane A { origin: [0mm,0mm,0mm]; normal: [-1,0,1] }
            Plane B { origin: [0mm,0mm,200mm]; normal: [1,0,1] }
            Axis Along { origin: [0mm,0mm,200mm]; direction: {{axis}} }
            Cylinder Runner { axis: Along; radius: {{radius}} }
          }
          Extrude Body { profile: S; {{ends}} }
          Modify Body { {{features}} }
        }
        """;

    /// <summary>The body as the STEP file holds it, after checking that its mesh is closed and faces outward throughout.</summary>
    private static (BrepBody Body, double Volume) Built(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(built.IsSuccess, string.Join("\n", built.Diagnostics.Select(d => d.Message)));
        var body = Step242Importer.ImportBody(built.Value.StepText).Value;
        Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass));
        var signed = 0d;
        foreach (var patch in BrepDisplayTessellator.Tessellate(body).Value.FacePatches)
            for (var i = 0; i < patch.TriangleIndices.Count; i += 3)
            {
                Vector3D P(int at) => patch.Positions[patch.TriangleIndices[i + at]] - Point3D.Origin;
                signed += P(0).Dot(P(1).Cross(P(2))) / 6;
            }
        // One face turned inside out would move this by far more than the chords do.
        Assert.Equal(mass.AbsoluteVolume, signed, mass.AbsoluteVolume * 0.01);
        return (body, mass.AbsoluteVolume);
    }

    private static void Refused(string source, string code)
    {
        var built = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, d => (d.Source + d.Message).Contains(code, StringComparison.Ordinal));
    }

    [Fact]
    public void AHoleGoesThroughBothWallsOfATube_AndThroughNextStopsAtTheFirst()
    {
        double tube = 444 * 200, wall = Math.PI * 16 * 3;
        foreach (var ends in new[] { "from: 0mm; to: 200mm", Miters })
        {
            Assert.Equal(tube - 2 * wall, Built(Part(Square, ends, Across)).Volume, 1e-3);
            Assert.Equal(tube - wall, Built(Part(Square, ends, Across.Replace("ThroughAll", "ThroughNext"))).Volume, 1e-3);
        }
        // The far wall already has an opening when the second hole reaches it.
        Assert.Equal(tube - 4 * wall, Built(Part(Square, Miters, Across + Across.Replace("Shaft> H", "Shaft> G").Replace("100mm", "130mm"))).Volume, 1e-3);
    }

    [Fact]
    public void ASlopedBodyTakesHolesAlongItAndCloseToItsCuts()
    {
        // At x = 5 the two 45 degree cuts leave 190 mm.
        Assert.Equal(1600 * 200 - Math.PI * 16 * 190, Built(Part(Bar, Miters, "Hole<Shaft> H { on: +Z; center: [5mm, 3mm]; diameter: 8mm; end: ThroughAll }")).Volume, 0.02);
        // The cut runs from 14 mm away at the edge of this hole.
        Built(Part(Square, Miters, Across.Replace("100mm", "16mm")));
        Refused(Part(Square, Miters, Across.Replace("20mm, 100mm", "33mm, 16mm")), "clearance-must-be-at-least-0.01mm");
        Refused(Part(Bar, Miters, "Hole<Shaft> H { on: +Z; center: [5mm, 3mm]; diameter: 8mm; end: Blind(10mm) }"), "profile-extrusion-end-unsupported");
    }

    /// <summary>The integral of the height of a level round of radius R over a disk about its middle.</summary>
    private static double Under(double disk, double round)
    {
        const int n = 20000; var sum = 0d;
        // x = disk sin t takes the root out of the ends.
        for (var i = 0; i < n; i++) { var t = (-.5 + (i + .5) / n) * Math.PI; var x = disk * Math.Sin(t); sum += 2 * Math.Pow(disk * Math.Cos(t), 2) * Math.Sqrt(round * round - x * x); }
        return sum * Math.PI / n;
    }

    [Theory]
    [InlineData(20, 2)] // equal tubes meet in two half ellipses on each side
    [InlineData(25, 0)]
    public void ARoundTubeIsCopedToARoundMember(double round, int ellipses)
    {
        var (body, volume) = Built(Part(Round, "from: 0mm; to: Ends.Runner", "", radius: $"{round}mm").Replace("Modify Body {  }", ""));
        Assert.Equal(Math.PI * 111 * 200 - Under(20, round) + Under(17, round), volume, 0.05);
        var end = body.Topology.Faces.Single(f => body.TryGetFaceSurfaceGeometry(f.Id, out var s) && s!.Cylinder is { } c && Math.Abs(c.Axis.ToVector().Y) > 0.9);
        var curves = end.LoopIds.SelectMany(l => body.Topology.GetLoop(l).CoedgeIds).Select(c => body.Geometry.GetCurve(body.Bindings.GetEdgeBinding(body.Topology.GetCoedge(c).EdgeId).CurveGeometryId)).ToArray();
        Assert.Equal(ellipses, curves.Count(c => c.Ellipse3 is not null));
        // Every end curve lies on the round member.
        foreach (var spline in curves.Where(c => c.BSpline3 is not null).Select(c => c.BSpline3!.Value))
            for (var i = 0; i <= 200; i++)
            {
                var p = spline.Evaluate(spline.DomainStart + (spline.DomainEnd - spline.DomainStart) * i / 200);
                Assert.Equal(round, Math.Sqrt(p.X * p.X + (p.Z - 200) * (p.Z - 200)), 2e-7);
            }
    }

    [Fact]
    public void AFlatWalledTubeIsCopedInLinesAndConics()
    {
        // Walls along the round end in lines, walls across it in arcs.
        double strip(double half) { const int n = 20000; var s = 0d; for (var i = 0; i < n; i++) { var x = -half + (i + .5) * 2 * half / n; s += Math.Sqrt(625 - x * x); } return s * 2 * half / n * 2 * half; }
        var (body, volume) = Built(Part(Square, "from: 0mm; to: Ends.Runner", "").Replace("Modify Body {  }", ""));
        Assert.Equal(444 * 200 - strip(20) + strip(17), volume, 0.01);
        Assert.DoesNotContain(body.Geometry.Curves, c => c.Value.BSpline3 is not null);
        // The far side of a slanting round is never taken for the near one.
        Assert.True(Built(Part(Square, "from: 0mm; to: Ends.Runner", "", "[0.4, 1, 0.5]", "40mm").Replace("Modify Body {  }", "")).Volume < 444 * 175);
    }

    [Theory]
    [InlineData("[0, 1, 0]", "19mm", "profile-extrusion-end-misses")]
    [InlineData("[0, 0, 1]", "25mm", "profile-extrusion-end-parallel")]
    [InlineData("[0, 1, 0]", "0mm", "profile-extrusion-end-unresolved")]
    public void ARoundThatCannotEndTheTubeSaysWhy(string axis, string radius, string code) =>
        Refused(Part(Round, "from: 0mm; to: Ends.Runner", "", axis, radius).Replace("Modify Body {  }", ""), code);

    private static AssemblyM1CompilationResult Fixture(string name, Func<string, string>? change = null)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/Canonical/Structural", name + ".firmament"));
        return new AssemblyM1Pipeline().Compile((change ?? (s => s))(File.ReadAllText(path)), path);
    }

    [Fact]
    public void AHandrailIsCopedAndTouches()
    {
        var compiled = Fixture("coped-handrail");
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.All(compiled.Ir!.Contacts, c => { Assert.Equal(AssemblyContactStatus.Touching, c.Status); Assert.True(c.AreaMm2 > 100); });
        Assert.DoesNotContain(compiled.Diagnostics, d => d.Code.Contains("overlap", StringComparison.Ordinal));
        var list = AssemblyCutList.Of(compiled.Ir)!;
        // The two posts are one shape, though the rail passes them at different places.
        var post = Assert.Single(list.Pieces, p => p.Quantity == 2);
        Assert.Equal(900, post.StockLengthMm, 1e-6); Assert.Equal(900 - 24.15, post.FinishedLengthMm, 1e-6);
        Assert.Equal(48.3, post.End.RoundMm); Assert.Equal(AssemblyEndCutKind.Cope, post.End.Cut);
        foreach (var part in compiled.Ir.Instances.Where(i => i.Member is not null))
            Assert.Equal(BrepMassProperties.TryEvaluateExactVolume(compiled.Geometry!.InstanceBodies[part.StableId], out var mass) ? mass.AbsoluteVolume : 0, part.Member!.VolumeMm3, 0.01);
    }

    [Fact]
    public void ADrilledMemberIsMiteredAndWeighsWhatIsLeft()
    {
        var compiled = Fixture("drilled-corner");
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var pieces = AssemblyCutList.Of(compiled.Ir!)!.Pieces;
        Assert.Equal(444 * 600 - 4 * Math.PI * 4.5 * 4.5 * 3, pieces.Single(p => p.Section.StartsWith("DrilledTube", StringComparison.Ordinal)).VolumeMm3, 0.01);
        Assert.Equal(444 * 400, pieces.Single(p => p.Section.StartsWith("SquareTube", StringComparison.Ordinal)).VolumeMm3, 1e-6);
    }

    [Theory]
    [InlineData("diameter: 26.9mm, wall: 2.6mm", "diameter: 60.3mm, wall: 2.6mm", "assembly-member-cope-wide")]
    [InlineData("a: PostA.End; b: Rail; kind: Welded; cut: Cope", "a: PostA.End; b: Rail; kind: Welded; cut: Butt", "assembly-member-cut-curved")]
    [InlineData("a: PostA.End; b: Rail; kind: Welded; cut: Cope", "a: PostA.End; b: Rail.End; kind: Welded; cut: Cope", "assembly-member-cut-primary")]
    [InlineData("Part Rail = RoundTube<diameter: 48.3mm, wall: 3.2mm>> Placement { along: frame.Rail }", "Part Rail = SquareTube<width: 48.3mm, wall: 3.2mm>> Placement { along: frame.Rail }", "assembly-member-cope-flat")]
    public void ACopeSaysWhatItNeeds(string was, string now, string code)
    {
        var compiled = Fixture("coped-handrail", s => { Assert.Contains(was, s); return s.Replace(was, now); });
        Assert.Contains(compiled.Diagnostics, d => d.Severity == AssemblyDiagnosticSeverity.Error && d.Code == code);
    }
}
