using System.Security.Cryptography;
using System.Text;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Faces of an imported solid move, their neighbours follow, and the source's requirements go with them or refuse.</summary>
[Trait("Suite", "Import")]
public sealed class ImportedFaceMoveTests
{
    // A plate with rounded corners and top rim, a rib standing on it, a wedge-cut end and two holes.
    private static readonly Lazy<string> Bracket = new(() => Step("""
        Model Bracket {
          units: mm
          Rect2 RibBox { center: [0mm, 0mm]; size: [40mm, 8mm] }
          Profile plan = Polygon2 { points: [[-50mm, -30mm], [50mm, -30mm], [40mm, 30mm], [-50mm, 30mm]] }
          Profile rib { Loop Outer { RibBox |> TraceLoop } }
          Compose body {
            Base stock { profile: plan; from: 0mm; to: 10mm; role: Stock }
            Add web { profile: rib; from: 10mm; to: 30mm; role: Boss }
          }
          Modify body { Hole<Shaft> bore { on: face(stock.Top); center: [30mm, 18mm]; diameter: 8mm; end: ThroughAll } }
          Pmi {
            Datum A { target: face(-Z) }
            HoleDiameter BoreSize { target: bore; value: 8mm; tolerance: PlusMinus(0.02mm) }
          }
        }
        """));
    private static readonly Lazy<string> Rounded = new(() => Step("""
        Model Rounded {
          units: mm
          Box plate { size: [60mm, 40mm, 12mm] }
          Modify plate {
            EdgeFinish Rim { face: +Z target: Boundary kind: Fillet radius: 2mm }
          }
        }
        """));

