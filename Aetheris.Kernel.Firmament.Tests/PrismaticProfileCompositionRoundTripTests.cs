using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Verification;
using Aetheris.Kernel.Core.Brep.Tessellation;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Profile")]
public sealed class PrismaticProfileCompositionRoundTripTests
{
    [Fact]
    public void SharedShoulderTangentDoesNotSplitIntoTwoIntersections()
    {
        var arc=new LineArcCircularArc2D((11,-13),8+5e-13,0,Math.PI/2);
        static ResolvedProfileSegment2D Trace(string name,LineArcProfileCurve2D curve)=>
            new(name,curve,new(name,"layout",name,"Trace","XY",name));
        var wall=new ResolvedProfile2D("wall","XY",[new("Outer",true,[
            Trace("land",new LineArcLineSegment2D((11,-5),(-16.5,-5))),
            Trace("left",new LineArcLineSegment2D((-16.5,-5),(-16.5,-13))),
            Trace("bottom",new LineArcLineSegment2D((-16.5,-13),(19,-13))),
            Trace("shoulder",arc)])]);
        var result=ProfileArrangementBuilder.Compose("XY",[new("stock",PrismaticProfileIntent.Base,"wall",0,4,"Stock","trace")],
            new Dictionary<string,ResolvedProfile2D>{{"wall",wall}},"tangent");
        Assert.Empty(result.Arrangement.Diagnostics);
        Assert.Equal(4,result.Arrangement.AtomicFragments.Count);
        var crossing=new LineArcLineSegment2D((-16.5,-5.001),(12,-5.001));
        Assert.False(Assert.Single(ProfileArrangementBuilder.IntersectBounded(crossing,arc).Intersections).IsTangent);
    }

    [Fact]
    public void BoundaryKeepsTheTerminalTrimWhenSplitsClusterAtOne()
    {
        // A nearby end of a crossing is within parameter tolerance but far enough
        // along the long edge to open a gap in the distance field.
        static ArrangementSourceCurve2D Edge(string id,(double,double) a,(double,double) b)=>
            new(id,id,PrismaticProfileIntent.Base,"STEP","Boundary",id,new LineArcLineSegment2D(a,b),new(id,id,id,id,"XY"));
        var result=ProfileArrangementBuilder.NormalizeBoundary("XY",[
            Edge("base",(0,0),(100,0)),Edge("end",(100,0),(100,10)),
            Edge("top",(100,10),(0,10)),Edge("start",(0,10),(0,0)),
            Edge("near",(99.999999,-1),(99.999999,1))],"trim cluster");
        var fragment=Assert.Single(result.AtomicFragments,x=>x.Source.StableId=="base");
        Assert.Equal(1,fragment.ToParameter);
    }

    private static string IslandPocketSource() => File.ReadAllText(Path.GetFullPath(Path.Combine(
        AppContext.BaseDirectory, "../../../../fixtures/Canonical/Features/Pocket/pocket-with-an-island.firmament")));

