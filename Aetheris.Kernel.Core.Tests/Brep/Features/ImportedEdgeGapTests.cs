using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Features;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Curves;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Import;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Core.Tests.Step242;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Tests.Brep.Features;

/// <summary>A loose edge of an imported solid keeps its own measured gap, and nothing else is loosened by it.</summary>
public sealed class ImportedEdgeGapTests
{
    private const double Requested = .01;
    private static BrepBody Read(string step) =>
        Step242Importer.ImportBody(step, new ImportPolicy(PcurveQualificationToleranceMillimetres: Requested)).Value;

    /// <summary>A line of a given length lying off a plane by a gap; the file declares nothing useful.</summary>
    [Theory]
    [InlineData(20, .05, true)]
    [InlineData(2, .05, false)]    // more than one percent of the edge
    [InlineData(1000, .15, false)] // past the ceiling, however long the edge
    public void AnEdgeMayCarryAGapOfItsOwnSize(double length, double gap, bool kept)
    {
        var topology = new TopologyModel(); var geometry = new BrepGeometryStore(); var bindings = new BrepBindingModel();
        VertexId a = new(1), b = new(2); EdgeId edge = new(1); CoedgeId use = new(1); LoopId loop = new(1); FaceId face = new(1);
        topology.AddVertex(new(a)); topology.AddVertex(new(b)); topology.AddEdge(new(edge, a, b));
        topology.AddCoedge(new(use, edge, loop, use, use, false)); topology.AddLoop(new(loop, [use])); topology.AddFace(new(face, [loop]));
        geometry.AddSurface(new(1), SurfaceGeometry.FromPlane(new PlaneSurface(Point3D.Origin, Direction3D.Create(new(0, 0, 1)), Direction3D.Create(new(1, 0, 0)))));
        geometry.AddCurve(new(1), CurveGeometry.FromLine(new Line3Curve(new(0, 0, gap), Direction3D.Create(new(1, 0, 0)))));
        bindings.AddFaceBinding(new(face, new SurfaceGeometryId(1)));
        bindings.AddEdgeBinding(new(edge, new CurveGeometryId(1), new ParameterInterval(0, length)));

        var recovery = BrepPcurveRecovery.Populate(topology, geometry, bindings, Requested, sourceTolerance: Requested);

        Assert.Equal(kept, recovery.IsSuccess);
        Assert.Equal(kept, bindings.TryGetPcurveBinding(use, out var trim));
        if (!kept) return;
        Assert.InRange(trim.Qualification!.QualificationToleranceMillimetres, gap, gap * 1.02);
        Assert.Equal(trim.Qualification.QualificationToleranceMillimetres, BrepPcurveRecovery.MeasuredAllowance(trim));
    }

    [Theory]
    [Trait("Category", "SlowCorpus")]
    [InlineData("CTC/nist_ctc_04_asme1_ap242-e1", 6, .0505, .0520)]
    [InlineData("FTC/nist_ftc_07_asme1_ap242-e2", 8, .0345, .0355)]
    [InlineData("FTC/nist_ftc_11_asme1_ap242-e2", 1, .0140, .0145)]
    public void OnlyTheLooseTrimsAreLooserThanRequested(string file, int loose, double low, double high)
    {
        var body = Read(Step242Corpus.Text($"testdata/step242/nist/{file}.stp"));
        Assert.Equal(ImportQualificationStatus.Qualified, body.ImportQualification!.GeometryStatus);
        BrepLocalEditValidation.RequireQualified(body, Requested);
        var gaps = body.Bindings.PcurveBindings.Select(BrepPcurveRecovery.MeasuredAllowance).Where(gap => gap > Requested).ToArray();
        Assert.Equal(loose, gaps.Length);
        Assert.InRange(gaps.Max(), low, high);
        Assert.NotEmpty(body.ImportQualification.Tolerances.Concat(body.ImportQualification.SourceDistanceAccuracyMillimetres >= gaps.Max() ? [new("declared", "")] : []));
    }

