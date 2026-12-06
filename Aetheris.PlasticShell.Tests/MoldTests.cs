using Aetheris.PlasticShell;
using Aetheris.Kernel.Firmament.Materializer;
using Xunit;

namespace Aetheris.PlasticShell.Tests;

public sealed class MoldTests
{
    [Fact]
    public void RibbedCoverKeepsCeilingOwnershipWhenTheRibSplitsIt()
    {
        foreach (var (width, expectedPieces) in new[] { ("48mm", 3), ("35mm", 2) })
        {
            var result = CompileVariant("ribbed-cover", ("size: [1.2mm, 48mm]", $"size: [1.2mm, {width}]"));
            Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
            var provenance = result.Report!.Provenance!;
            var ceiling = Assert.Single(provenance.FaceGroups, group => group.Operation == "stock" && group.Role == ComposeFaceRole.Ceiling);
            Assert.Equal(expectedPieces, ceiling.FaceIds.Count);
            Assert.Contains("stiffener", ceiling.TrimmedBy);
            Assert.Contains("screw", ceiling.TrimmedBy);
            Assert.Single(provenance.FaceGroups, group => group.Operation == "stiffener" && group.Role == ComposeFaceRole.Tip);
            Assert.Single(provenance.FaceGroups, group => group.Operation == "screw" && group.Role == ComposeFaceRole.Bore);
            Assert.Empty(provenance.SampledDisagreements);
        }
    }

    [Fact]
    public void TallerPostKeepsItsBoreAndSeatRoles()
    {
        var result = CompileVariant("drafted-cover-standoff", ("height: 7mm", "height: 8mm"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var provenance = result.Report!.Provenance!;
        var seat = Assert.Single(provenance.FaceGroups, group => group.Operation == "Mount" && group.Role == ComposeFaceRole.Tip);
        Assert.Single(seat.FaceIds);
        var bore = Assert.Single(provenance.FaceGroups, group => group.Operation == "Mount" && group.Role == ComposeFaceRole.Bore);
        Assert.NotEmpty(bore.FaceIds);
        Assert.All(bore.FaceIds, id => Assert.DoesNotContain(id, seat.FaceIds));
        Assert.Empty(provenance.SampledDisagreements);
    }

    private static string Fixture(string kind, string name) => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", kind, "Mold", name + ".firmament"));

    // The only findings are warnings with these codes.
    private static void OnlyWarnings(MoldCompileResult result, params string[] codes) =>
        Assert.All(result.Diagnostics, d =>
        {
            Assert.Equal(PlasticDiagnosticSeverity.Warning, d.Severity);
            Assert.Contains(d.Code, codes);
        });

    [Fact]
    public void DraftedCupReleasesAlongItsAxisWithNoFindings()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "drafted-cup"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        // The floor meets the inner wall in a sharp edge: the one finding, a warning.
        var sharp = Assert.Single(result.Diagnostics);
        Assert.Equal(MoldDiagnosticCodes.SharpInsideCorner, sharp.Code);
        Assert.Equal(PlasticDiagnosticSeverity.Warning, sharp.Severity);
        Assert.Single(result.Report!.InsideCorners!);
        var report = result.Report!;
        // The walls are cones about the pull: their draft is exact, the cone's semi-angle.
        var cones = report.Faces.Where(f => f.Surface == "Cone").ToArray();
        Assert.Equal(2, cones.Length);
        Assert.All(cones, f => Assert.Equal(double.Atan(1.397 / 40) * 180 / double.Pi, f.MinimumDraftDegrees, 9));
        Assert.All(cones, f => Assert.Equal(MoldEvidenceStrength.ExactAnalytic, f.Strength));
        Assert.Contains(cones, f => f.Side == MoldFaceSide.Positive);
        Assert.Contains(cones, f => f.Side == MoldFaceSide.Negative);
        Assert.True(report.PartingLine.OnDeclaredPlane);
        Assert.Equal(40d, report.PartingLine.MinimumHeight, 6);
        // Projected along the pull the cup is its rim disk.
        Assert.InRange(report.Summary.ProjectedArea, double.Pi * 31.397 * 31.397 * (1 - 1e-3), double.Pi * 31.397 * 31.397 * (1 + 1e-3));
    }

    [Fact]
    public void DraftedExtrudeReleasesWithExactWallsAndNoFindings()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "drafted-cover"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        // Solid, 12 mm through: thick at the prototype stage is a warning.
        OnlyWarnings(result, MoldDiagnosticCodes.WallTooThick);
        Assert.Single(result.Diagnostics);
        Assert.Equal(12d, result.Report!.Measurements!.MaximumWall, 6);
        var report = result.Report!;
        // Nine walls (four planes, four corner cones, the bore's cone) and the top cap form the cavity half.
        var walls = report.Faces.Where(f => f.MinimumDraftDegrees < 90).ToArray();
        Assert.Equal(9, walls.Length);
        Assert.All(walls, f => Assert.Equal(1.5, f.MinimumDraftDegrees, 9));
        Assert.All(walls, f => Assert.Equal(MoldFaceSide.Positive, f.Side));
        Assert.All(walls, f => Assert.Equal(MoldEvidenceStrength.ExactAnalytic, f.Strength));
        Assert.Equal(0, report.Summary.DraftFailures);
        // Along the pull the cover is its bottom outline less the bore at its narrowest, at the parting face.
        var outline = 80d * 50d - (4d - double.Pi) * 36d - double.Pi * 16d;
        Assert.InRange(report.Summary.ProjectedArea, outline * (1 - 1e-3), outline * (1 + 1e-3));
    }

