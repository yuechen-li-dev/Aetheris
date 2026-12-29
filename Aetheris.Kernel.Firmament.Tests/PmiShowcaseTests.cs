using System.Numerics;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Step242;
using Aetheris.Kernel.Firmament.Visualization;

namespace Aetheris.Kernel.Firmament.Tests;

/// <summary>PMI on a composed machined part, as an engineer would specify it for manufacture.</summary>
[Trait("Suite", "Pmi")]
public sealed class PmiShowcaseTests
{
    private static string Fixture(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Aetheris.slnx"))) directory = directory.Parent;
        return Path.Combine(directory!.FullName, relative);
    }

    private static string Showcase() => File.ReadAllText(Fixture("fixtures/Canonical/PMI/showcase-bearing-mount.firmament"));

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 2)]
    [InlineData(false, true, 2)]
    [InlineData(true, true, 3)]
    public void RepeatedLocationsShareInkOnlyWithinTheSameBundleAndLimits(bool bundles, bool changeLimit, int labels)
    {
        var source = Showcase();
        if (changeLimit) source = source.Replace("origin: face(-Y) to: left", "origin: face(-Y) to: left tolerance: PlusMinus(0.15mm)");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var display = PmiDisplayProjection.FromStep(result.Value.StepText,
            bundles: bundles ? Drawing.FirmamentDrawingCompiler.AuthoredPmiBundles(result.Value) : null);
        Assert.Equal(37, display.Count);
        var row = display.Where(a => a.Name is "LeftPocketFromC" or "RightPocketFromC" or "HubFromC").ToArray();
        Assert.Equal(3, row.Length);
        Assert.Equal(labels, row.Count(a => a.Panel is not null));
        Assert.Equal(labels, row.Select(a => (a.LabelPosition[0], a.LabelPosition[1])).Distinct().Count());
        Assert.Equal(3, row.Select(a => a.Anchor[0]).Distinct().Count());
        Assert.All(row, a => Assert.NotEmpty(a.DraftingLines!));
    }

    [Fact]
    public void BearingMountPanelsStaySeparateInPlanAndBothFrontObliques()
    {
        var step = FirmamentBuildAndExport.CompileSource(Showcase()).Value.StepText;
        var display = PmiDisplayProjection.FromStep(step);
        var panels = display.SelectMany(a => (a.Panel?.Positions ?? []).Chunk(12).Select(q => (a.Name, Quad: q))).ToArray();
        Assert.True(panels.Length >= 30);
        // Test actual backing quads, independently of the layout's conservative bounds.
        foreach (var eye in new[] { Vector3.UnitZ, new(-1, -1.27f, 1.1f), new(1, -1, 1) })
        {
            var x = eye == Vector3.UnitZ ? Vector3.UnitX : Vector3.Cross(Vector3.UnitZ, eye);
            var y = Vector3.Cross(eye, x);
            Vector2 Project(double[] p)
            {
                var v = new Vector3((float)p[0], (float)p[1], (float)p[2]);
                return new(Vector3.Dot(v, x), Vector3.Dot(v, y));
            }
            var quads = panels.Select(p => p.Quad.Chunk(3).Select(Project).ToArray()).ToArray();
            for (var i = 0; i < quads.Length; i++)
            {
                var a = quads[i];
                // A panel viewed edge-on has no readable area.
                if (Math.Abs(Cross(a[1] - a[0], a[3] - a[0])) < .001) continue;
                for (var j = i + 1; j < quads.Length; j++)
                    CheckClear(quads[j], panels[j].Name);
                foreach (var other in display.Where(r => r.Name != panels[i].Name))
                foreach (var line in other.DraftingLines ?? [])
                for (var k = 1; k < line.Length; ++k)
                    CheckClear([Project(line[k - 1]), Project(line[k])], other.Name);

                void CheckClear(Vector2[] b, string name)
                {
                    bool Separates(Vector2 edge)
                    {
                        float Along(Vector2 v) => Cross(edge, v);
                        return a.Max(Along) <= b.Min(Along) + .001 || b.Max(Along) <= a.Min(Along) + .001;
                    }
                    Assert.True(Separates(a[1] - a[0]) || Separates(a[3] - a[0]) ||
                        Separates(b[1] - b[0]) || Separates(b[^1] - b[0]), $"{eye}: {panels[i].Name} / {name}");
                }
            }
            static float Cross(Vector2 u, Vector2 v) => u.X * v.Y - u.Y * v.X;
        }
    }

    [Fact]
    public void PartInspectionSplitsRepeatedFeaturesWithoutACncJob()
    {
        var product = FirmamentBuildAndExport.CompileSource(Showcase()).Value;
        var plan = Cnc.CharacteristicPlan.From(product)!;
        Assert.Equal(37, plan.Items.Length);
        Assert.Equal(59, plan.Items.Sum(row => row.Sites.Length));
        Assert.All(plan.Items, row => Assert.Null(row.Review));
        var corners = plan.Items.Single(row => row.Item.Name == "PocketCorner").Sites;
        Assert.Equal(8, corners.Select(s => s.Target).Distinct().Count());
        Assert.Equal(8, corners.SelectMany(s => s.Faces).Distinct().Count());
        var holes = plan.Items.Single(row => row.Item.Name == "MountSize").Sites;
        var seats = plan.Items.Single(row => row.Item.Name == "MountSize.CounterboreDepth").Sites;
        Assert.Equal(4, holes.Length);
        foreach (var hole in holes)
        {
            var seat = seats.Single(s => s.Target == hole.Target);
            var shaftWall = product.RuntimeBody!.GetFaceSurface(new(Assert.Single(hole.Faces))).Cylinder!.Value;
            var seatWall = product.RuntimeBody.GetFaceSurface(new(Assert.Single(seat.Faces))).Cylinder!.Value;
            Assert.Equal(shaftWall.Origin.X, seatWall.Origin.X);
            Assert.Equal(shaftWall.Origin.Y, seatWall.Origin.Y);
            Assert.Equal(3.3, shaftWall.Radius, 6);
            Assert.Equal(5.5, seatWall.Radius, 6);
            Assert.Equal(hole.Target is "mountB" or "mountC" ? 53d : -53d, shaftWall.Origin.X);
        }
        Assert.Single(Cnc.CharacteristicPlan.From(product with { RuntimeCorrespondence = null })!.Items,
            r => r.Item.Name == "MountSize" && r.Sites.Length == 0 && r.Review != null);
    }

    [Fact]
    public void ShopLimitsResolveAtProjectionAndReachTheExportedPart()
    {
        var built = FirmamentBuildAndExport.CompileSource(Showcase());
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var product = built.Value;
        var rows = product.DimensionalRequirements;
        Assert.Equal(18, rows.Count(r => r.Source == "General"));
        Assert.Equal(2, rows.Count(r => r.Source == "Explicit"));
        Assert.Equal(22.021, rows.Single(d => d.Name == "BoreSize").Maximum);
        Assert.Equal(6.7, rows.Single(d => d.Name == "MountSize").Maximum);
        Assert.Equal("radius", rows.Single(d => d.Name == "PocketCorner").Rule);
        Assert.Equal("chamfer", rows.Single(d => d.Name == "EdgeBreak").Rule);
        var step = Step242SemanticPmiInspector.Inspect(product.StepText);
        foreach (var row in rows)
        {
            var item = Assert.Single(step.Items, i => (i.AuthoredName ?? i.Name) == row.Name);
            Assert.Equal(row.Plus, item.TolerancePlus);
            Assert.Equal(row.Minus, item.ToleranceMinus);
        }
        var pocket = Assert.Single(product.ToleranceStackups, s => s.Name == "PocketFloor");
        Assert.Equal(7.8, pocket.WorstCaseMinimum);
        Assert.Equal(8.2, pocket.WorstCaseMaximum);
        Assert.Equal(7.3, product.ToleranceStackups.Single(s => s.Name == "SeatFloor").WorstCaseMinimum);
        Assert.All(pocket.Contributions, t => Assert.Equal("Prototype.linear", t.Provenance));
    }

    [Fact]
    public void ADistanceWithoutATolerance_TakesTheGeneralOne_OrIsRefused()
    {
        static string Plate(string policy) => $$"""
            Model Plate {
              units: mm
              Profile outline = Rect2 { center: [0mm, 0mm]; size: [90mm, 50mm] }
              Compose Body { Base stock { profile: outline; from: 0mm; to: 8mm } }
              Pmi { {{policy}} Distance Width { between: [face(-X), face(+X)] value: 90mm } }
            }
            """;
        var built = FirmamentBuildAndExport.CompileSource(Plate("GeneralTolerance { policy: Standard.Tolerances.ISO2768m }"));
        Assert.True(built.IsSuccess, string.Join(" | ", built.Diagnostics.Select(d => d.Message)));
        var row = Assert.Single(built.Value.DimensionalRequirements, r => r.Name == "Width");
        Assert.Equal(("General", 0.3, 0.3), (row.Source, row.Plus, row.Minus));
        Assert.Equal(0.3, Assert.Single(Step242SemanticPmiInspector.Inspect(built.Value.StepText).Items, i => (i.AuthoredName ?? i.Name) == "Width").TolerancePlus);

        var refused = FirmamentBuildAndExport.CompileSource(Plate(""));
        Assert.Contains(refused.Diagnostics, d => d.Message.Contains("Distance requires tolerance, or a GeneralTolerance policy"));
    }

    [Fact]
    public void DerivedShopPolicyRetainsOverridesAcrossExpansion()
    {
        var source = Showcase().Replace("  Static boreDiameter:", """
              Static Refined: ShopAllowances = Prototype with { linear: 0.05mm }
              Static boreDiameter:
            """).Replace("policy: Prototype", "policy: Refined");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var stack = result.Value.ToleranceStackups.Single(s => s.Name == "PocketFloor");
        Assert.Equal(7.9, stack.WorstCaseMinimum);
        Assert.All(stack.Contributions, t => Assert.Equal("Refined.linear", t.Provenance));
        Assert.Equal(0.2, result.Value.DimensionalRequirements.Single(d => d.Name == "LeftPocketFromB").Plus);
        var loose = FirmamentBuildAndExport.CompileSource(source.Replace("linear: 0.05mm", "linear: 0.4mm"));
        Assert.False(loose.IsSuccess);
        Assert.Contains(loose.Diagnostics, d => d.Message.Contains("worst-case minimum 7.2"));
    }

    private static string ShopPlate() => File.ReadAllText(Fixture("fixtures/Canonical/PMI/tolerance-policy.firmament"));

    [Theory]
    [InlineData("", false)]
    [InlineData("; edition: 1989", true)]
    public void LibraryEditionFlowsIntoPmiStepAndStackups(string selector, bool pinned)
    {
        var source = Showcase().Replace("policy: Prototype", "policy: Standard.Tolerances.ISO2768m" + selector);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var product = result.Value;
        var rows = product.DimensionalRequirements;
        var step = Step242SemanticPmiInspector.Inspect(product.StepText);
        Assert.Equal(18, rows.Count(r => r.Source == "General"));
        foreach (var row in rows)
        {
            var item = Assert.Single(step.Items, i => (i.AuthoredName ?? i.Name) == row.Name);
            Assert.Equal(row.Plus, item.TolerancePlus);
            Assert.Equal(row.Minus, item.ToleranceMinus);
            if (row.Source == "Explicit")
            {
                Assert.Null(row.Edition);
                Assert.Null(row.Band);
                continue;
            }
            Assert.Equal(1989, row.Edition);
            Assert.Equal(pinned, row.EditionPinned);
            Assert.NotNull(row.Band);
        }
        Assert.Equal(0.2, rows.Single(d => d.Name == "EdgeBreak").Plus);
        Assert.Equal(0.1, rows.Single(d => d.Name == "PocketCorner").Plus);
        Assert.Equal(0.2, rows.Single(d => d.Name == "LeftPocketFromB").Plus);
        Assert.Equal(0.5, rows.Single(d => d.Name == "BlockLength").Plus);
        var floor = product.ToleranceStackups.Single(s => s.Name == "PocketFloor");
        Assert.Equal(7.7, floor.WorstCaseMinimum);
        Assert.Contains("ISO2768m@1989.linear (Medium row 2)", floor.Contributions[1].Provenance);
        Assert.Equal(7.1, product.ToleranceStackups.Single(s => s.Name == "SeatFloor").WorstCaseMinimum);
    }

    [Theory]
    [InlineData("f", 0.05, 0.2)]
    [InlineData("m", 0.1, 0.5)]
    [InlineData("c", 0.3, 1.2)]
    [InlineData("v", 0.5, 2.5)]
    public void LibraryClassesUseInclusiveUpperLimits(string grade, double depth, double length)
    {
        var source = ShopPlate().Replace("Shop; edition: 3", "Standard.Tolerances.ISO2768" + grade)
            .Replace("clearance >= 7.5mm", "clearance >= 6mm");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var rows = result.Value.DimensionalRequirements;
        Assert.Equal(depth, rows.Single(r => r.Name == "CutDepth").Plus);
        Assert.Equal(length, rows.Single(r => r.Name == "PlateLength").Plus);
    }

    [Fact]
    public void UncoveredSizesNeverBorrowTheNearestRow()
    {
        var source = ShopPlate().Replace("Shop; edition: 3", "Standard.Tolerances.ISO2768v")
            .Replace("radius: 4mm", "radius: 3mm").Replace("clearance >= 7.5mm", "clearance >= 6mm");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var corner = result.Value.DimensionalRequirements.Single(r => r.Name == "Corner");
        Assert.Equal("Unresolved", corner.Source);
        Assert.Null(corner.Maximum);
        Assert.Null(corner.Band);
        var missing = FirmamentBuildAndExport.CompileSource(source.Replace("Thickness - CutDepth", "Thickness - Corner"));
        Assert.False(missing.IsSuccess);
        Assert.Contains(missing.Diagnostics, d => d.Message.Contains("Corner is Unresolved"));
    }

    [Theory]
    [InlineData("; edition: 3", true)]
    [InlineData("", false)]
    public void ShopConceptSelectsAsymmetricTableRowsAndFixedMembers(string pin, bool pinned)
    {
        var result = FirmamentBuildAndExport.CompileSource(ShopPlate().Replace("Shop; edition: 3", "Shop" + pin));
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var plate = result.Value;
        var stack = Assert.Single(plate.ToleranceStackups);
        Assert.Equal(7.8, stack.WorstCaseMinimum);
        Assert.Equal(8.18, stack.WorstCaseMaximum);
        var depth = plate.DimensionalRequirements.Single(d => d.Name == "CutDepth");
        Assert.Equal(3, depth.Edition);
        Assert.Equal(pinned, depth.EditionPinned);
        Assert.Equal(1, depth.Band!.Row);
        Assert.Equal(5.96, depth.Minimum);
        Assert.Equal(6.08, depth.Maximum);
        Assert.Equal(0.1, plate.DimensionalRequirements.Single(d => d.Name == "Corner").Plus);
    }

    [Theory]
    [InlineData("Shop; edition: 3", "Standard.Tolerances.ISO2768m; edition: 1999", "unavailable")]
    [InlineData("Shop; edition: 3", "Standard.Tolerances.ISO2768x", "Select ISO2768f")]
    [InlineData("Shop; edition: 3", "Shop; edition: 4", "declares 3")]
    [InlineData("Shop; edition: 3", "Shop; edition: 3mm", "positive integer")]
    [InlineData("linear: ShopBand[]", "linear: Length", "Shop.linear")]
    [InlineData("linear: Sizes", "linear: Missing", "Shop.linear")]
    [InlineData("0.5mm, 6mm, 30mm", "0.5mm, 5mm, 30mm", "contiguous")]
    [InlineData("0.5mm, 6mm, 30mm", "0.5mm, 7mm, 30mm", "contiguous")]
    [InlineData("0.14mm", "-0.14mm", "nonnegative")]
    public void InvalidPoliciesRefuseInsteadOfFallingBack(string from, string to, string reason)
    {
        var result = FirmamentBuildAndExport.CompileSource(ShopPlate().Replace(from, to));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(reason, StringComparison.Ordinal));
    }

    [Fact]
    public void SignedChainUsesReversedAsymmetricLimitsAndSkipsBasicLocations()
    {
        var source = Showcase().Replace("target: [left.Depth, right.Depth]", "target: [left.Depth, right.Depth] tolerance: PlusMinus(0.3mm, 0.05mm)")
            .Replace("origin: face(-X) to: left", "origin: face(-X) to: left basic: true")
            .Replace("clearance >= 7.5mm", "clearance >= 7.6mm");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var row = result.Value.DimensionalRequirements.Single(d => d.Name == "LeftPocketFromB");
        Assert.Equal("Basic", row.Source);
        Assert.Null(row.Minimum);
        var stack = result.Value.ToleranceStackups.Single(s => s.Name == "PocketFloor");
        Assert.Equal(7.6, stack.WorstCaseMinimum);
        Assert.Equal(8.15, stack.WorstCaseMaximum);
        Assert.Equal("Explicit", stack.Contributions[1].Provenance);
        Assert.Equal(-0.3, stack.Contributions[1].LowerTolerance);
        var bogus = FirmamentBuildAndExport.CompileSource(source.Replace("BlockThickness - PocketDepth", "LeftPocketFromB - PocketDepth"));
        Assert.False(bogus.IsSuccess);
        Assert.Contains(bogus.Diagnostics, d => d.Message.Contains("LeftPocketFromB is Basic"));
    }

    [Theory]
    [InlineData("linear: 0.1mm", "linear: 0.3mm", "worst-case minimum 7.4")]
    [InlineData("linear: 0.1mm", "linear: -0.1mm", "positive Length")]
    [InlineData("policy: Prototype", "policy: Unknown", "Static Record")]
    [InlineData("GeneralTolerance { policy: Prototype }", "", "is Unresolved")]
    [InlineData("BlockThickness - PocketDepth", "BlockThickness + BlockThickness", "distinct PMI names")]
    [InlineData("BlockThickness - PocketDepth", "BlockThickness - Missing", "missing or ambiguous")]
    [InlineData("BlockThickness - PocketDepth", "BlockThickness * PocketDepth", "distinct PMI names")]
    [InlineData("dimension: boreDiameter", "dimension: boreDiameter tolerance: PlusMinus(0.1mm)", "one tolerance source")]
    public void BadLimitsAndChainsReject(string from, string to, string message)
    {
        var result = FirmamentBuildAndExport.CompileSource(Showcase().Replace(from, to));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(message, StringComparison.Ordinal));
    }

    private static string DatumPlate() => File.ReadAllText(Fixture("fixtures/Canonical/PMI/general-geometry.firmament"));

    [Fact]
    public void GeometricDefaultsPreserveIndividualOverridesAndPhysicalDatumReferences()
    {
        var product = FirmamentBuildAndExport.CompileSource(DatumPlate());
        Assert.True(product.IsSuccess, string.Join(" | ", product.Diagnostics.Select(d => d.Message)));
        var rows = product.Value.GeometricRequirements;
        Assert.Equal(4, rows.Count(r => r.Source == "General"));
        Assert.Equal(0.02, rows.Single(r => r.Name == "BaseForm").Tolerance);
        var special = rows.Single(r => r.Name == "Individual");
        Assert.Equal(0.005, special.Tolerance);
        Assert.Equal("Explicit", special.Source);
        Assert.Null(special.Policy);
        var axis = rows.Single(r => r.Name == "BoreSquare");
        Assert.True(axis.EditionPinned);
        Assert.Equal("FinishMill@2.perpendicularity", axis.Provenance);
        var step = Step242SemanticPmiInspector.Inspect(product.Value.StepText);
        var note = Assert.Single(step.Items, i => i.Kind == "Annotation");
        Assert.Contains("ISO2768m 1989 (pinned)", note.Text);
        Assert.Contains("FinishMill 2 (pinned)", note.Text);
        foreach (var row in rows)
        {
            var control = Assert.Single(step.Items, i => (i.AuthoredName ?? i.Name) == row.Name);
            Assert.Equal(row.Kind, control.Kind);
            Assert.Equal(row.Tolerance, control.Value);
            Assert.Equal(row.DatumReferences, control.DatumReferences);
            Assert.NotEmpty(control.GeometricFaceEntityIds);
        }
    }

    [Theory]
    [InlineData("Parallelism HubFace", "Perpendicularity HubFace", "not perpendicular")]
    [InlineData("face(hub.Top)", "face(-Z)", "coincides")]
    [InlineData("Cylindrical datumRefs: [A]", "Cylindrical datumRefs: [B]", "not perpendicular")]
    [InlineData("zone: Cylindrical", "", "zone: Cylindrical")]
    [InlineData("zone: Cylindrical datumRefs: [A]", "zone: Cylindrical datumRefs: [A, B]", "one planar datum")]
    [InlineData("Flatness BaseForm { target: face(-Z)", "Flatness BaseForm { target: bore", "Flatness needs a plane")]
    [InlineData("WallForm { target: bore", "WallForm { target: face(-Z)", "needs a cylindrical shaft")]
    [InlineData("geometryEdition: 2", "geometryEdition: 3", "geometryEdition must match")]
    [InlineData("flatness: 0.02mm", "flatness: 0mm", "positive untoleranced")]
    [InlineData("Cylindricity WallForm", "Roundness WallForm", "No general roundness")]
    public void InapplicableGeometricDefaultsFailClosed(string from, string to, string explanation)
    {
        var result = FirmamentBuildAndExport.CompileSource(DatumPlate().Replace(from, to));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains(explanation, StringComparison.Ordinal));
    }

    [Fact]
    public void GeneralAxisAndPlaneCheckDifferentDirectionsAndFollowRollingPolicy()
    {
        var source = DatumPlate().Replace("geometryEdition: 2", "")
            .Replace("Perpendicularity BoreSquare", "Parallelism BoreSquare")
            .Replace("Cylindrical datumRefs: [A]", "Cylindrical datumRefs: [B]")
            .Replace("Parallelism HubFace", "Perpendicularity HubFace")
            .Replace("face(hub.Top) tolerance: General datumRefs: [A]", "face(hub.Top) datumRefs: [B]");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics.Select(d => d.Message)));
        var rows = result.Value.GeometricRequirements;
        Assert.False(rows.Single(r => r.Name == "HubFace").EditionPinned);
        Assert.Equal(0.03, rows.Single(r => r.Name == "BoreSquare").Tolerance);
        Assert.Contains("FinishMill 2 (rolling)", result.Value.StepText);
    }

    private const string Plate = """
        Model P {
          units: mm
          Static d: Length = 8mm tol +0.1mm -0.05mm
          Profile s = Rect2 { center: [0mm, 0mm]; size: [60mm, 40mm] }
          Profile pad = Circle2 { center: [0mm, 0mm]; radius: 10mm }
          Compose body {
            Base stock { profile: s; from: 0mm; to: 8mm; role: Stock }
            Boss hub { on: Top; profile: pad; height: 6mm }
            Hole<Shaft> h { on: +Z; center: [0mm, 0mm]; diameter: d; end: ThroughAll }
            Hole<Shaft> a { on: +Z; center: [-22mm, -12mm]; diameter: 5mm; end: ThroughAll }
            Hole<Shaft> b { on: +Z; center: [22mm, -12mm]; diameter: 5mm; end: ThroughAll }
          }
          Pmi {
            PMI_BODY
          }
        }
        """;

    private static FirmamentStepExportResult Build(string pmi)
    {
        var result = FirmamentBuildAndExport.CompileSource(Plate.Replace("PMI_BODY", pmi));
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        return result.Value;
    }

    [Fact]
    public void HidingOneBundleCannotHideAnotherRecordsInk()
    {
        var product = Build("""
            Datum A { target: face(-Z) }
            HoleDiameter Size { target: h dimension: d }
            Perpendicularity Square { target: h tolerance: 0.01mm zone: Cylindrical datumRefs: [A] }
            Note Finish { text: "Deburr" }
            Note Inspect { text: "Check bore" }
            Bundle Machining { records: [Size, Finish]; view: Top }
            Bundle Inspection { records: [Square, Inspect]; view: Front }
            """);
        var display = PmiDisplayProjection.FromStep(product.StepText, bundles: Drawing.FirmamentDrawingCompiler.AuthoredPmiBundles(product));
        Assert.Equal(5, display.Count);
        Assert.Null(display.Single(a => a.Name == "A").Bundle);
        var bundled = display.Where(a => a.Bundle != null).ToArray();
        Assert.Equal(4, bundled.Select(a => a.Placement!.Key).Distinct().Count());
        Assert.All(bundled, a =>
        {
            Assert.NotNull(a.TextFill);
            Assert.Equal(a.Bundle == "Machining" ? "TOP" : "FRONT", a.BundleView);
        });
    }

    [Fact]
    public void RoundedStock_RimChamferRetainsBossPocketsAndCounterbores()
    {
        var source = Showcase().Replace(
            "Profile stockOutline = Rect2 { center: [0mm, 0mm]; size: [130mm, 90mm] }",
            "Profile stockOutline = RoundedRect2 { center: [0mm, 0mm]; size: [130mm, 90mm]; radius: 8mm }");
        Assert.Contains("RoundedRect2 { center: [0mm, 0mm]; size: [130mm, 90mm]", source);
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var body = Step242Importer.ImportBody(result.Value.StepText).Value!;
        var kinds = body.Geometry.Surfaces.GroupBy(s => s.Value.Kind).ToDictionary(g => g.Key, g => g.Count());
        // One cone per rounded corner of the 1mm rim chamfer; the retained bore, boss, pocket corners
        // and counterbores are cylinders; nothing degrades to a spline.
        Assert.Equal(4, kinds.GetValueOrDefault(Core.Geometry.SurfaceGeometryKind.Cone));
        Assert.False(kinds.ContainsKey(Core.Geometry.SurfaceGeometryKind.BSplineSurfaceWithKnots));
        Assert.True(BrepExportPreflight.Validate(body).IsValid);
        var pmi = Step242SemanticPmiInspector.Inspect(result.Value.StepText);
        Assert.All(pmi.Items.Where(i => i.Kind != "Annotation"), i => Assert.NotEmpty(i.GeometricFaceEntityIds));
    }

    [Fact]
    public void RimChamfer_RejectsAPocketInsideTheCorridor()
    {
        var source = Showcase()
            .Replace("Profile stockOutline = Rect2 { center: [0mm, 0mm]; size: [130mm, 90mm] }",
                "Profile stockOutline = RoundedRect2 { center: [0mm, 0mm]; size: [130mm, 90mm]; radius: 8mm }")
            .Replace("EdgeFinish<Chamfer> perimeterBreak { target: stockOutline.Outer; on: Top; distance: 1mm }",
                "EdgeFinish<Chamfer> perimeterBreak { target: stockOutline.Outer; on: Top; distance: 9mm }");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("ProfileRimFinishCavityInterference", StringComparison.Ordinal));
    }

    [Fact]
    public void TypedToleranceDimension_BindsOnAComposedBody()
    {
        var step = Build("HoleDiameter S { target: h dimension: d }").StepText;
        var size = Assert.Single(Step242SemanticPmiInspector.Inspect(step).Items, i => i.Kind == "Diameter");
        Assert.Equal(8, size.Value); Assert.Equal(.1, size.TolerancePlus); Assert.Equal(.05, size.ToleranceMinus);
    }

    [Fact]
    public void ComposeOperationCap_IsANamedPmiTarget()
    {
        var step = Build("Datum A { target: face(-Z) } Parallelism Top { target: face(hub.Top) tolerance: 0.02mm datumRefs: [A] }").StepText;
        var control = Assert.Single(Step242SemanticPmiInspector.Inspect(step).Items, i => i.Kind == "Parallelism");
        Assert.Single(control.GeometricFaceEntityIds);
        // The ambiguous axis spelling is not silently resolved to some +Z face of a stepped body.
        var body = Core.Step242.Step242Importer.ImportBody(step).Value;
        var face = body.Bindings.FaceBindings.Single(b => b.SourceStepEntityId == control.GeometricFaceEntityIds[0]);
        Assert.Equal(14, body.GetFaceSurface(face.FaceId).Plane!.Value.Origin.Z, 9);
    }

    [Fact]
    public void AxisDatum_OnASplitFace_AttachesToEveryCoplanarPatch()
    {
        var step = Build("Datum A { target: face(-Z) } Datum B { target: face(-X) } Datum C { target: face(-Y) }").StepText;
        var datums = Step242SemanticPmiInspector.Inspect(step).Items.Where(i => i.Kind == "Datum").ToArray();
        Assert.Equal(3, datums.Length);
        Assert.All(datums, d => Assert.NotEmpty(d.GeometricFaceEntityIds));
    }

    [Fact]
    public void HoleList_IsOneRequirementWithItsQuantity_OnShaftWallsOnly()
    {
        var step = Build("Datum A { target: face(-Z) } Datum B { target: face(-X) } Datum C { target: face(-Y) }\n"
            + "HoleDiameter S { target: [a, b] value: 5mm tolerance: PlusMinus(0.1mm) }\n"
            + "Position L { target: [a, b] tolerance: 0.2mm zone: Cylindrical datumRefs: [A, B, C] modifiers: [MaximumMaterial] }").StepText;
        var items = Step242SemanticPmiInspector.Inspect(step).Items;
        var size = Assert.Single(items, i => i.AuthoredName == "S");
        var position = Assert.Single(items, i => i.Kind == "Position");
        Assert.Equal(2, size.Quantity); Assert.Equal(2, position.Quantity);
        Assert.Equal(size.GeometricFaceEntityIds.Order(), position.GeometricFaceEntityIds.Order());
        var display = PmiDisplayProjection.FromStep(step);
        Assert.StartsWith("2X Ø5 ±0.1", Assert.Single(display, a => a.StepFaceEntities.SequenceEqual(size.GeometricFaceEntityIds) && a.Kind == "Diameter").Text);
    }

    [Theory]
    [InlineData("HoleDiameter S { target: [a] value: 5mm tolerance: PlusMinus(0.1mm) }")]
    [InlineData("HoleDiameter S { target: [a, missing] value: 5mm tolerance: PlusMinus(0.1mm) }")]
    [InlineData("Datum A { target: [a, b] }")]
    public void InvalidHoleLists_Reject(string pmi)
    {
        var result = FirmamentBuildAndExport.CompileSource(Plate.Replace("PMI_BODY", pmi));
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void PartNotes_ExportAndReadBack()
    {
        var step = Build("Note Material { text: \"MATERIAL: 6061-T6\" }").StepText;
        var note = Assert.Single(Step242SemanticPmiInspector.Inspect(step).Items, i => i.Kind == "Annotation");
        Assert.Equal("Material", note.Name); Assert.Equal("MATERIAL: 6061-T6", note.Text);
        var result = FirmamentBuildAndExport.CompileSource(Plate.Replace("PMI_BODY", "Note Empty { text: \"\" }"));
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void Showcase_SpecifiesThePartCompletely_AndEveryRecordIsDrawn()
    {
        var result = FirmamentBuildAndExport.CompileSource(Showcase());
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var inspection = Step242SemanticPmiInspector.Inspect(result.Value.StepText);
        Assert.Equal(3, inspection.DatumCount); Assert.Equal(20, inspection.DimensionCount);
        Assert.Equal(5, inspection.GeometricToleranceCount); Assert.Equal(9, inspection.AnnotationCount);
        Assert.All(inspection.Items.Where(i => i.Kind != "Annotation"), i => Assert.NotEmpty(i.GeometricFaceEntityIds));
        var display = PmiDisplayProjection.FromStep(result.Value.StepText);
        Assert.Equal(inspection.Items.Count, display.Count);
        Assert.All(display, a => Assert.NotEmpty(a.Lines));
        Assert.Contains(display, a => a.Text.StartsWith("4X Ø6.6 ±0.1", StringComparison.Ordinal));
        Assert.Contains(display, a => a.Text == "Position Ø0.25 (M) | A | B | C");
        Assert.Contains(display, a => a.Text == "2X 16 ±0.1 × 40 ±0.1");
        Assert.Contains(display, a => a.Text == "1 ±0.15 × 45°");
    }

    [Fact]
    public void ProjectedDimensions_ComeFromTheBuiltGeometry()
    {
        var step = Build("""
            Datum A { target: face(-Z) }
            Dimension T { target: stock.Height }
            Dimension L { target: stock.Length }
            Dimension W { target: stock.Width }
            Dimension D { target: hub.Diameter }
            Dimension H { target: hub.Height }
            Location FromB { origin: face(-X) to: hub }
            Location HoleFromC { origin: face(-Y) to: a basic: true }
            """).StepText;
        var items = Step242SemanticPmiInspector.Inspect(step).Items.Where(i => i.Kind == "Dimension").ToDictionary(i => i.Name);
        Assert.Equal(8, items["T"].Value); Assert.Equal("thickness", items["T"].DimensionKind);
        Assert.Equal(60, items["L"].Value); Assert.Equal(40, items["W"].Value);
        Assert.Equal(20, items["D"].Value); Assert.Equal(6, items["H"].Value);
        Assert.Equal(30, items["FromB"].Value); Assert.Equal("location -X", items["FromB"].DimensionKind);
        Assert.Equal(8, items["HoleFromC"].Value); Assert.Equal("location -Y basic", items["HoleFromC"].DimensionKind);
        Assert.All(items.Values, i => Assert.NotEmpty(i.GeometricFaceEntityIds));
    }

    [Fact]
    public void Sizes_AreAlsoWrittenInStandardAp242Form_AndReadOnce()
    {
        var step = Build("HoleDiameter S { target: h dimension: d } Dimension D { target: hub.Diameter } Dimension T { target: stock.Height }").StepText;
        Assert.Contains("DIMENSIONAL_SIZE(", step); Assert.Contains("PLUS_MINUS_TOLERANCE(", step); Assert.Contains("DIMENSIONAL_LOCATION(", step);
        Assert.Equal(3, Step242SemanticPmiInspector.Inspect(step).DimensionCount);
        // A reader that only knows the standard entities finds the same sizes and limits.
        var standardOnly = step.Replace("PROPERTY_DEFINITION('diameter:", "PROPERTY_DEFINITION('x:").Replace("PROPERTY_DEFINITION('dimension:", "PROPERTY_DEFINITION('x:")
            .Replace("'firmament-native:", "'x:");
        var dims = Step242SemanticPmiInspector.Inspect(standardOnly).Items.Where(i => i.Kind == "Dimension").ToArray();
        var hole = Assert.Single(dims, i => i.Value == 8 && i.DimensionKind == "diameter");
        Assert.Equal(.1, hole.TolerancePlus); Assert.Equal(.05, hole.ToleranceMinus);
        Assert.Single(dims, i => i.Value == 20 && i.DimensionKind == "diameter");
        Assert.Single(dims, i => i.Value == 8 && i.DimensionKind == "linear distance");
    }

    [Theory]
    [InlineData("11", "6.5")]
    [InlineData("11", "6.75")] // Keep at least 7 mm of floor after both ±0.1 mm deviations.
    [InlineData("12", "6.5")]
    public void SharedCounterboreRow_PreservesIndependentMeasurements(string diameter, string depth)
    {
        var source = Showcase().Replace("headSeatDiameter: Length = 11mm", $"headSeatDiameter: Length = {diameter}mm")
            .Replace("headSeatDepth: Length = 6.5mm", $"headSeatDepth: Length = {depth}mm");
        var build = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(build.IsSuccess, string.Join("\n", build.Diagnostics.Select(d => d.Message)));
        var step = build.Value.StepText;
        var items = Step242SemanticPmiInspector.Inspect(step).Items;
        var bundles = Drawing.FirmamentDrawingCompiler.AuthoredPmiBundles(build.Value);
        foreach (var bundleMap in new[] { bundles, null })
        {
            var display = PmiDisplayProjection.FromStep(step, bundles: bundleMap);
            var seat = Assert.Single(display, a => a.Name == "MountSize.CounterboreDiameter");
            var floor = Assert.Single(display, a => a.Name == "MountSize.CounterboreDepth");
            Assert.Equal($"4X Ø{diameter} ±0.1", seat.Text);
            Assert.Equal($"4X ↧{depth} ±0.1", floor.Text);
            Assert.Equal(Assert.Single(items, i => i.Name == floor.Name).Value, floor.Value);
            Assert.Equal(seat.Placement!.Key, floor.Placement!.Key);
            Assert.Equal(bundleMap is null ? null : "Mounting", floor.Bundle);
            Assert.Empty(floor.DraftingLines!);
        }
    }

    [Fact]
    public void HoleCallout_ProjectsItsCounterbore()
    {
        var source = Plate.Replace("Hole<Shaft> a { on: +Z; center: [-22mm, -12mm]; diameter: 5mm; end: ThroughAll }",
            "Hole<Counterbore> a { on: +Z; center: [-22mm, -12mm]; diameter: 5mm; counterboreDiameter: 9mm; counterboreDepth: 3mm; end: ThroughAll }")
            .Replace("PMI_BODY", "HoleCallout C { target: a value: 5mm tolerance: PlusMinus(0.1mm) }");
        var result = FirmamentBuildAndExport.CompileSource(source);
        Assert.True(result.IsSuccess, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        var items = Step242SemanticPmiInspector.Inspect(result.Value.StepText).Items;
        Assert.Single(items, i => i.Kind == "Diameter" && i.Value == 5);
        Assert.Single(items, i => i.Name == "C.CounterboreDiameter" && i.Value == 9);
        Assert.Single(items, i => i.Name == "C.CounterboreDepth" && i.Value == 3);
        Assert.Contains(PmiDisplayProjection.FromStep(result.Value.StepText), a => a.Text.Contains("Ø5 ±0.1", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Dimension D { target: stock.Volume }")]
    [InlineData("Dimension D { target: [hub.Diameter, stock.Height] }")]
    [InlineData("Location L { origin: face(+Z) to: hub }")]
    [InlineData("Location L { origin: face(-X) to: nothing }")]
    [InlineData("Location L { origin: face(-X) to: hub basic: true tolerance: PlusMinus(0.1mm) }")]
    public void InvalidProjections_Reject(string pmi)
    {
        var result = FirmamentBuildAndExport.CompileSource(Plate.Replace("PMI_BODY", pmi));
        Assert.False(result.IsSuccess);
    }

    [Fact]
    public void HoleWall_OnAComposeHole_TargetsItsShaft()
    {
        var step = Build("Datum A { target: face(-Z) } Position P { target: face(h.Wall) tolerance: 0.1mm datumRefs: [A] }").StepText;
        Assert.NotEmpty(Assert.Single(Step242SemanticPmiInspector.Inspect(step).Items, i => i.Kind == "Position").GeometricFaceEntityIds);
    }

    [Fact]
    public void PmiRecordErrors_AreLocatedAndExplained()
    {
        var source = Plate.Replace("PMI_BODY", "HoleDiameter S { target: h dimension: nothere }");
        var report = FirmamentV2.FirmamentV2ValidationReportBuilder.Build(FirmamentV2.FirmamentV2Parser.Parse(source), "plate.firmament", sourceText: source);
        var error = Assert.Single(report.Diagnostics, d => d.Code.StartsWith("firmament-v2-pmi-dimension-type-mismatch:", StringComparison.Ordinal));
        Assert.Contains("toleranced Length Static", error.Message);
        Assert.NotNull(error.Line); Assert.NotEqual(1, error.Line);
    }
}
