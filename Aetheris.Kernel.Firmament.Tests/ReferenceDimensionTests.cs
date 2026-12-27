using Aetheris.Kernel.Core.Results;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Analysis;
using Aetheris.Kernel.Firmament.Cnc;
using Aetheris.Kernel.Firmament.Visualization;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>Reference dimensions, which state no requirement, and hole sizes, which toleranced values already state.</summary>
[Trait("Suite", "Pmi")]
public sealed class ReferenceDimensionTests
{
    private static readonly string Root = FindRoot();
    private static string FindRoot()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Aetheris.slnx"))) root = root.Parent!;
        return root.FullName;
    }
    private static KernelResult<FirmamentStepExportResult> Fixture(Func<string, string>? edit = null)
    {
        var source = File.ReadAllText(Path.Combine(Root, "fixtures/Canonical/PMI/reference-dimensions.firmament")).Replace("\r\n", "\n");
        return FirmamentBuildAndExport.CompileSource(edit?.Invoke(source) ?? source, "");
    }
    private static string Messages(KernelResult<FirmamentStepExportResult> build) => string.Join(" | ", build.Diagnostics.Select(d => d.Message));
    private static IReadOnlyList<Step242SemanticPmiInspectionItem> Items(KernelResult<FirmamentStepExportResult> build)
    {
        Assert.True(build.IsSuccess, Messages(build));
        return Step242SemanticPmiInspector.Inspect(build.Value.StepText).Items;
    }
    private static string WithReference(string source, string record) =>
        source.Replace("Reference Width { between: [face(-X), face(+X)] }", record);

    [Fact]
    public void ReferencesAreMeasuredAndReadBackAsAuxiliary()
    {
        var build = Fixture(); var items = Items(build);
        Assert.Equal(["BottomEdge edge length 40", "Clearance diameter 12", "Width distance 80"], items.Where(i => i.Reference)
            .Select(i => FormattableString.Invariant($"{i.Name} {i.DimensionKind} {i.Value}")).Order(StringComparer.Ordinal));
        Assert.All(items.Where(i => i.Reference), i => Assert.True(i.TolerancePlus is null && i.ToleranceMinus is null));
        Assert.Equal(3, build.Value.StepText.Split("DESCRIPTIVE_REPRESENTATION_ITEM('dimensional note','auxiliary')").Length - 1);
        var shown = PmiDisplayProjection.FromStep(build.Value.StepText).ToDictionary(a => a.Name, a => a.Text);
        Assert.Equal(("(80)", "(Ø12)", "(40)"), (shown["Width"], shown["Clearance"], shown["BottomEdge"]));
    }

    [Fact]
    public void AReferenceIsNoRequirement()
    {
        var build = Fixture(s => s.Replace("Pmi {", "Record Shop { linear: Length }\n    Static Rule: Shop = Shop { linear: 0.5mm }\n    Pmi {\n        GeneralTolerance { policy: Rule }"));
        Assert.All(Items(build).Where(i => i.Reference), i => Assert.Null(i.TolerancePlus));
        Assert.Equal("dowel", Assert.Single(build.Value.DimensionalRequirements).Name);
        Assert.DoesNotContain(CharacteristicPlan.From(build.Value)!.Items, i => i.Item.Name is "Width" or "Clearance" or "BottomEdge");
    }

    [Theory]
    [InlineData("Reference R { between: [face(-X), face(-Z)] }", "not parallel planes")]
    [InlineData("Reference R { target: face(-Z) }", "measures one cylinder")]
    [InlineData("Reference R { edge: [face(-X), face(+X)] }", "no edge of the part matches")]
    [InlineData("Reference R { between: [face(-X), face(+X)] value: 80mm }", "takes no value")]
    [InlineData("Reference R { between: [face(-X), face(+X)] tolerance: PlusMinus(0.1mm, 0.1mm) }", "takes no tolerance")]
    [InlineData("Reference R { }", "Reference takes one of")]
    [InlineData("Reference R { edge: part.edge(\"#3\") }", "not an edge of an imported body")]
    public void AReferenceThatCannotBeMeasuredIsRefusedWithTheReason(string record, string reason)
    {
        var build = Fixture(s => WithReference(s, record));
        Assert.False(build.IsSuccess);
        Assert.Contains(reason, Messages(build));
    }

    [Fact]
    public void ForeignAuxiliaryDimensionsAreReferences()
    {
        var file = Directory.GetFiles(Path.Combine(Root, "testdata/step242/nist/STC"), "nist_stc_06*.stp").Single();
        var text = File.ReadAllText(file);
        var stated = text.Split("DESCRIPTIVE_REPRESENTATION_ITEM('dimensional note','auxiliary')").Length - 1;
        Assert.True(stated > 0);
        Assert.Equal(stated, Step242SemanticPmiInspector.Inspect(text).Items.Count(i => i.Reference));
    }

    [Fact]
    public void AnEdgeIsReadAsTheFacesItRunsBetweenOnlyWhenThatIsItsLength()
    {
        var body = Fixture().Value.RuntimeBody!;
        var measure = new EdgeDimension.Body(body);
        var all = body.Topology.Edges.Select(e => measure.Measure(e.Id)).ToArray();
        // The chamfered top edges end on slanted faces; the bottom ones run from side to side.
        Assert.Contains(all, e => e is { Kind: "distance", ValueMillimetres: 80, Faces.Count: 2, Reason: null });
        Assert.Contains(all, e => e.Kind == "edge length" && System.Math.Abs(e.ValueMillimetres - 78) < 1e-9 && e.Faces.Count == 0 && e.Reason!.Contains("a slanted face"));
        Assert.Contains(all, e => e is { Kind: "diameter", ValueMillimetres: 12, Reason: null } && e.Faces.Count > 0);
    }

    [Fact]
    public void HolesDrivenByOneTolerancedValueAreOneRequirement()
    {
        var size = Assert.Single(Items(Fixture()), i => i.Kind == "Diameter");
        Assert.Equal(("dowel", 6d, 0.012, 0d, 2), (size.AuthoredName, size.Value, size.TolerancePlus, size.ToleranceMinus, size.Quantity));
    }

    [Fact]
    public void AnAuthoredSizeReplacesThePublishedOneAndAReferenceDoesNot()
    {
        var authored = Items(Fixture(s => WithReference(s, "HoleDiameter LeftSize { target: left dimension: dowel }"))).Where(i => i.Kind == "Diameter").ToArray();
        Assert.Equal(["LeftSize", "dowel"], authored.Select(i => i.AuthoredName!).Order(StringComparer.Ordinal));
        Assert.All(authored, i => Assert.True(i.Quantity is null or 1));
        Assert.Equal(2, Assert.Single(Items(Fixture(s => WithReference(s, "Reference Left { target: face(left.Wall) }"))), i => i.Kind == "Diameter").Quantity);
        Assert.DoesNotContain(Items(Fixture(s => s.Replace(" tol +0.012mm -0mm", ""))), i => i.Kind == "Diameter");
    }

    [Theory]
    [InlineData("Modify Stock { Hole<Shaft> Mount { on: +Z center: Point2(0mm, 0mm) diameter: bore end: ThroughAll } }", "bore")]
    [InlineData("Feature Drill(size: Length) -> Hole<Shaft> { let d: Length = size return Hole<Shaft> { on: +Z center: Point2(0mm, 0mm) diameter: d end: ThroughAll } } Modify Stock { Feature Mount = Drill(size: bore) }", "bore")]
    public void BoxHolesPublishTheirSizeDirectlyAndThroughFeatures(string body, string name)
    {
        var build = FirmamentBuildAndExport.CompileSource($$"""
            Model T {
                units: mm
                Static bore: Length = 8mm tol +0.10mm -0.05mm
                Box Stock { size: [40mm, 20mm, 5mm] }
                {{body}}
                Pmi { Datum A { target: face(-Z) } }
            }
            """, "");
        var size = Assert.Single(Items(build), i => i.Kind == "Diameter");
        Assert.Equal((name, 0.10, 0.05), (size.AuthoredName, size.TolerancePlus, size.ToleranceMinus));
        Assert.NotEmpty(size.GeometricFaceEntityIds);
    }
}