    [Fact]
    public void PocketIslandAndMirroredBlindDrillsExportAsOneAnalyticSolid()
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(IslandPocketSource());
        Assert.True(built.IsSuccess, string.Join(Environment.NewLine, built.Diagnostics.Select(d => d.Message)));
        Assert.Equal(2, built.Value.MaterializedFeatures.Count(f => f.Kind == "Pocket"));
        var body = built.Value.RuntimeBody!;
        var tips = built.Value.RuntimeCorrespondence!.Descendants.Where(d => d.Role == SemanticTopologyRole.HoleTipVertex)
            .Select(d =>
            {
                Assert.True(body.TryGetVertexPoint(d.Vertex!.Value, out var point));
                return point;
            }).ToArray();
        Assert.Equal(4, tips.Length);
        Assert.All(tips, tip => Assert.Equal(-14d, tip.Z, 8));
        Assert.Equal(new[] { (8d, 8d), (8d, 102d), (152d, 8d), (152d, 102d) },
            tips.Select(tip => (tip.X, tip.Y)).Order().ToArray());

        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(Environment.NewLine, imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Shells);
        Assert.Equal(4, imported.Value.Geometry.Surfaces.Count(s => s.Value.Cone is not null));
        var mass = BrepMassProperties.Evaluate(imported.Value);
        Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent);
    }

    [Theory]
    [InlineData("size: [120mm, 70mm]", "size: [180mm, 70mm]", "feature-support-not-found:Recess")]
    [InlineData("depth: 12mm", "end: ThroughAll", "firmament-pocket-through-island:Recess")]
    [InlineData("Blind 10mm", "Blind 16mm", "BlindDrillToolCorridorAxialNoFloor")]
    [InlineData("Point2(8mm, 8mm)", "Point2(20mm, 50mm)", "compose-top-blind-drill-support:Southwest")]
    [InlineData("Point2(8mm, 8mm)", "Point2(79mm, 8mm)", "SectionStackBlindDrillToolEnvelopesIntersect")]
    public void IslandPocketKeepsContainmentAndBlindDrillClearance(string before, string after, string expected)
    {
        var built = FirmamentBuildAndExport.CompileForMeasurement(IslandPocketSource().Replace(before, after, StringComparison.Ordinal));
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic => diagnostic.Message.Contains(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void LProfileCounterbore_UsesSteppedSectionPlanAndPublishesSemanticDescendants()
    {
        var source = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../fixtures/Regression/CanonicalGeometry/profile-compose-l-bracket.firmament")))
            .Replace("Base Stock { Profile: Bracket; From: 0mm; To: 12mm; Role: Stock }", """
                Base Stock { Profile: Bracket; From: 0mm; To: 12mm; Role: Stock }
                Hole<Counterbore> CounterboredMount {
                    On: +Z
                    Center: Point2(-30mm, -10mm)
                    Diameter: 8mm
                    CounterboreDiameter: 14mm
                    CounterboreDepth: 4mm
                    End: ThroughAll
                }
                """, StringComparison.Ordinal);
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        Assert.Empty(parsed.Diagnostics);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        var counterbore = Assert.Single(stack.Feature.CounterboreHoles!);
        Assert.Equal(8d, counterbore.Diameter); Assert.Equal(14d, counterbore.CounterboreDiameter); Assert.Equal(4d, counterbore.CounterboreDepth);
        Assert.Equal(27782.12398023691d, stack.AnalyticVolume, 8);
        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        Assert.NotNull(emitted.Body); Assert.NotNull(emitted.Correspondence);
        Assert.Contains(emitted.Correspondence!.Descendants, item => item.SourceStableId == counterbore.StableId && item.Role == SemanticTopologyRole.HoleCounterboreMouthLoop);
        Assert.Contains(emitted.Correspondence.Descendants, item => item.SourceStableId == counterbore.StableId && item.Role == SemanticTopologyRole.HoleCounterboreWallFace);
        Assert.Contains(emitted.Correspondence.Descendants, item => item.SourceStableId == counterbore.StableId && item.Role == SemanticTopologyRole.HoleCounterboreShoulderLoop);
        Assert.Contains(emitted.Correspondence.Descendants, item => item.SourceStableId == counterbore.StableId && item.Role == SemanticTopologyRole.HoleCounterboreShaftWallFace);
        Assert.Contains(emitted.Correspondence.Descendants, item => item.SourceStableId == counterbore.StableId && item.Role == SemanticTopologyRole.HoleExitLoop);
    }

    [Theory]
    [InlineData("Point2(-20mm, 5mm) Diameter: 8mm CounterboreDiameter: 14mm CounterboreDepth: 4mm", "ComposeCounterboreFootprintLeavesProfileMaterial")]
    [InlineData("Point2(-30mm, -10mm) Diameter: 8mm CounterboreDiameter: 14mm CounterboreDepth: 13mm", "ComposeCounterboreDepthExceedsHost")]
    public void LProfileCounterbore_InvalidAdmission_IsTyped(string centerAndDimensions, string expected)
    {
        var source = """
            Model InvalidCounterbore {
                Units: mm
                Concept Struct Layout On XY { Rect2 Stock { Center: [0mm, 0mm]; Size: [40mm, 20mm] } }
                Profile Plate Using Layout { Loop Outer {
                    Segment South { Trace: Stock.Bottom; From: Stock.BottomLeft; To: Stock.BottomRight }
                    Segment East { Trace: Stock.Right; From: Stock.BottomRight; To: Stock.TopRight }
                    Segment North { Trace: Stock.Top; From: Stock.TopRight; To: Stock.TopLeft }
                    Segment West { Trace: Stock.Left; From: Stock.TopLeft; To: Stock.BottomLeft }
                } }
                Struct Body { Compose Body {
                    Base Stock { Profile: Plate; From: 0mm; To: 12mm; Role: Stock }
                    Hole<Counterbore> Bad { On: +Z Center: CENTER Diameter: 8mm CounterboreDiameter: 14mm CounterboreDepth: 4mm End: ThroughAll }
                } }
            }
            """.Replace("CENTER Diameter: 8mm CounterboreDiameter: 14mm CounterboreDepth: 4mm", centerAndDimensions, StringComparison.Ordinal);
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        Assert.Null(parsed.Feature);
        Assert.Contains(parsed.Diagnostics, diagnostic => diagnostic.StartsWith(expected, StringComparison.Ordinal));
    }

    [Fact]
    public void SemanticCapsuleSlot_LowersToExactProfileAndPublishesStableDescendants()
    {
        var source = File.ReadAllText(CompositionFixture(Path.Combine("valid", "semantic-capsule-slot-through.firmament")));
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        Assert.Empty(parsed.Diagnostics);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        var slot = Assert.Single(stack.Feature.CapsuleSlots!);
        Assert.Equal(20d, slot.Radius); Assert.Equal(40d, slot.StraightSpan);
        var profile = parsed.Profiles[slot.ProfileReference];
        Assert.Equal(2, profile.Loops.Single().Segments.Count(x => x.Geometry is LineArcLineSegment2D));
        Assert.Equal(2, profile.Loops.Single().Segments.Count(x => x.Geometry is LineArcCircularArc2D));
        Assert.Equal(20d * 40d + Math.PI * 20d * 20d, 2056.6370614359173d, 8);
        Assert.Equal((200d * 100d - (40d * 40d + Math.PI * 20d * 20d)) * 20d, stack.AnalyticVolume, 8);
        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        Assert.NotNull(emitted.Body); Assert.NotNull(emitted.Correspondence);
        Assert.Contains(emitted.Correspondence!.Descendants, x => x.Role == SemanticTopologyRole.SlotEntryLoop);
        Assert.Equal(2, emitted.Correspondence.Descendants.Count(x => x.Role == SemanticTopologyRole.SlotStraightWallFace));
        Assert.Equal(2, emitted.Correspondence.Descendants.Count(x => x.Role == SemanticTopologyRole.SlotEndWallFace));
    }

    [Fact]
    public void SemanticRoundedRectangleSlot_LowersToExactProfileAndPublishesStableDescendants()
    {
        var source = File.ReadAllText(CompositionFixture(Path.Combine("valid", "semantic-rounded-rectangle-slot-through.firmament")));
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        Assert.Empty(parsed.Diagnostics);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        var slot = Assert.Single(stack.Feature.RoundedRectangleSlots!);
        Assert.Equal(10d, slot.CornerRadius);
        var segments = parsed.Profiles[slot.ProfileReference].Loops.Single().Segments;
        Assert.Equal(4, segments.Count(x => x.Geometry is LineArcLineSegment2D));
        Assert.Equal(4, segments.Count(x => x.Geometry is LineArcCircularArc2D));
        var expectedArea = 80d * 40d - (4d - Math.PI) * 10d * 10d;
        Assert.Equal((200d * 100d - expectedArea) * 20d, stack.AnalyticVolume, 8);
        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        Assert.Equal(4, emitted.Correspondence!.Descendants.Count(x => x.Role == SemanticTopologyRole.SlotStraightWallFace));
        Assert.Equal(4, emitted.Correspondence.Descendants.Count(x => x.Role == SemanticTopologyRole.SlotEndWallFace));
    }

    [Theory]
    [InlineData("add-overlapped-by-remove.firmament", 418d, 4090d, 1)]
    [InlineData("overlapping-removes.firmament", 304d, 5520d, 1)]
    [InlineData("shared-boundary-adds.firmament", 600d, 5000d, 0)]
    [InlineData("crossing-removal-notch.firmament", 352d, 3760d, 0)]
    public void RemainingMaterialPolicies_AgreeAcrossArrangementBrepStepAndM8(string fixture, double finalArea, double volume, int holes)
    {
        var source = File.ReadAllText(CompositionFixture(fixture));
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        Assert.Empty(parsed.Diagnostics);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        var finalSlab = stack.Slabs.OrderBy(x => x.To).Last();
        Assert.Equal(finalArea, PrismaticSectionStackCompiler.Area(finalSlab.Region), 8);
        Assert.Equal(holes, finalSlab.Region.Holes.Count);
        Assert.Equal(volume, stack.AnalyticVolume, 8);

        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(emitted.Body);
        var inMemory = BrepMassProperties.Evaluate(body);
        Assert.NotEqual(BrepMassPropertiesStatus.Unavailable, inMemory.Status);
        Assert.InRange(Math.Abs(inMemory.AbsoluteVolume - volume), 0d, 0.01d);
        var step = Step242Exporter.ExportBody(body, new Step242ExportOptions { BrepExportPreflightMode = BrepExportPreflightMode.Enforce });
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(x => x.Message)));
        var imported = Step242Importer.ImportBody(step.Value);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(x => x.Message)));
        var m8 = BrepMassProperties.Evaluate(imported.Value);
        Assert.NotEqual(BrepMassPropertiesStatus.Unavailable, m8.Status);
        Assert.InRange(Math.Abs(m8.AbsoluteVolume - volume), 0d, 0.01d);
    }

    [Fact]
    public void AddOverlappedByRemove_OperationEnumerationDoesNotChangeNormalizedMaterial()
    {
        var source = File.ReadAllText(CompositionFixture("add-overlapped-by-remove.firmament"));
        var reversed = source.Replace(
            "  Add Pad { Profile: AddProfile; From: 5mm; To: 10mm; Role: Pad }\n  Remove Relief { Profile: RemoveProfile; From: 5mm; To: 10mm; Role: Relief }",
            "  Remove Relief { Profile: RemoveProfile; From: 5mm; To: 10mm; Role: Relief }\n  Add Pad { Profile: AddProfile; From: 5mm; To: 10mm; Role: Pad }",
            StringComparison.Ordinal);
        var a = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(PrismaticProfileCompositionParser.Parse(source), out var da));
        var b = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(PrismaticProfileCompositionParser.Parse(reversed), out var db));
        Assert.Empty(da); Assert.Empty(db);
        Assert.Equal(a.AnalyticVolume, b.AnalyticVolume, 10);
        Assert.Equal(a.Slabs.Select(x => PrismaticSectionStackCompiler.Area(x.Region)), b.Slabs.Select(x => PrismaticSectionStackCompiler.Area(x.Region)));
        Assert.Equal(a.Slabs.Select(x => x.Region.Holes.Count), b.Slabs.Select(x => x.Region.Holes.Count));
    }

    [Theory]
    [InlineData("ProfilePlane: XY", "ProfilePlane: YZ", "compose-placement-plane-axis-mismatch")]
    [InlineData("ReferenceDirection: +X", "ReferenceDirection: +Z", "compose-placement-reference-parallel-to-axis")]
    public void ExplicitComposePlacement_RejectsInvalidFrameInsteadOfIgnoringIt(string before, string after, string expected)
    {
        var source = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "Compatibility", "LegacyV1", "Reconstruction", "nist_ctc_01", "ctc01_prismatic_blockout_x2.firmament")));
        var parsed = PrismaticProfileCompositionParser.Parse(source.Replace(before, after, StringComparison.Ordinal));
        Assert.Null(parsed.Feature);
        Assert.Contains(parsed.Diagnostics, diagnostic => diagnostic.Contains(expected, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("XY", "+Z", "+X", 9d, 18d, 30d, 11d, 22d, 36d)]
    [InlineData("XY", "-Z", "+X", 9d, 18d, 24d, 11d, 22d, 30d)]
    [InlineData("YZ", "+X", "+Y", 10d, 19d, 28d, 16d, 21d, 32d)]
    [InlineData("YZ", "-X", "+Y", 4d, 19d, 28d, 10d, 21d, 32d)]
    [InlineData("XZ", "+Y", "+X", 9d, 20d, 28d, 11d, 26d, 32d)]
    [InlineData("XZ", "-Y", "+X", 9d, 14d, 28d, 11d, 20d, 32d)]
    public void ExplicitComposePlacement_EmbedsOneLocalSectionStackAlongEverySignedPrincipalAxis(
        string plane, string axis, string reference,
        double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
    {
        var source = $$"""
            Model OrientedCompose {
              Units: mm
              Concept Struct Layout On XY { Rect2 Stock { Center: [0mm, 0mm]; Size: [2mm, 4mm] } }
              Profile StockProfile Using Layout { Loop Outer {
                Segment South { Trace: Stock.Bottom; From: Stock.BottomLeft; To: Stock.BottomRight }
                Segment East { Trace: Stock.Right; From: Stock.BottomRight; To: Stock.TopRight }
                Segment North { Trace: Stock.Top; From: Stock.TopRight; To: Stock.TopLeft }
                Segment West { Trace: Stock.Left; From: Stock.TopLeft; To: Stock.BottomLeft }
              } }
              Struct Body { Compose Body {
                Placement Frame { Anchor: [10mm, 20mm, 30mm]; ProfilePlane: {{plane}}; Axis: {{axis}}; ReferenceDirection: {{reference}} }
                Base Stock { Profile: StockProfile; From: 0mm; To: 6mm; Role: Stock }
              } }
            }
            """;
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        Assert.Empty(parsed.Diagnostics);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(PrismaticSectionStackEmitter.Emit(stack).Body);
        var bounds = VertexBounds(body);
        Assert.Equal(new Aetheris.Kernel.Core.Math.Point3D(minX, minY, minZ), bounds.Min);
        Assert.Equal(new Aetheris.Kernel.Core.Math.Point3D(maxX, maxY, maxZ), bounds.Max);

        var step = Step242Exporter.ExportBody(body, new Step242ExportOptions { BrepExportPreflightMode = BrepExportPreflightMode.Enforce });
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(item => item.Message)));
        var imported = Step242Importer.ImportBody(step.Value);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(item => item.Message)));
        Assert.Equal(bounds, VertexBounds(imported.Value));
    }

    private static Aetheris.Kernel.Core.Math.BoundingBox3D VertexBounds(Aetheris.Kernel.Core.Brep.BrepBody body)
    {
        var points = body.Topology.Vertices.Select(vertex =>
        {
            Assert.True(body.TryGetVertexPoint(vertex.Id, out var point));
            return point;
        }).ToArray();
        return new(
            new(points.Min(point => point.X), points.Min(point => point.Y), points.Min(point => point.Z)),
            new(points.Max(point => point.X), points.Max(point => point.Y), points.Max(point => point.Z)));
    }

    [Theory]
    [InlineData("point-only-tangent-connection.firmament", "point-only-tangent-or-zero-width-ligament")]
    [InlineData("zero-width-ligament.firmament", "point-only-tangent-or-zero-width-ligament")]
    [InlineData("contradictory-coincident-add-remove.firmament", "contradictory-coincident-add-remove-boundary")]
    [InlineData("ambiguous-tangent-crossing.firmament", "ambiguous-tangent-crossing")]
    [InlineData("dangling-arrangement-fragment.firmament", "endpoint mismatch")]
    [InlineData("unresolved-angular-ordering.firmament", "unresolved-angular-order")]
    public void InvalidMaterialPolicies_RejectBeforeBrepEmission(string fixture, string expectedDiagnostic)
    {
        var parsed = PrismaticProfileCompositionParser.Parse(File.ReadAllText(CompositionFixture(Path.Combine("invalid", fixture))));
        var stack = PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics);
        Assert.Null(stack);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Contains(expectedDiagnostic, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("thin-offset-box-union.firmament", 240.00062940002218d)]
    [InlineData("small-circular-crescent-compose.firmament", 3.3749437490436075e-11d)]
    public void SectionStackRetainsSmallPositiveMaterial(string fixture, double expectedVolume)
    {
        var source = File.ReadAllText(CompositionFixture(Path.Combine("valid", fixture)));
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(
            PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        Assert.InRange(stack.AnalyticVolume, expectedVolume * (1d - 1e-8), expectedVolume * (1d + 1e-8));

        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Bodies);
        Assert.Single(imported.Value.Topology.Shells);
    }

    [Fact]
    public void ThinBoxStepRetainsBothTopStations()
    {
        var source = File.ReadAllText(CompositionFixture(Path.Combine("valid", "thin-offset-box-union.firmament")));
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var stations = imported.Value.Topology.Vertices.Select(vertex =>
        {
            Assert.True(imported.Value.TryGetVertexPoint(vertex.Id, out var point));
            return point.Z;
        }).Distinct().Order();
        Assert.Equal(new[] { -0.00001d, 0d, 4d, 4.00000005d }, stations);
    }

    [Fact]
    public void TracedCircularCrescentSharesTheAnalyticProfileJunctions()
    {
        var source = File.ReadAllText(CompositionFixture(Path.Combine("valid", "small-circular-crescent-extrude.firmament")));
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var body = Assert.IsType<BrepBody>(built.Value.RuntimeBody);
        Assert.Equal(8, body.Topology.Vertices.Count());
        var imported = Step242Importer.ImportBody(built.Value.StepText);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        Assert.Single(imported.Value.Topology.Shells);
    }

    [Fact]
    public void IdenticalCircularCutLeavesNoMaterial()
    {
        var source = File.ReadAllText(CompositionFixture(Path.Combine("valid", "small-circular-crescent-compose.firmament")))
            .Replace("[0.000015mm, 0mm]", "[0mm, 0mm]", StringComparison.Ordinal);
        var built = FirmamentBuildAndExport.CompileForMeasurement(source);
        Assert.False(built.IsSuccess);
        Assert.Contains(built.Diagnostics, diagnostic => diagnostic.Message == "compose-no-material-slabs");
    }

    [Fact]
    public void DisconnectedFinalMaterialIsRejectedByThreeDimensionalConnectivity()
    {
        var parsed = PrismaticProfileCompositionParser.Parse(File.ReadAllText(CompositionFixture(Path.Combine("invalid", "disconnected-final-material.firmament"))));
        var stack = PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics);
        Assert.NotNull(stack);
        Assert.Empty(diagnostics);
        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        Assert.Null(emitted.Body);
        Assert.Contains(emitted.Diagnostics, diagnostic => diagnostic.StartsWith("compose-rejected:disconnected-3d-solid", StringComparison.Ordinal));
    }

    [Fact]
    public void Ctc01Blockout_AllAuthoritativeFacesTessellateForM8()
    {
        var source = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "Compatibility", "LegacyV1", "Reconstruction", "nist_ctc_01", "ctc01_prismatic_blockout_x2.firmament")));
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(emitted.Body);
        Assert.Equal(2, Assert.Single(stack.Transitions, transition => transition.Level == -60d).DownwardRegions.Count);
        var mesh = BrepDisplayTessellator.Tessellate(body, DisplayTessellationOptions.Default);
        Assert.True(mesh.IsSuccess, string.Join(" | ", mesh.Diagnostics.Select(x => x.Message)));
        var empty = body.Topology.Faces.Where(face => !mesh.Value.FacePatches.Any(patch => patch.FaceId == face.Id && patch.TriangleIndices.Count >= 3)).Select(face => face.Id.Value).ToArray();
        Assert.True(empty.Length == 0, $"empty faces={string.Join(',', empty)}; diagnostics={string.Join(" | ", mesh.Diagnostics.Select(x => x.Message))}");
        var m8 = BrepMassProperties.Evaluate(body);
        Assert.NotEqual(BrepMassPropertiesStatus.Unavailable, m8.Status);
        Assert.InRange(Math.Abs(m8.AbsoluteVolume - stack.AnalyticVolume), 0d, 5d);
    }

    [Fact]
    public void Ctc01X4_MultipleCurvedInnerLoopsTessellateAndRespectVoidOrientation()
    {
        var source = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "Compatibility", "LegacyV1", "Reconstruction", "nist_ctc_01", "ctc01_prismatic_blockout_x4.firmament")));
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);

        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(emitted.Body);
        var holeWalls = emitted.Correspondence!.Descendants
            .Where(descendant => descendant.Role == SemanticTopologyRole.HoleWallFace)
            .Select(descendant => descendant.Face!.Value)
            .Distinct()
            .ToArray();
        // Each hole's wall is one seamed face running whole through the section levels.
        Assert.Equal(4, holeWalls.Length);
        Assert.All(holeWalls, face => Assert.False(body.Bindings.FaceBindings.Single(binding => binding.FaceId == face).Orientation.IsAlignedWithSurface));

        var m8 = BrepMassProperties.Evaluate(body);
        Assert.NotEqual(BrepMassPropertiesStatus.Unavailable, m8.Status);
        Assert.True(m8.IsEnclosed, string.Join(" | ", m8.Diagnostics));
        Assert.True(m8.IsOrientationConsistent, string.Join(" | ", m8.Diagnostics));
        Assert.InRange(Math.Abs(m8.AbsoluteVolume - stack.AnalyticVolume), 0d, m8.ErrorBound ?? 0d);
    }

    [Fact]
    public void MixedLineArcAdditiveOverlap_PreservesAnalyticCurvesAcrossStepRoundTrip()
    {
        var source = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "Regression", "ProfileComposition", "mixed-line-arc-additive-overlap.firmament")));
        var parsed = PrismaticProfileCompositionParser.Parse(source);
        Assert.Empty(parsed.Diagnostics);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        var top = Assert.Single(stack.Slabs, x => x.From == 10d && x.To == 15d);
        Assert.Equal(458.72298071147134d, PrismaticSectionStackCompiler.Area(top.Region), 8);
        Assert.NotNull(top.Arrangement);
        Assert.Equal(4, top.Region.Outer.Loops[0].Segments.Count(x => x.Geometry is LineArcCircularArc2D));
        Assert.True(top.Arrangement!.AtomicFragments.Count > top.Arrangement.RetainedBoundaryFragmentCount);
        Assert.Contains(top.Arrangement.AtomicFragments, x => x.Source.Segment == "ArcEast" && x.StableId.EndsWith("part1", StringComparison.Ordinal));

        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        Assert.DoesNotContain(emitted.Diagnostics, x => x.Contains("rejected", StringComparison.Ordinal));
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(emitted.Body);
        var inMemory = BrepMassProperties.Evaluate(body);
        Assert.True(inMemory.IsEnclosed, string.Join(" | ", inMemory.Diagnostics));
        Assert.InRange(Math.Abs(inMemory.AbsoluteVolume - stack.AnalyticVolume), 0d, 0.01d);
        Assert.Equal(4, body.Geometry.Surfaces.Count(x => x.Value.Kind == Aetheris.Kernel.Core.Geometry.SurfaceGeometryKind.Cylinder));
        var step = Step242Exporter.ExportBody(body, new Step242ExportOptions { BrepExportPreflightMode = BrepExportPreflightMode.Enforce });
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(x => x.Message)));
        Assert.DoesNotContain("B_SPLINE", step.Value, StringComparison.OrdinalIgnoreCase);
        var reimported = Step242Importer.ImportBody(step.Value);
        Assert.True(reimported.IsSuccess, string.Join(" | ", reimported.Diagnostics.Select(x => x.Message)));
        var reimportedMass = BrepMassProperties.Evaluate(reimported.Value);
        Assert.True(reimportedMass.IsEnclosed, string.Join(" | ", reimportedMass.Diagnostics));
        Assert.InRange(Math.Abs(reimportedMass.AbsoluteVolume - stack.AnalyticVolume), 0d, 0.01d);
    }

    [Theory]
    [InlineData("additive", 6400d, 480d, 0)]
    [InlineData("removal", 5520d, 304d, 1)]
    public void ProperOverlaps_NormalizeToOneExactSectionStack(string kind, double expectedVolume, double expectedTopArea, int expectedHoles)
    {
        var parsed = PrismaticProfileCompositionParser.Parse(OverlapSource(kind));
        Assert.Empty(parsed.Diagnostics);
        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics));
        Assert.Empty(diagnostics);
        var top = Assert.Single(stack.Slabs, x => x.From == 10d && x.To == 15d);
        Assert.Equal(expectedTopArea, PrismaticSectionStackCompiler.Area(top.Region), 6);
        Assert.Equal(expectedHoles, top.Region.Holes.Count);
        Assert.NotNull(top.Arrangement);
        Assert.True(top.Arrangement!.IntersectionVertices.Count > 0);
        Assert.True(top.Arrangement.RetainedBoundaryFragmentCount < top.Arrangement.AtomicFragments.Count || top.Arrangement.CoincidentFragmentCount > 0);
        Assert.Equal(expectedVolume, stack.AnalyticVolume, 6);

        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(emitted.Body);
        Assert.Equal(expectedVolume, BrepMassProperties.Evaluate(body).AbsoluteVolume, 6);
        var step = Step242Exporter.ExportBody(body, new Step242ExportOptions { BrepExportPreflightMode = BrepExportPreflightMode.Enforce });
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(x => x.Message)));
        var reimported = Step242Importer.ImportBody(step.Value);
        Assert.True(reimported.IsSuccess, string.Join(" | ", reimported.Diagnostics.Select(x => x.Message)));
        Assert.Equal(expectedVolume, BrepMassProperties.Evaluate(reimported.Value).AbsoluteVolume, 6);
    }

    [Theory]
    [InlineData("shallow-pocket", 3808d)]
    [InlineData("through-cut", 3640d)]
    public void NestedRect2Composition_PreservesAnalyticVolumeAcrossStepRoundTrip(string kind, double expectedVolume)
    {
        var parsed = PrismaticProfileCompositionParser.Parse(Source(kind));
        Assert.Empty(parsed.Diagnostics);

        var stack = Assert.IsType<PrismaticSectionStackConstruction>(PrismaticSectionStackCompiler.Normalize(parsed, out var normalizeDiagnostics));
        Assert.Empty(normalizeDiagnostics);
        Assert.Equal(expectedVolume, stack.AnalyticVolume, 6);

        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        Assert.DoesNotContain(emitted.Diagnostics, d => d.StartsWith("compose-rejected", StringComparison.Ordinal));
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(emitted.Body);
        var inMemory = BrepMassProperties.Evaluate(body);
        Assert.True(inMemory.IsEnclosed, string.Join(" | ", inMemory.Diagnostics));
        Assert.Equal(expectedVolume, inMemory.AbsoluteVolume, 6);

        var step = Step242Exporter.ExportBody(body, new Step242ExportOptions { BrepExportPreflightMode = BrepExportPreflightMode.Enforce });
        Assert.True(step.IsSuccess, string.Join(" | ", step.Diagnostics.Select(d => d.Message)));
        var imported = Step242Importer.ImportBody(step.Value);
        Assert.True(imported.IsSuccess, string.Join(" | ", imported.Diagnostics.Select(d => d.Message)));
        var reimported = BrepMassProperties.Evaluate(imported.Value);
        Assert.True(reimported.IsEnclosed, string.Join(" | ", reimported.Diagnostics));
        Assert.Equal(expectedVolume, reimported.AbsoluteVolume, 6);
    }

    [Fact]
    public void SemanticThroughShaftHoles_UseActualHostBoundaryAndPublishTypedCorrespondence()
    {
        var source = """
            Concept Struct Layout On XY {
                Rect2 BaseGuide { Center: [0mm, 0mm]; Size: [30mm, 20mm]; Role: ProfileGuide }
                Rect2 PadGuide { Center: [0mm, 0mm]; Size: [6mm, 6mm]; Role: ProfileGuide }
            }
            Profile BaseProfile Using Layout { Loop Outer {
                Segment South { Trace: BaseGuide.Bottom; From: BaseGuide.BottomLeft; To: BaseGuide.BottomRight }
                Segment East { Trace: BaseGuide.Right; From: BaseGuide.BottomRight; To: BaseGuide.TopRight }
                Segment North { Trace: BaseGuide.Top; From: BaseGuide.TopRight; To: BaseGuide.TopLeft }
                Segment West { Trace: BaseGuide.Left; From: BaseGuide.TopLeft; To: BaseGuide.BottomLeft }
            } }
            Profile PadProfile Using Layout { Loop Outer {
                Segment South { Trace: PadGuide.Bottom; From: PadGuide.BottomLeft; To: PadGuide.BottomRight }
                Segment East { Trace: PadGuide.Right; From: PadGuide.BottomRight; To: PadGuide.TopRight }
                Segment North { Trace: PadGuide.Top; From: PadGuide.TopRight; To: PadGuide.TopLeft }
                Segment West { Trace: PadGuide.Left; From: PadGuide.TopLeft; To: PadGuide.BottomLeft }
            } }
            Struct Composition { Compose Body {
                Base Stock { Profile: BaseProfile; From: 0mm; To: 10mm; Role: Stock }
                Add Pad { Profile: PadProfile; From: 10mm; To: 15mm; Role: Pad }
                Hole<Shaft> LeftMount { Center: [-10mm, 3mm]; Diameter: 4mm; End: ThroughAll; Role: MountingHole }
                Hole<Shaft> RightMount { Center: [10mm, 3mm]; Diameter: 4mm; End: ThroughAll; Role: MountingHole }
            } }
            """;

        var parsed = PrismaticProfileCompositionParser.Parse(source);
        Assert.Empty(parsed.Diagnostics);
        Assert.Equal(2, parsed.Feature!.ShaftHoles!.Count);
        var normalized = PrismaticSectionStackCompiler.Normalize(parsed, out var diagnostics);
        Assert.True(normalized is not null, string.Join(" | ", diagnostics));
        var stack = normalized!;
        Assert.Empty(diagnostics);
        Assert.Equal(2, Assert.Single(stack.Slabs, slab => slab.From == 0d && slab.To == 10d).Region.Holes.Count);
        Assert.Equal(6180d - 80d * Math.PI, stack.AnalyticVolume, 8);

        var emitted = PrismaticSectionStackEmitter.Emit(stack);
        Assert.DoesNotContain(emitted.Diagnostics, diagnostic => diagnostic.StartsWith("compose-rejected", StringComparison.Ordinal));
        var body = Assert.IsType<Aetheris.Kernel.Core.Brep.BrepBody>(emitted.Body);
        var correspondence = Assert.IsType<SemanticTopologyCorrespondence>(emitted.Correspondence);
        const string sourceId = "hole:Body.LeftMount";
        Assert.Single(correspondence.Descendants, descendant => descendant.SourceStableId == sourceId && descendant.Role == SemanticTopologyRole.HoleEntryLoop);
        Assert.Single(correspondence.Descendants, descendant => descendant.SourceStableId == sourceId && descendant.Role == SemanticTopologyRole.HoleExitLoop);
        Assert.Equal(1, correspondence.Descendants.Count(descendant => descendant.SourceStableId == sourceId && descendant.Role == SemanticTopologyRole.HoleWallFace));
        var wallFaceIds = correspondence.Descendants.Where(descendant => descendant.SourceStableId == sourceId && descendant.Role == SemanticTopologyRole.HoleWallFace).Select(descendant => descendant.Face!.Value).ToHashSet();
        var wallDisplayFaces = AnalyticDisplayPacketBuilder.Build(body).AnalyticFaces.Where(face => wallFaceIds.Contains(face.FaceId)).ToArray();
        Assert.Single(wallDisplayFaces);
        Assert.All(wallDisplayFaces, face =>
        {
            Assert.NotNull(face.DomainHint);
            // A seamed wall goes all the way round: no angular bound.
            Assert.Null(face.DomainHint!.Value.MinU); Assert.Null(face.DomainHint.Value.MaxU);
            Assert.Equal(10d, face.DomainHint.Value.MaxV!.Value - face.DomainHint.Value.MinV!.Value, 8);
        });
        var entry = SemanticTopologySelectionResolver.Resolve(body, correspondence,
            new("selection:left-entry", "LeftEntry", "Body", [sourceId], SemanticTopologyRole.HoleEntryLoop, SemanticSelectionRequirement.ClosedLoop, "test"));
        Assert.True(entry.Succeeded, string.Join(" | ", entry.Diagnostics));
        Assert.True(entry.IsClosed);
        var entryEdge = body.Topology.Edges.Single(edge => edge.Id == body.Topology.Coedges.First(coedge => coedge.LoopId == entry.Descendants.Single().Loop).EdgeId);
        Assert.True(body.TryGetVertexPoint(entryEdge.StartVertexId, out var entryPoint));
        Assert.Equal(10d, entryPoint.Z, 8);
    }

    private static string Source(string kind) => $$"""
        Concept Struct Layout On XY {
            Rect2 Base { Center: [0mm, 0mm]; Size: [20mm, 20mm]; Role: ProfileGuide }
            Rect2 Inner { Center: [0mm, 0mm]; Size: [{{(kind == "shallow-pocket" ? 8 : 6)}}mm, {{(kind == "shallow-pocket" ? 8 : 6)}}mm]; Role: ProfileGuide }
        }
        Profile Plate Using Layout { Loop Outer {
            Segment South { Trace: Base.Bottom; From: Base.BottomLeft; To: Base.BottomRight }
            Segment East { Trace: Base.Right; From: Base.BottomRight; To: Base.TopRight }
            Segment North { Trace: Base.Top; From: Base.TopRight; To: Base.TopLeft }
            Segment West { Trace: Base.Left; From: Base.TopLeft; To: Base.BottomLeft }
        } }
        Profile Void Using Layout { Loop Outer {
            Segment South { Trace: Inner.Bottom; From: Inner.BottomLeft; To: Inner.BottomRight }
            Segment East { Trace: Inner.Right; From: Inner.BottomRight; To: Inner.TopRight }
            Segment North { Trace: Inner.Top; From: Inner.TopRight; To: Inner.TopLeft }
            Segment West { Trace: Inner.Left; From: Inner.TopLeft; To: Inner.BottomLeft }
        } }
        Struct Composition { Compose Body {
            Base Stock { Profile: Plate; From: 0mm; To: 10mm; Role: Stock }
            Remove Cut { Profile: Void; From: {{(kind == "shallow-pocket" ? 7 : 0)}}mm; To: 10mm; Role: Relief }
        } }
        """;

    private static string OverlapSource(string kind) => $$"""
        Concept Struct Layout On XY {
            Rect2 BaseGuide { Center: [0mm, 0mm]; Size: [20mm, 20mm]; Role: ProfileGuide }
            Rect2 LeftGuide { Center: [-3mm, 10mm]; Size: [10mm, 10mm]; Role: ProfileGuide }
            Rect2 RightGuide { Center: [3mm, 10mm]; Size: [10mm, 10mm]; Role: ProfileGuide }
            Rect2 VoidLeftGuide { Center: [-2mm, 0mm]; Size: [8mm, 8mm]; Role: ProfileGuide }
            Rect2 VoidRightGuide { Center: [2mm, 0mm]; Size: [8mm, 8mm]; Role: ProfileGuide }
        }
        {{RectProfile("BaseProfile", "BaseGuide")}}
        {{RectProfile("LeftProfile", kind == "additive" ? "LeftGuide" : "VoidLeftGuide")}}
        {{RectProfile("RightProfile", kind == "additive" ? "RightGuide" : "VoidRightGuide")}}
        Struct Composition { Compose Body {
            Base Stock { Profile: BaseProfile; From: 0mm; To: 15mm; Role: Stock }
            {{(kind == "additive" ? "Add Left { Profile: LeftProfile; From: 10mm; To: 15mm; Role: Pad }\n            Add Right { Profile: RightProfile; From: 10mm; To: 15mm; Role: Pad }" : "Remove Left { Profile: LeftProfile; From: 10mm; To: 15mm; Role: Relief }\n            Remove Right { Profile: RightProfile; From: 10mm; To: 15mm; Role: Relief }")}}
        } }
        """;

    private static string RectProfile(string profile, string guide) => $$"""
        Profile {{profile}} Using Layout { Loop Outer {
            Segment South { Trace: {{guide}}.Bottom; From: {{guide}}.BottomLeft; To: {{guide}}.BottomRight }
            Segment East { Trace: {{guide}}.Right; From: {{guide}}.BottomRight; To: {{guide}}.TopRight }
            Segment North { Trace: {{guide}}.Top; From: {{guide}}.TopRight; To: {{guide}}.TopLeft }
            Segment West { Trace: {{guide}}.Left; From: {{guide}}.TopLeft; To: {{guide}}.BottomLeft }
        } }
        """;

    private static string CompositionFixture(string name)
    {
        var invalidPrefix = "invalid" + Path.DirectorySeparatorChar;
        return name.StartsWith(invalidPrefix, StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "Invalid", "ProfileComposition", name[invalidPrefix.Length..]))
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "Regression", "ProfileComposition", name));
    }
}
