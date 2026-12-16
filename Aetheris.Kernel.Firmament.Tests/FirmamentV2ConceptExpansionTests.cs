using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class FirmamentV2ConceptExpansionTests
{
    [Fact]
    public void ConceptStruct_ResolvesSpatialMembersAndDeterministicGridWithoutMaterializing()
    {
        var parse = FirmamentV2Parser.Parse(Source("Struct"));

        Assert.True(parse.IsSuccess, string.Join(Environment.NewLine, parse.Diagnostics));
        var ir = Assert.IsType<ConceptIrDocument>(parse.Document!.ConceptIr);
        var concept = Assert.Single(ir.Concepts);
        Assert.Equal("MountingFrame", concept.Name);
        Assert.Equal("Point3[]", concept.Members["MountPoints"].Type.ToString());
        var conceptStruct = Assert.Single(ir.Structs);
        Assert.False(conceptStruct.Materialized);
        Assert.Equal("CompileTimeOnlyErased", conceptStruct.ErasureStatus);
        var bounds = Assert.IsType<ConceptIrBox3Value>(conceptStruct.Members["Bounds"]);
        Assert.Equal([80d, 50d, 25d], bounds.Size);
        var plane = Assert.IsType<ConceptIrPlaneValue>(conceptStruct.Members["TopPlane"]);
        Assert.Equal(new ConceptIrPoint3(0, 0, 25), plane.Origin);
        Assert.Equal(new ConceptIrVector3(0, 0, 1), plane.Normal);
        var axis = Assert.IsType<ConceptIrAxisValue>(conceptStruct.Members["CenterAxis"]);
        Assert.Equal(new ConceptIrPoint3(0, 0, 12.5), axis.Origin);
        var points = Assert.IsType<ConceptIrPointSetValue>(conceptStruct.Members["MountPoints"]);
        Assert.Equal(2, points.Points.Count);
        Assert.Equal(new ConceptIrPoint3(-30, 0, 25), points.Points[0].Point);
        Assert.Equal(new ConceptIrPoint3(30, 0, 25), points.Points[1].Point);
        Assert.Equal([0, 1], points.Points.Select(p => p.Ordinal));
        Assert.All(points.Points, point => Assert.StartsWith("concept:BracketConcept.MountPoints[", point.StableId, StringComparison.Ordinal));
        Assert.Equal("ErasedBeforeFeatureAir", ir.ErasureStatus);
        Assert.Single(parse.Document.Solids);
    }

    [Fact]
    public void SpatialExpressions_UseTypedInputsAndNestedCallsThroughoutTheConstruction()
    {
        var source = "Static Extra: Length = 10mm\nStatic Count: Int = 1\n" + Source("Struct")
            .Replace("[80mm, 50mm, 25mm]", "[70mm + Extra, (30mm - 5mm) * 2, 50mm / 2]")
            .Replace("TopPlane: Bounds.Face(+Z)", """
                TopPlane: Plane {
                    Origin: [Extra - 10mm, 0, 2 * Extra + 5mm]
                    Normal: [0, 0, 2 - 1]
                    Up: [0, Cos(0deg), 0]
                }
                """)
            .Replace("Inset(10mm)", "Inset(Pow(2, 2) * 2.5mm)")
            .Replace("Columns: 2", "Columns: Count + 1")
            .Replace("Rows: 1", "Rows: 3 - Count");

        var parse = FirmamentV2Parser.Parse(source);
        Assert.True(parse.IsSuccess, string.Join(Environment.NewLine, parse.Diagnostics));
        var members = Assert.Single(parse.Document!.ConceptIr!.Structs).Members;
        Assert.Equal([80d, 50d, 25d], Assert.IsType<ConceptIrBox3Value>(members["Bounds"]).Size);
        var plane = Assert.IsType<ConceptIrPlaneValue>(members["TopPlane"]);
        Assert.Equal(new ConceptIrPoint3(0, 0, 25), plane.Origin);
        Assert.Equal(new ConceptIrVector3(0, 0, 1), plane.Normal);
        Assert.Equal(new ConceptIrVector3(0, 1, 0), plane.OrientationHint);
        var grid = Assert.IsType<ConceptIrPointSetValue>(members["MountPoints"]);
        Assert.Equal(4, grid.Points.Count);
        Assert.Equal(new ConceptIrPoint3(-30, -15, 25), grid.Points[0].Point);
        Assert.Equal(new ConceptIrPoint3(30, 15, 25), grid.Points[3].Point);
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join("\n", build.Diagnostics.Select(d => d.Message)));
        Assert.Equal(FirmamentBuildAndExport.CompileSource(Source("Struct")).Value.StepText, build.Value.StepText);
    }

    [Fact]
    public void SpatialExpressions_ResolveForwardMembersAndRejectCycles()
    {
        var source = "Static Extra: Length = 5mm\n" + Source("Struct")
            .Replace("Concept MountingFrame {", "Concept MountingFrame {\n    Extra: Length", StringComparison.Ordinal)
            .Replace("80mm,", "70mm + Extra,")
            .Replace("TopPlane: Bounds.Face", "Extra: 2 * 5mm\n    TopPlane: Bounds.Face")
            .Replace("Expose {", "Expose {\n        Extra: BracketConcept.Extra");
        var parse = FirmamentV2Parser.Parse(source);
        Assert.True(parse.IsSuccess, string.Join(Environment.NewLine, parse.Diagnostics));
        var members = Assert.Single(parse.Document!.ConceptIr!.Structs).Members;
        Assert.Equal(80, Assert.IsType<ConceptIrBox3Value>(members["Bounds"]).Size[0]);
        var cycle = FirmamentV2Parser.Parse(source.Replace("2 * 5mm", "Extra + 5mm"));
        Assert.False(cycle.IsSuccess);
        Assert.Contains(cycle.Diagnostics, d => d.Contains("firmament-concept-circular-dependency"));
    }

    [Fact]
    public void SpatialExpressions_CannotSilentlyDropStaticTolerances()
    {
        var source = "Static Extra: Length = 10mm tol 0.1mm\n" + Source("Struct").Replace("80mm,", "70mm + Extra,");
        var result = FirmamentV2Parser.Parse(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Contains("static-scalar-consumer-unsupported"));
    }

    [Theory]
    [InlineData("Columns: 2", "Columns: 4 / 2", "MountPoints.Columns")]
    [InlineData("80mm", "80mm + 1deg", "Bounds.Size")]
    [InlineData("80mm", "80mm / 0", "Bounds.Size")]
    [InlineData("80mm", "80mm - 80mm", "Bounds.Size")]
    [InlineData("80mm", "Missing + 2mm", "Bounds.Size")]
    [InlineData("Inset(10mm)", "Inset(20mm + 10mm)", "MountPoints.Within.Inset")]
    [InlineData("Columns: 2", "Columns: 1.5", "MountPoints.Columns")]
    [InlineData("Rows: 1", "Rows: 1 - 1", "MountPoints.Rows")]
    [InlineData("Rows: 1", "Rows: 512 + 1", "firmament-pattern-expansion-limit-exceeded")]
    [InlineData("TopPlane: Bounds.Face(+Z)", "TopPlane: Plane { Origin: [0,0,0] Normal: [0,0,1] Up: [0,1mm,0] }", "TopPlane.Up")]
    public void SpatialExpressions_RejectBadInputsBeforeMaterialization(string before, string after, string expected)
    {
        var source = Source("Struct").Replace(before, after);
        var parse = FirmamentV2Parser.Parse(source);
        Assert.False(parse.IsSuccess);
        Assert.Contains(parse.Diagnostics, d => d.Contains(expected));
        Assert.False(FirmamentBuildAndExport.CompileSource(source).IsSuccess);
    }

    [Theory]
    [InlineData("Struct")]
    [InlineData("Model")]
    public void StructAndModel_NormalizeToSameMaterializedDocument(string spelling)
    {
        var parse = FirmamentV2Parser.Parse(Source(spelling));
        Assert.True(parse.IsSuccess, string.Join(Environment.NewLine, parse.Diagnostics));
        Assert.Equal("Bracket", parse.Document!.ModelName);
        Assert.Equal("Box", parse.Document.Solid.RecordType);
        Assert.Equal([80d, 50d, 25d], parse.Document.Solid.Box!.Size);
        Assert.Equal(spelling, parse.Document.ConceptIr!.MaterializedStruct.SourceSpelling);
    }

    [Fact]
    public void StructuralConformance_ReportsMissingMember()
    {
        var source = Source("Struct").Replace("    CenterAxis: Bounds.Center.Axis(+Z)\r\n", string.Empty, StringComparison.Ordinal)
            .Replace("    CenterAxis: Bounds.Center.Axis(+Z)\n", string.Empty, StringComparison.Ordinal);
        var parse = FirmamentV2Parser.Parse(source);
        Assert.False(parse.IsSuccess);
        Assert.Contains(parse.Diagnostics, d => d.StartsWith(ConceptIrResolver.MissingMember + ":BracketConcept.CenterAxis", StringComparison.Ordinal));
    }

    [Fact]
    public void StaticReference_IndexOutOfRange_IsDiagnosedBeforeLowering()
    {
        var source = Source("Struct").Replace("    Box Base {", "    Anchor: BracketConcept.MountPoints[2]\n    Box Base {", StringComparison.Ordinal);
        var parse = FirmamentV2Parser.Parse(source);
        Assert.False(parse.IsSuccess);
        Assert.Contains(parse.Diagnostics, d => d.StartsWith(ConceptIrResolver.IndexOutOfRange + ":BracketConcept.MountPoints[2]", StringComparison.Ordinal));
    }

    [Fact]
    public void ConceptStruct_CircularDependency_IsDiagnosed()
    {
        var source = Source("Struct").Replace("    TopPlane: Bounds.Face(+Z)", "    TopPlane: CenterAxis\n    CenterAxis: TopPlane", StringComparison.Ordinal)
            .Replace("    CenterAxis: Bounds.Center.Axis(+Z)\n", string.Empty, StringComparison.Ordinal);
        var parse = FirmamentV2Parser.Parse(source);
        Assert.False(parse.IsSuccess);
        Assert.Contains(ConceptIrResolver.CircularDependency, parse.Diagnostics);
    }

    [Fact]
    public void MaterializedStruct_RequiresExplicitTypedExposeSurface()
    {
        var valid = FirmamentV2Parser.Parse(Source("Struct"));
        Assert.True(valid.IsSuccess, string.Join(Environment.NewLine, valid.Diagnostics));
        var materialized = valid.Document!.ConceptIr!.MaterializedStruct;
        Assert.Equal("Valid", materialized.Conformance);
        Assert.Equal(["Bounds", "TopPlane", "CenterAxis", "MountPoints"], materialized.ExposedMembers.Select(m => m.Name));
        Assert.Equal(ConceptIrSemanticPhase.FeatureAir, materialized.ExposedMembers.Single(m => m.Name == "TopPlane").Phase);
        Assert.Equal("Base.Top", materialized.ExposedMembers.Single(m => m.Name == "TopPlane").SemanticReference);

        var missing = FirmamentV2Parser.Parse(Source("Struct").Replace(ExposeBlock, string.Empty, StringComparison.Ordinal));
        Assert.False(missing.IsSuccess);
        Assert.Contains(missing.Diagnostics, d => d == ConceptIrResolver.MissingMember + ":Bracket.Bounds");
    }

    [Fact]
    public void MaterializedExpose_DiagnosesDuplicateUnknownMismatchInvalidAndCircularMembers()
    {
        var duplicate = FirmamentV2Parser.Parse(Source("Struct").Replace("Bounds: BracketConcept.Bounds", "Bounds: BracketConcept.Bounds\n                Bounds: BracketConcept.Bounds", StringComparison.Ordinal));
        Assert.Contains(duplicate.Diagnostics, d => d.StartsWith(ConceptIrResolver.DuplicateExposedMember, StringComparison.Ordinal));

        var unknown = FirmamentV2Parser.Parse(Source("Struct").Replace("TopPlane: Base.Top", "TopPlane: Base.Top\n                Extra: Base.Top", StringComparison.Ordinal));
        Assert.Contains(unknown.Diagnostics, d => d == ConceptIrResolver.UnknownMember + ":Bracket.Extra");

        var mismatch = FirmamentV2Parser.Parse(Source("Struct").Replace("TopPlane: Base.Top", "TopPlane: BracketConcept.Bounds", StringComparison.Ordinal));
        Assert.Contains(mismatch.Diagnostics, d => d.StartsWith(ConceptIrResolver.TypeMismatch + ":Bracket.TopPlane", StringComparison.Ordinal));

        var invalid = FirmamentV2Parser.Parse(Source("Struct").Replace("TopPlane: Base.Top", "TopPlane: Base.Bottomless", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.StartsWith(ConceptIrResolver.InvalidMaterializedReference + ":TopPlane", StringComparison.Ordinal));

        var unrepresentable = FirmamentV2Parser.Parse(Source("Struct").Replace("TopPlane: Base.Top", "TopPlane: Base.TopFaceId", StringComparison.Ordinal));
        Assert.Contains(unrepresentable.Diagnostics, d => d.StartsWith(ConceptIrResolver.ExposedMemberUnrepresentable + ":TopPlane", StringComparison.Ordinal));

        var circular = FirmamentV2Parser.Parse(Source("Struct").Replace("TopPlane: Base.Top", "TopPlane: CenterAxis", StringComparison.Ordinal)
            .Replace("CenterAxis: BracketConcept.CenterAxis", "CenterAxis: TopPlane", StringComparison.Ordinal));
        Assert.Contains(circular.Diagnostics, d => d.StartsWith(ConceptIrResolver.CircularExposureDependency + ":TopPlane", StringComparison.Ordinal));
    }

    [Fact]
    public void PointIdentity_IsStableWhenUnrelatedConceptDeclarationIsAdded()
    {
        var baseline = FirmamentV2Parser.Parse(Source("Struct")).Document!.ConceptIr!.ResolvedValues.OfType<ConceptIrPoint3Value>().ToArray();
        var changed = FirmamentV2Parser.Parse("Concept Unrelated { Datum: Plane }\n" + Source("Struct")).Document!.ConceptIr!.ResolvedValues.OfType<ConceptIrPoint3Value>().ToArray();
        Assert.Equal(baseline.Select(p => (p.StableId, p.Ordinal, p.Point)), changed.Select(p => (p.StableId, p.Ordinal, p.Point)));
    }

    internal static string Source(string materializedKeyword) => $$"""
        Concept MountingFrame {
            Bounds: Box3
            TopPlane: Plane
            CenterAxis: Axis
            MountPoints: Point3[]
        }

        Concept Struct BracketConcept: MountingFrame {
            Bounds: Box3 {
                Size: [80mm, 50mm, 25mm]
            }
            TopPlane: Bounds.Face(+Z)
            CenterAxis: Bounds.Center.Axis(+Z)
            MountPoints: Grid {
                Within: Bounds.Face(+Z).Inset(10mm)
                Columns: 2
                Rows: 1
            }
        }

        {{materializedKeyword}} Bracket: MountingFrame {
            Box Base {
                Bounds: BracketConcept.Bounds
            }
            Modify Base {
                EdgeFinish TopBreak {
                    Face: BracketConcept.TopPlane
                    Target: Boundary
                    Kind: Chamfer
                    Distance: 1.5mm
                }
            }
            Expose {
                Bounds: BracketConcept.Bounds
                TopPlane: Base.Top
                CenterAxis: BracketConcept.CenterAxis
                MountPoints: BracketConcept.MountPoints
            }
        }
        """;

    private const string ExposeBlock = """
            Expose {
                Bounds: BracketConcept.Bounds
                TopPlane: Base.Top
                CenterAxis: BracketConcept.CenterAxis
                MountPoints: BracketConcept.MountPoints
            }
        """;
}