    [Theory]
    [Trait("Category", "SlowCorpus")]
    [InlineData("CTC/nist_ctc_02_asme1_ap242-e2")] // trims meet on the collapsed side of a spline patch
    [InlineData("CTC/nist_ctc_05_asme1_ap242-e1")] // trims miss their surfaces by a hair more than the file declares
    public void OtherPartsThatUsedToBeRefusedAreEditable(string file) =>
        BrepLocalEditValidation.RequireQualified(Read(Step242Corpus.Text($"testdata/step242/nist/{file}.stp")), Requested);

    /// <summary>A hole that opens on a curved face ends on a wavy ring. Its direction was guessed, and wrongly.</summary>
    [Fact]
    [Trait("Category", "SlowCorpus")]
    public void AWavyRingRoundAHoleAgreesWithItsNeighbours()
    {
        var body = Step242Corpus.Body("testdata/step242/nist/STC/nist_stc_10_asme1_ap242-e2.stp");
        Assert.Equal(ImportQualificationStatus.Qualified, body.ImportQualification!.GeometryStatus);
        Assert.All(body.FaceOrientationReport!.Faces, face => Assert.Equal(SourceFaceOrientationComparison.Agrees, face.SourceComparison));
    }

    [Fact]
    public void AnEditKeepsTheSourceGapAndCannotAddOne()
    {
        var source = Read(Step242Corpus.Text("testdata/step242/nist/FTC/nist_ftc_11_asme1_ap242-e2.stp"));
        // The same geometry with no history has to meet the tolerance on its own; its history is what admits the gap.
        var copy = new BrepBody(source.Topology, source.Geometry, source.Bindings.Clone(),
            source.Topology.Vertices.ToDictionary(v => v.Id, v => source.TryGetVertexPoint(v.Id, out var p) ? p : default), source.ShellRepresentation);
        BrepLocalEditValidation.RequireQualified(copy, Requested, source);

        var loose = copy.Bindings.PcurveBindings.Single(b => BrepPcurveRecovery.MeasuredAllowance(b) > Requested);
        copy.Bindings.SetPcurveQualification(loose.CoedgeId, loose.Qualification! with { QualificationToleranceMillimetres = .05 });
        var widened = Assert.Throws<ArgumentException>(() => BrepLocalEditValidation.RequireQualified(copy, Requested, source));
        Assert.Contains("requested tolerance of 0.01 mm", widened.Message);

        copy.Bindings.SetPcurveQualification(loose.CoedgeId, loose.Qualification!);
        var tight = Step242Corpus.Body("testdata/step242/nist/FTC/nist_ftc_08_asme1_ap242-e2.stp");
        Assert.Throws<ArgumentException>(() => BrepLocalEditValidation.RequireQualified(copy, Requested, tight));
    }

    [Fact]
    public void AMovedFaceReadsBackWithTheSameGap()
    {
        var source = Read(Step242Corpus.Text("testdata/step242/nist/FTC/nist_ftc_11_asme1_ap242-e2.stp"));
        static double Worst(BrepBody body) => body.Bindings.PcurveBindings.Max(BrepPcurveRecovery.MeasuredAllowance);
        var moved = BrepThroughHoleRevision.OffsetFace(source, new FaceId(9), -.5, false, Requested);
        Assert.True(moved.IsSuccess, string.Join(" | ", moved.Diagnostics.Select(d => d.Message)));
        var step = Step242Exporter.ExportBody(moved.Value.Body, new Step242ExportOptions
        {
            BrepExportPreflightMode = BrepExportPreflightMode.Enforce, ImportedRecoveryToleranceMillimetres = Requested
        });
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(d => d.Message)));
        var reopened = Read(step.Value);
        Assert.Equal(ImportQualificationStatus.Qualified, reopened.ImportQualification!.GeometryStatus);
        Assert.InRange(Worst(reopened), Worst(source) * .98, Worst(source) * 1.02);
    }
}