    [Fact]
    public void DraftedComposeBossAndPocketReleaseWithNoFindings()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "drafted-compose-block"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        // Solid, with a Boss and a Pocket: thick sections and the Pocket's and Boss's sharp inside edges.
        OnlyWarnings(result, MoldDiagnosticCodes.WallTooThick, MoldDiagnosticCodes.SharpInsideCorner);
        Assert.Equal(16, result.Report!.InsideCorners!.Count);
        var report = result.Report!;
        // The Base's walls (split where the Pocket's floor starts), the Boss's and the Pocket's: all +pull at 2°.
        var walls = report.Faces.Where(f => f.MinimumDraftDegrees < 90).ToArray();
        Assert.Equal(32, walls.Length);
        Assert.All(walls, f => Assert.Equal(2d, f.MinimumDraftDegrees, 9));
        Assert.All(walls, f => Assert.Equal(MoldFaceSide.Positive, f.Side));
        Assert.All(walls, f => Assert.Equal(MoldEvidenceStrength.ExactAnalytic, f.Strength));
        Assert.Equal(0, report.Summary.DraftFailures);
        Assert.Equal(0, report.Summary.UndercutFaces);
    }

    [Fact]
    public void DraftedHollowCoverReleasesInsideAndOut()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "drafted-hollow-cover"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        OnlyWarnings(result, MoldDiagnosticCodes.SharpInsideCorner);
        var report = result.Report!;
        // The ceiling meets each of the eight inner walls in a sharp edge (angles from the mesh normals on the corner cones).
        Assert.Equal(8, report.InsideCorners!.Count);
        Assert.All(report.InsideCorners!, c => Assert.InRange(c.AngleDegrees, 91.49, 91.51));
        // Each inner wall is parallel to its outer wall, 2 mm away: the wall is exact there.
        var exact = report.Faces.Where(f => f.WallStrength == MoldEvidenceStrength.ExactAnalytic).ToArray();
        Assert.True(exact.Length >= 16, $"{exact.Length} exact walls");
        Assert.All(exact, f => Assert.Equal(2d, f.MinimumWall!.Value, 9));
        Assert.Equal(2d, report.Measurements!.NominalWall, 6);
        Assert.Equal(0d, report.Measurements.MinimumInsideRadius);
        var walls = report.Faces.Where(f => f.MinimumDraftDegrees < 90).ToArray();
        // Outer walls face the cavity half; the inner walls face down into the core.
        Assert.Equal(24, walls.Length);
        Assert.All(walls, f => Assert.Equal(1.5, f.MinimumDraftDegrees, 9));
        Assert.Equal(16, walls.Count(f => f.Side == MoldFaceSide.Positive));
        Assert.Equal(8, walls.Count(f => f.Side == MoldFaceSide.Negative));
        Assert.Equal(0, report.Summary.DraftFailures);
        Assert.Equal(0, report.Summary.UndercutFaces);
    }

    [Fact]
    public void InteriorRibAndStandoffReleaseIntoTheCoreAndKeepTheirSections()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "ribbed-cover"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        // A rib at 0.6 of the wall and three walls tall, a standoff wall of 1.15 mm, both at the rib draft: only the
        // sharp inside edges remain.
        OnlyWarnings(result, MoldDiagnosticCodes.SharpInsideCorner);
        var report = result.Report!;
        var t5 = double.Tan(0.5 * double.Pi / 180);
        var rib = Assert.Single(report.Interior!, i => i.Kind == "Rib");
        Assert.Equal(1.2, rib.RootThickness, 9);
        Assert.Equal(1.2 - 2 * 6 * t5, rib.TipThickness, 9);
        Assert.Equal(0.6, rib.ThicknessRatio, 9);
        Assert.Equal(3, rib.HeightRatio, 9);
        Assert.Null(rib.Problem);
        var post = Assert.Single(report.Interior!, i => i.Kind == "Standoff");
        Assert.Equal(1.15, post.RootThickness, 9);
        Assert.Equal(1.15 - 2 * 12 * t5, post.TipThickness, 9);
        Assert.Null(post.Problem);
        // Their faces: the rib's two sides and tip, the standoff's outer and core cones and its tip, all on the -pull
        // half at exactly the 0.5 deg they were drafted, which the rib draft accepts. Nothing is undercut.
        var interior = rib.FaceIds.Concat(post.FaceIds).ToHashSet();
        Assert.Equal(3, rib.FaceIds.Count);
        var faces = report.Faces.Where(f => interior.Contains(f.FaceId)).ToArray();
        var walls = faces.Where(f => f.MinimumDraftDegrees < 90).ToArray();
        Assert.All(walls, f => Assert.Equal(0.5, f.MinimumDraftDegrees, 6));
        Assert.All(faces, f => Assert.Equal(MoldFaceSide.Negative, f.Side));
        Assert.All(faces, f => Assert.True(f.DraftSatisfied));
        Assert.Contains(walls, f => f.Surface == "Plane");
        Assert.Contains(walls, f => f.Surface == "Cone");
        Assert.Equal(0, report.Summary.UndercutFaces);
        // The nominal wall is the shell's, measured without the interior faces.
        Assert.Equal(2d, report.Measurements!.NominalWall, 6);
        Assert.Equal(0.6, report.Measurements.RibRatio!.Value, 9);
        Assert.Equal(0.575, report.Measurements.BossWallRatio!.Value, 9);
        Assert.Equal("0.6", MoldFirmament.MeasurementValues(report.Measurements)["rib.ratio"][..3]);
    }

    [Fact]
    public void RibsAndStandoffsThatSinkAreRefusedAtTooling()
    {
        var result = MoldFirmament.CompileFile(Fixture("Invalid", "ribbed-cover-sinks"));
        Assert.False(result.IsSuccess);
        string Error(string code) => Assert.Single(result.Diagnostics, d => d.Code == code && d.Severity == PlasticDiagnosticSeverity.Error).Message;
        Assert.Contains("1.6 mm at its root, 0.8 of the 2 mm wall", Error(MoldDiagnosticCodes.RibTooThick), StringComparison.Ordinal);
        Assert.Contains("10 mm tall, 5 walls", Error(MoldDiagnosticCodes.RibTooTall), StringComparison.Ordinal);
        Assert.Contains("is solid, 7 mm across", Error(MoldDiagnosticCodes.BossWallTooThick), StringComparison.Ordinal);
        // The interior faces are held to their own rules, not the wall's.
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is MoldDiagnosticCodes.WallTooThick or MoldDiagnosticCodes.WallTooThin);
    }

    [Fact]
    public void SemiCrystallineResinsKeepRibsAndBossWallsToHalfTheWall()
    {
        var result = CompileVariant("ribbed-cover", ("material: ABS", "material: PP"));
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.RibTooThick && d.Message.Contains("PP keeps a rib to 0.5 of the wall (1 mm)", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.BossWallTooThick && d.Message.Contains("wall is 1.15 mm at its root", StringComparison.Ordinal) && d.Message.Contains("(1 mm)", StringComparison.Ordinal));
    }

    [Fact]
    public void APolicyStaticSetsTheRibRules()
    {
        var path = Fixture("Invalid", "ribbed-cover-sinks");
        var source = """
            Record RibRule {
              MinimumDraft: Angle
              RibThicknessRatio: Float
              RibHeightRatio: Float
            }
            Static HouseRibs: RibRule = RibRule {
              MinimumDraft: 1deg
              RibThicknessRatio: 0.8
              RibHeightRatio: 5
            }

            """ + File.ReadAllText(path).Replace("material: ABS", "material: ABS\n  policy: HouseRibs", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, path);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is MoldDiagnosticCodes.RibTooThick or MoldDiagnosticCodes.RibTooTall or MoldDiagnosticCodes.PolicyInvalid);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.BossWallTooThick);
    }

    [Fact]
    public void AutoRibJudgesTheNetworksAndEmitsRibsThatBuild()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "autorib-cover"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        // The vertical standoffs are short of the rib draft; the ribs are proposed, not in the part.
        OnlyWarnings(result, MoldDiagnosticCodes.AutoRibProposed, MoldDiagnosticCodes.DraftInsufficient, MoldDiagnosticCodes.SharpInsideCorner);
        var autoRib = Assert.Single(result.Report!.AutoRibs!);
        // Every candidate builds; the shortest tree has the highest utility, and each candidate's terms are kept.
        Assert.Equal(["perimeter-ring", "gate-fan", "shortest-tree"], autoRib.Candidates.Select(c => c.Id));
        Assert.All(autoRib.Candidates, c => Assert.True(c.Eligible, string.Join("; ", c.Rejections)));
        Assert.Equal("shortest-tree", autoRib.Selected);
        Assert.Equal(autoRib.Candidates.Max(c => c.Utility), autoRib.Candidates.Single(c => c.Id == "shortest-tree").Utility);
        Assert.All(autoRib.Candidates, c => Assert.NotNull(c.Flow));
        Assert.Equal(98d, autoRib.Candidates.Single(c => c.Id == "shortest-tree").Length, 9);
        Assert.Equal(["braces_a_d", "braces_a_b", "braces_b_c"], autoRib.Selection.Select(r => r.Name));
        Assert.All(autoRib.Selection, r => Assert.Equal("Proposed", r.Status));
        // As wide as 0.6 of the 2 mm wall, three walls tall, as vertical as the standoffs, ending halfway into their walls.
        Assert.All(autoRib.Selection, r => { Assert.Equal(1.2, r.Width, 9); Assert.Equal(6, r.Height, 9); Assert.Equal(0, r.DraftDegrees); });
        var ab = autoRib.Selection.Single(r => r.Name == "braces_a_b");
        Assert.Equal(-25 + (2.4 + 1.25) / 2, ab.Start[0], 9);
        Assert.Equal(25 - (2.4 + 1.25) / 2, ab.End[0], 9);
        // The part with them spliced in is the ribbed fixture, which declares them verbatim.
        var ribbed = File.ReadAllText(Fixture("Canonical", "autorib-cover-ribbed"));
        static string Body(string s) => s[s.IndexOf("Model StandoffCover", StringComparison.Ordinal)..].ReplaceLineEndings("\n");
        Assert.Equal(Body(ribbed), Body(autoRib.PartSource!));
        Assert.Contains(autoRib.Ribs!.Split('\n', StringSplitOptions.RemoveEmptyEntries), line => ribbed.Contains(line, StringComparison.Ordinal));
    }

    [Fact]
    public void DeclaredAutoRibsAreReportedAsDeclaredAndHeldToTheRibRules()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "autorib-cover-ribbed"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        OnlyWarnings(result, MoldDiagnosticCodes.DraftInsufficient, MoldDiagnosticCodes.SharpInsideCorner);
        var autoRib = Assert.Single(result.Report!.AutoRibs!);
        Assert.Equal("shortest-tree", autoRib.Selected);
        Assert.All(autoRib.Selection, r => Assert.Equal("Declared", r.Status));
        Assert.Null(autoRib.PartSource);
        var ribs = result.Report.Interior!.Where(i => i.Kind == "Rib").ToArray();
        Assert.Equal(3, ribs.Length);
        Assert.All(ribs, r => { Assert.Equal(1.2, r.RootThickness, 9); Assert.Equal(0.6, r.ThicknessRatio, 9); Assert.Null(r.Problem); Assert.Equal(3, r.FaceIds.Count); });
    }

    [Fact]
    public void AutoRibReviewsTheActualAddOnlyEditForEjectorClearance()
    {
        var result = CompileVariant("drafted-electronics-enclosure", ("[-12mm, 0mm, 2.2mm]", "[0mm, -25mm, 2.2mm]"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        Assert.Null(result.Report!.Ejectors!.Single(e => e.Name == "E1").Problem);

        var proposal = Assert.Single(result.Report.AutoRibs!);
        var ring = proposal.Candidates.Single(c => c.Id == "perimeter-ring");
        Assert.False(ring.Eligible);
        Assert.Equal(5, ring.ActiveRibs.Count);
        Assert.Contains(ring.Rejections, reason => reason.StartsWith(MoldDiagnosticCodes.EjectorMisplaced, StringComparison.Ordinal) && reason.Contains("E1", StringComparison.Ordinal));
        Assert.NotNull(ring.Review);
        Assert.Equal("gate-fan", proposal.Selected);
        Assert.Null(proposal.PartSource);
    }

    [Fact]
    [Trait("Category", "Slow")]
    public void AutoRibReplacesOnlyAuthorizedRibsAndTheQualifiedSourceRebuilds()
    {
        var path = Fixture("Canonical", "rib-standoff-junction");
        var source = File.ReadAllText(path);
        var replacement = source.Replace("width: 2mm; height: 4mm", "width: 1.8mm; replaceRibs: [Support_A_C, Support_B_C]; height: 4mm", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(replacement, path);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var proposal = Assert.Single(result.Report!.AutoRibs!);
        var chosen = proposal.Candidates.Single(c => c.Id == proposal.Selected);
        Assert.Equal(new[] { "Support_A_C", "Support_B_C" }, chosen.RemovedRibs);
        Assert.Equal(2, chosen.AddedRibs.Count);
        Assert.NotNull(proposal.PartSource);
        Assert.Contains("Support_A_C_autorib1_footprint", proposal.PartSource, StringComparison.Ordinal);
        var adopted = MoldFirmament.Compile(proposal.PartSource, path);
        Assert.True(adopted.IsSuccess, string.Join("\n", adopted.Diagnostics.Select(d => d.Message)));
        var applied = Assert.Single(adopted.Report!.AutoRibs!);
        Assert.Null(applied.PartSource);
        Assert.All(applied.Selection, rib => Assert.Equal("Declared", rib.Status));
        Assert.All(adopted.Report.Interior!.Where(f => f.Kind == "Rib"), f => Assert.Equal(1.8, f.RootThickness, 9));

        var addOnly = MoldFirmament.Compile(replacement.Replace(" replaceRibs: [Support_A_C, Support_B_C];", "", StringComparison.Ordinal), path);
        Assert.All(Assert.Single(addOnly.Report!.AutoRibs!).Candidates, c => Assert.False(c.Eligible));
    }

    [Fact]
    public void DraftedMoldWitnessPreservesGateSizeProtectedFacesAndPreciseRibs()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "rib-standoff-junction"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(1d, Assert.Single(result.Report!.Gates!).Size);
        var exterior = Assert.Single(result.Report.ProtectedRegions!);
        Assert.Single(exterior.FacesBySelector["face(stock.Bottom)"]);
        Assert.NotEmpty(exterior.FacesBySelector["baseSides(stock)"]);
        Assert.All(Assert.Single(result.Report.AutoRibs!).Selection, rib => Assert.Equal("Declared", rib.Status));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.RibTooThick);
        Assert.Equal(23020.13322115, result.Report.Summary.Volume, 5);
        Assert.True(result.Report.Summary.VolumeEvaluation!.Exact);

        var gateOnExterior = CompileVariant("rib-standoff-junction",
            ("kind: Edge; size: 1mm; at: [0mm, 47mm, 18mm]", "kind: Direct; size: 1mm; at: [0mm, 0mm, 0mm]"));
        Assert.False(gateOnExterior.IsSuccess);
        Assert.Contains(gateOnExterior.Diagnostics, d => d.Code == MoldDiagnosticCodes.ToolContactOnProtectedRegion && d.Entity == "gate:RearGate");
        Assert.DoesNotContain(gateOnExterior.Diagnostics, d => d.Code == MoldDiagnosticCodes.GateMisplaced);
    }

    [Fact]
    public void AutoRibRejectionsAreKeptAndAKeptOutNetworkLoses()
    {
        // Drafted standoffs: a rib meets each along a conic, which the drafted section stack refuses; every candidate
        // says so.
        var drafted = CompileVariant("autorib-cover", ("Standoff a { profile: postA; height: 12mm; draft: 0deg }", "Standoff a { profile: postA; height: 12mm; draft: 0.5deg }"),
            ("Standoff b { profile: postB; height: 12mm; draft: 0deg }", "Standoff b { profile: postB; height: 12mm; draft: 0.5deg }"),
            ("Standoff c { profile: postC; height: 12mm; draft: 0deg }", "Standoff c { profile: postC; height: 12mm; draft: 0.5deg }"),
            ("Standoff d { profile: postD; height: 12mm; draft: 0deg }", "Standoff d { profile: postD; height: 12mm; draft: 0.5deg }"));
        var none = Assert.Single(drafted.Report!.AutoRibs!);
        Assert.Null(none.Selected);
        Assert.All(none.Candidates, c => Assert.Contains(c.Rejections, r => r.Contains("does not build with these ribs", StringComparison.Ordinal)));
        Assert.Equal(3, none.Rejections.Count);
        Assert.Contains(drafted.Diagnostics, d => d.Code == MoldDiagnosticCodes.AutoRibNoEligibleNetwork && d.Severity == PlasticDiagnosticSeverity.Warning);

        var kept = CompileVariant("autorib-cover", ("gate: main }", "gate: main; keepOut: [shortest-tree] }"));
        var ring = Assert.Single(kept.Report!.AutoRibs!);
        Assert.Equal("perimeter-ring", ring.Selected);
        Assert.Contains(ring.Rejections, r => r.StartsWith("shortest-tree: kept out", StringComparison.Ordinal));
        Assert.Equal(4, ring.Selection.Count);

        // At the Tooling stage, ribs the part does not declare fail the review.
        var tooling = CompileVariant("autorib-cover", ("stage: Prototype", "stage: Tooling"));
        Assert.Contains(tooling.Diagnostics, d => d.Code == MoldDiagnosticCodes.AutoRibProposed && d.Severity == PlasticDiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("supports: [a, b, c, d]", "supports: [a, e]", "e is not a Standoff of part StandoffCover")]
    [InlineData("supports: [a, b, c, d]", "supports: [a]", "needs supports: two or more")]
    [InlineData("gate: main }", "gate: side }", "gate side is not declared")]
    [InlineData("gate: main }", "gate: main; keepOut: [spiral] }", "keepOut spiral is not a candidate network")]
    [InlineData("gate: main }", "gate: main; spacing: 3mm }", "unknown field 'spacing'")]
    public void AutoRibDeclarationsAreChecked(string from, string to, string message)
    {
        var result = CompileVariant("autorib-cover", (from, to));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.AutoRibInvalid && d.Message.Contains(message, StringComparison.Ordinal));
    }

    [Fact]
    public void DraftedHousingWithBossAndPocketReleases()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "drafted-housing"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        OnlyWarnings(result, MoldDiagnosticCodes.SharpInsideCorner);
        Assert.InRange(result.Report!.Measurements!.MinimumWall, 1.99, 2.01);
        var report = result.Report!;
        Assert.All(report.Faces.Where(f => f.MinimumDraftDegrees < 90), f => Assert.Equal(1.5, f.MinimumDraftDegrees, 9));
        Assert.Equal(0, report.Summary.DraftFailures);
        Assert.Equal(0, report.Summary.UndercutFaces);
    }

    [Fact]
    public void VerticalWallsAreShortOfDraftButPullClean()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "tray-concept"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var report = result.Report!;
        Assert.Equal(0, report.Summary.UndercutFaces);
        // One per vertical wall face; walls run whole through the tray's section levels.
        Assert.Equal(16, report.Summary.DraftFailures);
        Assert.All(result.Diagnostics, d => Assert.Equal(PlasticDiagnosticSeverity.Warning, d.Severity));
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.DraftInsufficient);
        // The parting line is the outer edge of the rim, on the declared plane.
        Assert.Equal(8, report.PartingLine.EdgeIds.Count);
        Assert.True(report.PartingLine.OnDeclaredPlane);
        var outline = 120d * 80d - (4d - double.Pi) * 144d;
        Assert.InRange(report.Summary.ProjectedArea, outline * (1 - 1e-3), outline * (1 + 1e-3));
    }

    [Fact]
    public void ToolingStageTurnsFindingsIntoErrors()
    {
        var source = File.ReadAllText(Fixture("Canonical", "tray-concept")).Replace("stage: Concept", "stage: Tooling", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, Fixture("Canonical", "tray-concept"));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.DraftInsufficient && d.Severity == PlasticDiagnosticSeverity.Error);
    }

    [Fact]
    public void PolicyAndTextureRaiseTheRequiredDraftOnTheTexturedHalf()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "cup-textured-policy"));
        Assert.True(result.IsSuccess);
        var report = result.Report!;
        Assert.Equal(1.5, report.Intent.Policy.MinimumDraftDegrees, 12);
        var failing = Assert.Single(report.Faces, f => !f.DraftSatisfied);
        Assert.Equal(MoldFaceSide.Negative, failing.Side);
        Assert.Equal(2.5, failing.RequiredDraftDegrees, 9);
        Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.DraftInsufficient);
    }

    [Theory]
    [InlineData("bottle-shoulder-undercut", MoldDiagnosticCodes.Undercut)]
    [InlineData("pulley-groove-undercut", MoldDiagnosticCodes.Undercut)]
    [InlineData("unknown-material", MoldDiagnosticCodes.MaterialUnknown)]
    [InlineData("side-hole-undercut", MoldDiagnosticCodes.Undercut)]
    [InlineData("action-releases-nothing", MoldDiagnosticCodes.ActionReleasesNothing)]
    [InlineData("requirement-sharp-corners", MoldDiagnosticCodes.RequirementFailed)]
    [InlineData("edge-gate-off-parting-line", MoldDiagnosticCodes.GateMisplaced)]
    [InlineData("ejector-on-cavity-half", MoldDiagnosticCodes.EjectorMisplaced)]
    public void RefusalsNameTheirCause(string fixture, string code)
    {
        var result = MoldFirmament.CompileFile(Fixture("Invalid", fixture));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == code && d.Severity == PlasticDiagnosticSeverity.Error);
    }

    [Fact]
    public void PulleyGrooveIsHiddenFromBothHalves()
    {
        var report = MoldFirmament.CompileFile(Fixture("Invalid", "pulley-groove-undercut")).Report!;
        // The groove: its upper and lower faces and its floor. The flanges, bore and ends release.
        var undercuts = report.Faces.Where(f => f.UndercutFraction > 0).ToArray();
        Assert.Equal(3, undercuts.Length);
        Assert.All(undercuts, f => Assert.Equal(1d, f.UndercutFraction));
        Assert.Equal(["Cylinder", "Plane", "Plane"], undercuts.Select(f => f.Surface).Order());
        Assert.All(undercuts, f => Assert.InRange(double.Hypot(f.Representative.X, f.Representative.Y), 13.9, 20.1));
    }

    [Fact]
    public void AGrooveAroundTheAxisReleasesAlongNoSideDirection()
    {
        var result = MoldFirmament.CompileFile(Fixture("Invalid", "pulley-groove-undercut"));
        var group = Assert.Single(result.Report!.Undercuts!);
        Assert.Equal(3, group.FaceIds.Count);
        Assert.Empty(group.ReleasingDirections);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.Undercut && d.Message.Contains("lifter", StringComparison.Ordinal));
    }

    [Fact]
    public void ASideHoleIsAnUndercutThatNamesTheDirectionThatReleasesIt()
    {
        var result = MoldFirmament.CompileFile(Fixture("Invalid", "side-hole-undercut"));
        var group = Assert.Single(result.Report!.Undercuts!);
        // The hole's wall and its drill point.
        Assert.Equal(["Cone", "Cylinder"], result.Report.Faces.Where(f => group.FaceIds.Contains(f.FaceId)).Select(f => f.Surface).Order());
        Assert.Equal(["-Y"], group.ReleasingDirections);
        Assert.Null(group.Action);
        var undercut = Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.Undercut);
        Assert.Contains("declare an Action", undercut.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ADeclaredActionFormsTheUndercutItReleases()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "side-action-latch"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var report = result.Report!;
        Assert.Equal("pinCore", Assert.Single(report.Undercuts!).Action);
        Assert.Equal(0, report.Summary.UndercutFaces);
        Assert.Equal(0, report.Summary.StraddlingFaces);
        Assert.Equal(2, report.Summary.ActionFaces);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is MoldDiagnosticCodes.Undercut or MoldDiagnosticCodes.StraddlingFace);
        // The pin's wall is a cylinder along its pull: exactly 0° of draft against it, which the review reports.
        var action = Assert.Single(report.Actions!);
        Assert.Equal(0d, action.MinimumDraftDegrees, 9);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.DraftInsufficient && d.Message.StartsWith("Action pinCore", StringComparison.Ordinal));
        // The action's faces are no part of either half's projected area or parting line.
        Assert.Equal(40d * 30d, report.Summary.ProjectedArea, 6);
        Assert.Single(report.PartingLine.Loops!);
    }

    [Fact]
    public void AFaceSplitByThePartingPlaneThroughItsSilhouetteIsNotAFinding()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "rod-split"));
        var cylinder = Assert.Single(result.Report!.Faces, f => f.Side == MoldFaceSide.Straddling);
        Assert.Equal(0d, cylinder.SilhouetteHeight!.Value, 12);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code is MoldDiagnosticCodes.StraddlingFace or MoldDiagnosticCodes.PartingLineOffPlane);
        Assert.True(result.Report.PartingLine.OnDeclaredPlane);
        // Projected along the pull the rod is its 40 × 16 shadow.
        Assert.InRange(result.Report.Summary.ProjectedArea, 640 * (1 - 1e-3), 640 * (1 + 1e-3));

        var moved = File.ReadAllText(Fixture("Canonical", "rod-split")).Replace("origin: [0mm, 0mm, 0mm] }", "origin: [0mm, 0mm, 3mm] }", StringComparison.Ordinal);
        var off = MoldFirmament.Compile(moved, Fixture("Canonical", "rod-split"));
        var straddle = Assert.Single(off.Diagnostics, d => d.Code == MoldDiagnosticCodes.StraddlingFace);
        Assert.Contains("silhouette at 0 mm, off the parting plane at 3 mm", straddle.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CoreAndCavityInsertsFillTheBlockAroundThePart()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "housing-inserts"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        OnlyWarnings(result, MoldDiagnosticCodes.SharpInsideCorner);
        var report = result.Report!;
        // The vent's exit inside the shell is a shut-off; the rim is the parting line.
        Assert.Equal(1, report.PartingLine.Loops!.Count(l => l.Kind == MoldPartingLoopKind.ShutOff));
        Assert.Equal(1, report.PartingLine.Loops!.Count(l => l.Kind == MoldPartingLoopKind.Parting));
        var inserts = report.Inserts!;
        Assert.Equal(1, inserts.ShutOffs);
        // Block = cavity + core + part. The inserts' volumes are measured on meshes, as is the part's.
        Assert.Equal(inserts.BlockVolume, inserts.CavityVolume + inserts.CoreVolume + inserts.PartVolume, 1e-4 * inserts.BlockVolume);
        foreach (var step in new[] { result.CavityStep!, result.CoreStep! })
        {
            var imported = Aetheris.Kernel.Core.Step242.Step242Importer.ImportBody(step);
            Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
            var mass = Aetheris.Kernel.Core.Brep.Verification.BrepMassProperties.Evaluate(imported.Value);
            Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent && mass.SignedVolume > 0);
        }
        // The block reaches the margin beyond the part on every side.
        Assert.Equal(-60d, inserts.BlockMinimum.X, 6);
        Assert.Equal(-10d, inserts.BlockMinimum.Z, 6);
        Assert.Equal(41d, inserts.BlockMaximum.Z, 6);
    }

    // Block = cavity + core + part + pins: every solid closes, and the volumes add up.
    private static void AssertInsertsFillTheBlock(MoldCompileResult result)
    {
        var inserts = result.Report!.Inserts!;
        var pins = (inserts.Slides ?? []).Sum(x => x.Volume);
        Assert.Equal(inserts.BlockVolume, inserts.CavityVolume + inserts.CoreVolume + inserts.PartVolume + pins, 1e-6 * inserts.BlockVolume);
        foreach (var step in new[] { result.CavityStep!, result.CoreStep! }.Concat((result.SlideSteps ?? new Dictionary<string, string>()).Values))
        {
            var imported = Aetheris.Kernel.Core.Step242.Step242Importer.ImportBody(step);
            Assert.True(imported.IsSuccess, string.Join("\n", imported.Diagnostics.Select(d => d.Message)));
            var mass = Aetheris.Kernel.Core.Brep.Verification.BrepMassProperties.Evaluate(imported.Value);
            Assert.True(mass.IsEnclosed && mass.IsOrientationConsistent && mass.SignedVolume > 0);
        }
    }

    [Fact]
    public void ASideActionsPinFillsItsHoleAndIsCappedAcrossItsMouth()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "side-action-latch"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var slide = Assert.Single(result.Report!.Inserts!.Slides!);
        Assert.Equal("pinCore", slide.Name);
        // The hole's wall and its drill point, and the cap across the mouth in the front face.
        Assert.Equal(3, slide.Faces);
        Assert.Equal(result.Report.Actions!.Single().FaceIds, slide.PartFaces);
        Assert.Equal(-1d, slide.Pull.Y, 12);
        Assert.Contains("pinCore", result.SlideSteps!.Keys);
        AssertInsertsFillTheBlock(result);
    }

    [Fact]
    public void ARodAcrossThePullIsCutAlongItsSilhouetteIntoTwoHalves()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "rod-split"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var inserts = result.Report!.Inserts!;
        // The cylinder along its silhouette lines, and both end faces across.
        Assert.Equal(3, inserts.SplitFaces!.Count);
        Assert.True(inserts.CavityVolumeEvaluation!.Exact);
        Assert.True(inserts.CoreVolumeEvaluation!.Exact);
        Assert.True(inserts.PartVolumeEvaluation!.Exact);
        Assert.DoesNotContain("=PCURVE(", result.CavityStep!, StringComparison.Ordinal);
        Assert.DoesNotContain("=PCURVE(", result.CoreStep!, StringComparison.Ordinal);
        AssertInsertsFillTheBlock(result);
    }

    [Fact]
    public void WallsCrossingThePartingPlaneAreCutThere()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "block-mid-parting"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var inserts = result.Report!.Inserts!;
        // Four walls, four corner cylinders and the bore; the bore's section at the plane is a shut-off.
        Assert.Equal(9, inserts.SplitFaces!.Count);
        Assert.Equal(1, inserts.ShutOffs);
        AssertInsertsFillTheBlock(result);
    }

    [Fact]
    public void ADraftedWallCutBelowItsTopIsAnUndercutForTheOtherHalf()
    {
        // Drafted to open upwards, the cover's walls cannot leave the core half below a plane through their middle.
        var source = File.ReadAllText(Fixture("Canonical", "drafted-cover")).Replace("parting: Plane { at: face(-Z) }", "parting: Plane { origin: [0mm, 0mm, 5mm] }\n  inserts: 10mm", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, Fixture("Canonical", "drafted-cover"));
        Assert.False(result.IsSuccess);
        var refused = Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.InsertsUnavailable);
        Assert.Contains("cannot leave the half on its side", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ACylinderAcrossThePullCutOffItsAxisIsRefused()
    {
        var source = File.ReadAllText(Fixture("Canonical", "rod-split")).Replace("origin: [0mm, 0mm, 0mm] }", "origin: [0mm, 0mm, 3mm] }", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, Fixture("Canonical", "rod-split"));
        var refused = Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.InsertsUnavailable);
        Assert.Contains("off its axis", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RequirementsAreConceptsOverTheMeasurements()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "cover-requirements"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var requirements = result.Report!.Requirements!;
        Assert.Equal(new[] { "walls", "release" }, requirements.Select(r => r.Name));
        Assert.All(requirements, r => Assert.True(r.Passed, r.Message));
    }

    [Fact]
    public void AFailingRequirementNamesTheCheckThatFailed()
    {
        var result = MoldFirmament.CompileFile(Fixture("Invalid", "requirement-sharp-corners"));
        Assert.False(result.IsSuccess);
        var failed = Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.RequirementFailed);
        Assert.Equal(PlasticDiagnosticSeverity.Error, failed.Severity);
        Assert.Contains("HouseCorners.rounded", failed.Message, StringComparison.Ordinal);
        Assert.False(Assert.Single(result.Report!.Requirements!).Passed);
    }

    [Fact]
    public void ARequirementOnATighterWallFailsAtItsLabel()
    {
        var source = File.ReadAllText(Fixture("Canonical", "cover-requirements")).Replace("maximum <= 3mm", "maximum <= 1.8mm", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, Fixture("Canonical", "cover-requirements"));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.RequirementFailed && d.Message.Contains("HouseWall.thickEnough", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("HouseWall(wall.minimum, wall.maximum)", "HouseWal(wall.minimum, wall.maximum)")]
    [InlineData("HouseWall(wall.minimum, wall.maximum)", "HouseWall(wall.thinnest, wall.maximum)")]
    [InlineData("HouseRelease(draft.minimum, undercuts)", "HouseRelease(wall.minimum, undercuts)")]
    public void AnUnresolvableRequirementIsInvalid(string from, string to)
    {
        var source = File.ReadAllText(Fixture("Canonical", "cover-requirements")).Replace(from, to, StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, Fixture("Canonical", "cover-requirements"));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.RequirementInvalid);
    }

    [Fact]
    public void ASolidSectionIsThickAndAnErrorAtTooling()
    {
        var source = File.ReadAllText(Fixture("Canonical", "drafted-cover")).Replace("stage: Prototype", "stage: Tooling", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, Fixture("Canonical", "drafted-cover"));
        Assert.False(result.IsSuccess);
        var thick = Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.WallTooThick);
        Assert.Equal(PlasticDiagnosticSeverity.Error, thick.Severity);
    }

    [Fact]
    public void AThinWallIsAFinding()
    {
        // The same cover at 0.8 mm is below ABS's minimum wall.
        var source = File.ReadAllText(Fixture("Canonical", "drafted-hollow-cover")).Replace("wallThickness: 2mm", "wallThickness: 0.8mm", StringComparison.Ordinal);
        var result = MoldFirmament.Compile(source, Fixture("Canonical", "drafted-hollow-cover"));
        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.WallTooThin && d.Severity == PlasticDiagnosticSeverity.Error);
        Assert.Equal(0.8, result.Report!.Measurements!.NominalWall, 6);
    }

    private static MoldCompileResult CompileVariant(string fixture, params (string From, string To)[] edits)
    {
        var path = Fixture("Canonical", fixture);
        var source = File.ReadAllText(path);
        foreach (var (from, to) in edits)
        {
            Assert.Contains(from, source, StringComparison.Ordinal);
            source = source.Replace(from, to, StringComparison.Ordinal);
        }
        return MoldFirmament.Compile(source, path);
    }

    [Fact]
    public void AToolLayoutIsCheckedAndTheFillMeasured()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "cover-tool-layout"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        OnlyWarnings(result, MoldDiagnosticCodes.SharpInsideCorner);
        var report = result.Report!;
        var gate = Assert.Single(report.Gates!);
        Assert.Null(gate.Problem);
        Assert.InRange(gate.DistanceToPartingLine!.Value, 0, 1e-6);
        Assert.All(report.Ejectors!, e => { Assert.Null(e.Problem); Assert.Equal(new[] { e.FaceId!.Value }, e.SeatFaces); });
        var flow = report.Flow!;
        Assert.Equal(0d, flow.UnfilledFraction);
        // From the end of the cover to the far end, over a 2 mm wall.
        Assert.InRange(flow.MaximumFlowRatio, 40, 80);
        Assert.InRange(flow.MaximumFlowLength, 90, 140);
        // The front over the top meets the fronts round the sides, down each side wall; neither reaches the top.
        Assert.Equal(2, flow.KnitLines.Count);
        Assert.All(flow.KnitLines, k => Assert.False(k.Cosmetic));
        Assert.True(Assert.Single(report.Requirements!).Passed);
        Assert.Equal(double.Pi * 8, report.Measurements!.EjectorArea, 9);
    }

    [Fact]
    public void AKnitLineClosesBehindAHole()
    {
        var result = MoldFirmament.CompileFile(Fixture("Canonical", "gated-plate"));
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        var line = Assert.Single(result.Report!.Flow!.KnitLines);
        // From the hole's trailing edge (x = -6) to the far end of the plate (x = -60), along its centre line.
        Assert.InRange(double.Max(line.From.X, line.To.X), -8, -4);
        Assert.InRange(double.Min(line.From.X, line.To.X), -61, -57);
        Assert.InRange(line.Centroid.Y, -1.5, 1.5);
        Assert.True(line.Cosmetic);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.KnitLineOnCosmetic);
        Assert.Equal(PlasticDiagnosticSeverity.Warning, warning.Severity);
    }

    [Fact]
    public void FrontsFromTwoGatesMeetInAKnitLine()
    {
        var result = CompileVariant("gated-plate",
            ("  Gate main { kind: Edge; at: [60mm, 0mm, 0mm] }", "  Gate east { kind: Edge; at: [60mm, 0mm, 0mm] }\n  Gate west { kind: Edge; at: [-60mm, 0mm, 0mm] }"));
        // Halfway, as the gates are symmetric about the plate's middle; the hole there cuts the meeting line in two.
        var meetings = result.Report!.Flow!.KnitLines.Where(k => k.Gates.Count == 2).ToArray();
        Assert.Equal(2, meetings.Length);
        Assert.All(meetings, m => { Assert.Equal(new[] { "east", "west" }, m.Gates); Assert.InRange(m.Centroid.X, -1, 1); });
        Assert.Equal(-meetings[0].Centroid.Y, meetings[1].Centroid.Y, 6);
        // Two gates halve the flow length.
        Assert.InRange(result.Report.Flow.MaximumFlowLength, 50, 75);
    }

    [Fact]
    public void AFlowPastTheMaterialsRatioIsAFinding()
    {
        // 1.2 mm of PC over 120 mm: past PC's flow ratio of 100.
        var result = CompileVariant("gated-plate", ("to: 2.5mm", "to: 1.2mm"), ("material: ABS", "material: PC"));
        var finding = Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.FlowTooLong);
        Assert.Equal(PlasticDiagnosticSeverity.Warning, finding.Severity);
        Assert.True(result.Report!.Flow!.MaximumFlowRatio > 100);
    }

    [Theory]
    [InlineData("Gate main { kind: Edge; at: [60mm, 0mm, 0mm] }", "Gate main { kind: Edge; at: [60mm, 0mm, 9mm] }", "off the part")]
    [InlineData("Gate main { kind: Edge; at: [60mm, 0mm, 0mm] }", "Gate main { kind: Submarine; at: [20mm, 0mm, 2.5mm] }", "tunnels through the −pull half")]
    [InlineData("Gate main { kind: Edge; at: [60mm, 0mm, 0mm] }", "Gate main { kind: Pin; at: [20mm, 0mm, 0mm] }", "feeds the +pull half")]
    [InlineData("Ejector e1 { at: [-40mm, 0mm, 0mm]; diameter: 4mm }", "Ejector e1 { at: [-59mm, 0mm, 0mm]; diameter: 4mm }", "has its footprint")]
    [InlineData("Ejector e1 { at: [-40mm, 0mm, 0mm]; diameter: 4mm }", "Ejector e1 { at: [0mm, 7mm, 0mm]; diameter: 4mm }", "footprint running off the part")]
    public void AMisplacedGateOrPinIsAnError(string from, string to, string because)
    {
        var result = CompileVariant("gated-plate", (from, to));
        Assert.False(result.IsSuccess);
        var finding = Assert.Single(result.Diagnostics, d => d.Code is MoldDiagnosticCodes.GateMisplaced or MoldDiagnosticCodes.EjectorMisplaced);
        Assert.Equal(PlasticDiagnosticSeverity.Error, finding.Severity);
        Assert.Contains(because, finding.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void APinTooCloseToAWallBreaksItsClearance()
    {
        // A 4 mm pin 0.3 mm from the hole's edge: the pin fits, its 0.5 mm clearance does not.
        var result = CompileVariant("gated-plate", ("Ejector e1 { at: [-40mm, 0mm, 0mm]; diameter: 4mm }", "Ejector e1 { at: [-8.3mm, 0mm, 0mm]; diameter: 4mm }"));
        var finding = Assert.Single(result.Diagnostics, d => d.Code == MoldDiagnosticCodes.EjectorMisplaced);
        Assert.Contains("clearance", finding.Message, StringComparison.Ordinal);
        Assert.Equal(PlasticDiagnosticSeverity.Warning, finding.Severity);
    }
}