    private static string Step(string source)
    {
        var built = FirmamentBuildAndExport.CompileSource(source, "");
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        return Lf(built.Value.StepText);
    }
    private static string Lf(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');
    private static BrepBody Read(string step, double tolerance = .001) => Step242Importer.ImportBody(step, new ImportPolicy(PcurveQualificationToleranceMillimetres: tolerance)).Value;
    private static double Volume(BrepBody body) { Assert.True(BrepMassProperties.TryEvaluateExactVolume(body, out var mass)); return mass.AbsoluteVolume; }
    private static string Messages<T>(KernelResult<T> result) => string.Join(" | ", result.Diagnostics.Select(d => d.Message));

    private static int Face(string step, Vector3D normal, double station)
    {
        var body = Read(step);
        return body.Bindings.FaceBindings.Single(b => body.GetFaceSurface(b.FaceId).Plane is { } p
            && (p.Normal.ToVector() * (b.Orientation.IsAlignedWithSurface ? 1 : -1) - normal).Length < 1e-9 && System.Math.Abs((p.Origin - Point3D.Origin).Dot(normal) - station) < 1e-6).SourceStepEntityId!.Value;
    }

    private static KernelResult<FirmamentStepExportResult> Edit(string step, string features, string extra = "", string tolerance = "0.001mm") =>
        FirmamentBuildAndExport.CompileSource($$"""
            Model Edited {
              units: mm
              InlineStep part { path: "part.step" textSha256: "{{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(step)))}}" importTolerance: {{tolerance}} {{extra}} }
              Modify part { {{features}} }
            }
            """, "", new Dictionary<string, string> { ["part.step"] = step });

    [Theory]
    [InlineData(0, 0, 1, 10, 3)]  // the plate's top, around a standing rib and a hole
    [InlineData(1, 0, 0, 20, 4)]  // the end of the rib
    [InlineData(1, 0, 0, 20, -6)]
    [InlineData(0, 1, 0, 4, 2)]   // a side of the rib
    public void AnInteriorFaceMovesAndItsNeighboursFollow(double x, double y, double z, double station, double offset)
    {
        var normal = new Vector3D(x, y, z); var face = Face(Bracket.Value, normal, station);
        var build = Edit(Bracket.Value, FormattableString.Invariant($"OffsetFace Move {{ on: part.Face(\"#{face}\") offset: {offset}mm }}"), "geometryOnly: true");
        Assert.True(build.IsSuccess, Messages(build));
        var (before, after) = (Read(Bracket.Value), Read(build.Value.StepText));
        Assert.Equal(before.Topology.Faces.Count(), after.Topology.Faces.Count());
        var area = z == 1 ? 100 * 60 - 10 * 60 / 2d - 40 * 8 - System.Math.PI * 16 : x == 1 ? 8 * 20 : 40 * 20;
        Assert.Equal(Volume(before) + area * offset, Volume(after), 5);
        Assert.Equal(station + offset, Stations(after, normal).MinBy(s => System.Math.Abs(s - station - offset)), 8);
    }

    private static IEnumerable<double> Stations(BrepBody body, Vector3D normal) => body.Bindings.FaceBindings.Where(b => body.GetFaceSurface(b.FaceId).Plane is { } p
        && (p.Normal.ToVector() * (b.Orientation.IsAlignedWithSurface ? 1 : -1) - normal).Length < 1e-9).Select(b => (body.GetFaceSurface(b.FaceId).Plane!.Value.Origin - Point3D.Origin).Dot(normal));

    [Fact]
    public void ASlopedEndMovesAlongItsOwnNormal()
    {
        var normal = new Vector3D(6, 1, 0); normal *= 1 / normal.Length;
        var face = Face(Bracket.Value, normal, (new Point3D(50, -30, 0) - Point3D.Origin).Dot(normal));
        var build = Edit(Bracket.Value, $"OffsetFace Move {{ on: part.Face(\"#{face}\") offset: 2mm }}", "geometryOnly: true");
        Assert.True(build.IsSuccess, Messages(build));
        // The ends of the sloped face slide along two parallel sides, so its length stays and the gain is a parallelogram.
        Assert.Equal(Volume(Read(Bracket.Value)) + System.Math.Sqrt(60 * 60 + 10 * 10) * 10 * 2, Volume(Read(build.Value.StepText)), 5);
    }

    [Fact]
    public void AFaceTakesItsRoundsAlongAtTheirRadius()
    {
        var top = Face(Rounded.Value, new(0, 0, 1), Stations(Read(Rounded.Value), new(0, 0, 1)).Max());
        var body = Read(Rounded.Value); var face = body.Bindings.FaceBindings.Single(b => b.SourceStepEntityId == top).FaceId;
        var moved = BrepThroughHoleRevision.MoveFaces(body, [face], new(0, 0, 3));
        Assert.True(moved.IsSuccess, Messages(moved));
        Assert.True(moved.Value.Moved.Count > 1);
        Assert.All(moved.Value.Moved.Values, by => Assert.True((by - new Vector3D(0, 0, 3)).Length < 1e-9));
        // Everything above the vertical walls shifts as one, so the gain is the full plan area.
        Assert.Equal(Volume(body) + 60 * 40 * 3, Volume(moved.Value.Body), 4);
        var radii = (BrepBody b) => b.Topology.Faces.Select(f => b.GetFaceSurface(f.Id).Cylinder?.Radius).OfType<double>().Order().ToArray();
        Assert.Equal(radii(body), radii(moved.Value.Body));
    }

    [Fact]
    public void SeveralFacesMoveAsOneFeature()
    {
        int At(double x, double y, double z, double station) => Face(Bracket.Value, new(x, y, z), station);
        var rib = new[] { At(1, 0, 0, 20), At(-1, 0, 0, 20), At(0, 1, 0, 4), At(0, -1, 0, 4), At(0, 0, 1, 30) };
        string Move(string by, string extra = "") => $"MoveFaces Slide {{ faces: [{string.Join(", ", rib.Select(id => $"part.Face(\"#{id}\")"))}]; by: [{by}]; {extra} }}";
        var build = Edit(Bracket.Value, Move("-5mm, 12mm, 0mm"));
        Assert.True(build.IsSuccess, Messages(build));
        var after = Read(build.Value.StepText);
        Assert.Equal(Volume(Read(Bracket.Value)), Volume(after), 6);
        Assert.Contains(Stations(after, new(0, 1, 0)), s => System.Math.Abs(s - 16) < 1e-9);
        // Nothing on the rib or the plate carries a changed requirement: the bore and the datum stay as they were.
        Assert.DoesNotContain("firmament-source-pmi", Messages(build));

        var off = Edit(Bracket.Value, Move("0mm, 28mm, 0mm"));
        Assert.Contains("carry one boundary", Messages(off)); // past the edge of the plate
        Assert.Contains("carry one boundary", Messages(Edit(Bracket.Value, Move("14mm, 15mm, 0mm")))); // into the hole's rim
        Assert.Contains("By", Messages(Edit(Bracket.Value, Move("0mm, 1mm"))), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AMoveThatNeedsAnotherTopologyIsRefused()
    {
        var end = Face(Bracket.Value, new(1, 0, 0), 20);
        Assert.Contains("shrink to nothing", Messages(Edit(Bracket.Value, $"OffsetFace Move {{ on: part.Face(\"#{end}\") offset: -41mm }}", "geometryOnly: true")));
        Assert.Contains("state offset instead", Messages(Edit(Bracket.Value, $"OffsetFace Move {{ on: part.Face(\"#{end}\") size: 50mm }}", "geometryOnly: true")));
    }

    [Fact]
    public void RequirementsFollowOrRefuseWithBothValues()
    {
        var bottom = Face(Bracket.Value, new(0, 0, -1), 0);
        var moved = Edit(Bracket.Value, $"OffsetFace Move {{ on: part.Face(\"#{bottom}\") offset: 2mm }}");
        Assert.True(moved.IsSuccess, Messages(moved));
        Assert.Contains("datum", Step242SemanticPmiInspector.Inspect(moved.Value.StepText).Items.Select(i => i.Kind.ToLowerInvariant()));
        Assert.Equal(Requirements(Bracket.Value), Requirements(moved.Value.StepText));
    }

    private static string[] Requirements(string step) => Step242SemanticPmiInspector.Inspect(step).Items
        .Select(i => FormattableString.Invariant($"{i.Kind} {i.Value} faces:{i.GeometricFaceEntityIds.Count}")).Order(StringComparer.Ordinal).ToArray();

    private static string Ctc03()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent!;
        return Lf(File.ReadAllText(Path.Combine(root.FullName, "testdata/step242/nist/CTC/nist_ctc_03_asme1_ap242-e2.stp")));
    }

    // A supplier's sheet with 9 openings and rounds on two sides of the face: the whole top goes up 2 mm.
    [Fact]
    public void ALargeFaceOfASupplierPartMovesWithItsRoundsAndKeepsTheRequirementsItDoesNotContradict()
    {
        var step = Ctc03(); const string raise = "OffsetFace Raise { on: part.Face(\"#1399\") offset: 2mm }";
        var refused = Edit(step, raise, tolerance: "0.01mm");
        Assert.Contains("'thickness' states a size that the edit changes: it was 20.828 mm and would become 22.828 mm", Messages(refused));
        Assert.Contains("releasePmi", Messages(refused));
        var build = Edit(step, raise, "releasePmi: [\"#270\"]", "0.01mm");
        Assert.True(build.IsSuccess, Messages(build));
        var (before, after) = (Requirements(step).ToList(), Requirements(build.Value.StepText));
        foreach (var kept in after) Assert.True(before.Remove(kept), kept);
        Assert.Single(before); // the released thickness, and nothing else
        Assert.Contains("surface profile tolerance #39", Messages(build));
    }

    [Theory]
    [InlineData("pitchV: 43mm", null)]
    [InlineData("rows: 3", "applies to the feature being removed")]
    [InlineData("diameter: 15mm", "it was 15.875 mm and would become 15 mm")]
    public void APatternKeepsItsToleranceUnlessTheEditContradictsIt(string change, string? refusal)
    {
        var step = Ctc03();
        var build = Edit(step, $"EditHolePattern Mounts {{ on: part.Face(\"#1355\") {change} }}", tolerance: "0.01mm");
        Assert.Equal(refusal is null, build.IsSuccess);
        if (refusal is not null) { Assert.Contains(refusal, Messages(build)); return; }
        // The two halves of each old wall are one wall now, so the group of four names four faces instead of eight.
        Assert.Equal(Requirements(step).Select(r => r.Replace("faces:8", "faces:4")).Order(StringComparer.Ordinal), Requirements(build.Value.StepText));
        Assert.Contains("position tolerance", Messages(build));
    }

    [Fact]
    public void AnEdgeFinishKeepsTheRequirementsOfTheFacesItTrims()
    {
        var step = Bracket.Value; var rib = Face(step, new(0, 0, 1), 30);
        var build = Edit(step, $"EdgeFinish<Chamfer> Break {{ on: part.Face(\"#{rib}\"); target: Boundary; distance: 1mm }}");
        Assert.True(build.IsSuccess, Messages(build));
        Assert.Equal(Requirements(step), Requirements(build.Value.StepText));
    }

    [Theory]
    [InlineData("releasePmi: [\"#999999\"]", "is not one of these annotations")]
    [InlineData("releasePmi: [270]", "ReleasePmi")]
    [InlineData("geometryOnly: true releasePmi: [\"#270\"]", "already drops every source annotation")]
    public void AReleaseNamesARequirementOfThisFile(string extra, string message) =>
        Assert.Contains(message, Messages(Edit(Ctc03(), "OffsetFace Raise { on: part.Face(\"#1433\") offset: 2mm }", extra, "0.01mm")), StringComparison.OrdinalIgnoreCase);

    // Every flat face of two supplier parts, out and in. A move either succeeds with a qualified solid or says why not.
    [Theory]
    [Trait("Category", "Slow")]
    [InlineData("CTC/nist_ctc_03_asme1_ap242-e2.stp", .5, 58)]
    [InlineData("CTC/nist_ctc_01_asme1_ap242-e1.stp", -.5, 42)]
    public void MostFlatFacesOfASupplierPartMove(string file, double offset, int least)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent!;
        var body = Read(File.ReadAllText(Path.Combine(root.FullName, "testdata/step242/nist", file)), .01);
        var results = body.Topology.Faces.Where(f => body.GetFaceSurface(f.Id).Plane is not null)
            .Select(f => BrepThroughHoleRevision.OffsetFace(body, f.Id, offset, false, .01)).ToArray();
        Assert.True(results.Count(r => r.IsSuccess) >= least, $"{results.Count(r => r.IsSuccess)} of {results.Length}: " + string.Join(" | ", results.Where(r => !r.IsSuccess).Select(Messages).Distinct()));
        Assert.All(results.Where(r => !r.IsSuccess), r => Assert.Matches("no longer meet in one corner|cannot stay tangent", Messages(r)));
    }
}
