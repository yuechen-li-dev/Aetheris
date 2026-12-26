using Aetheris.FEA.Analysis;
using Aetheris.FEA.Firmament;
using Aetheris.FEA.Mechanics;
using Aetheris.Kernel.Core.Math;
using Xunit.Abstractions;

namespace Aetheris.FEA.Tests;

/// <summary>An Analysis inside an Assembly: bonded contacts between parts on their own grids.</summary>
public sealed class AssemblyAnalysisTests(ITestOutputHelper output)
{
    private const string Parts = """
        Template<L: Length, S: Length> Struct Bar {
            Box Body { size: [L, S, S] }
            Region Left { faces: [Body.face(-X)] }
            Region Right { faces: [Body.face(+X)] }
            Region Top { faces: [Body.face(+Z)] }
            Region Bottom { faces: [Body.face(-Z)] }
            Region Front { faces: [Body.face(-Y)] }
            expose { Region Left; Region Right; Region Top; Region Bottom; Region Front; Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }

        """;

    // Two bars end to end along X, 37 and 63 mm long.
    private static string Split(string analysis, string contact = "Interface<Contact> Joint { a: A.Right; b: B.Left; kind: Seated }") => Parts + $$"""
        Assembly Split {
            <Assembly Split>
                <Part A = Bar<L:37mm, S:20mm>> Placement { from: Foot.Frame; to: World; translateLocal: [18.5mm, 0mm, 0mm]; } </Part>
                <Part B = Bar<L:63mm, S:20mm>> Placement { from: Foot.Frame; to: World; translateLocal: [68.5mm, 0mm, 0mm]; } </Part>
            </Assembly>
            anchor: Split;
            {{contact}}
            Analysis LinearElastic Pull {
                {{analysis}}
            }
        }
        """;

    private AssemblyAnalysisResult Solve(string source, bool adapt = false)
    {
        var compiled = AssemblyAnalysisCompiler.Compile(source);
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var result = AssemblyAnalysisSolver.Solve(compiled.Analysis!, adapt);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        foreach (var c in result.Contacts) output.WriteLine($"{c.Name}: force {c.ForceNewton}, along {c.AlongNewton:G9}, across {c.AcrossNewton:G4}, about {c.AboutNewtonMeters:G4}, area {c.AreaSquareMeters:G9}, slip {c.LargestSlipMeters:E2}");
        return result;
    }

    [Fact]
    public void TwoMaterialsInARowGiveTheExactField()
    {
        // No sideways strain, so the stress is F/A everywhere and each bar stretches by its own modulus.
        var result = Solve(Split("""
            Material Soft { bodies: [A]; youngsModulus: 70GPa; poissonRatio: 0 }
            Material Hard { bodies: [B]; youngsModulus: 210GPa; poissonRatio: 0 }
            idealize: { Seated: Bonded }
            Fixed Wall { region: A.Left }
            Force Load { region: B.Right; vector: [400N, 0N, 0N] }
            spacing: 7mm
            """));
        const double stress = 1e6, soft = 70e9, hard = 210e9;
        var worst = 0d;
        foreach (var n in result.Bodies[0].Displacements) worst = Math.Max(worst, (n.DisplacementMeters - new Vector3D(stress * n.Position.X / soft, 0, 0)).Length);
        foreach (var n in result.Bodies[1].Displacements) worst = Math.Max(worst, (n.DisplacementMeters - new Vector3D(stress * (.037 / soft + (n.Position.X - .037) / hard), 0, 0)).Length);
        output.WriteLine($"worst displacement error {worst / (stress * .1 / soft):E2} of the travel; {result.Bodies[0].System.DegreesOfFreedom} dofs, {result.Bodies[0].Solver.Method}");
        Assert.InRange(worst, 0, 1e-6 * stress * .1 / soft);
        Assert.All(result.Bodies, b => Assert.Equal(stress, b.MaximumVonMisesPascal, stress * 1e-5));
        var contact = Assert.Single(result.Contacts);
        Assert.Equal(400, contact.AlongNewton, 1e-3); Assert.Equal(4e-4, contact.AreaSquareMeters, 1e-12);
    }

    private const string Uniform = "Material M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Bonded }\nspacing: 6mm\n";

    [Fact]
    public void AnObliqueJointPassesUniformStressThrough()
    {
        // The cut runs from (40, 0) to (60, 20) through grids that match neither it nor each other.
        const string wedge = """
            Template<X0: Length, X1: Length, X2: Length, X3: Length> Struct Wedge {
                Point2 P1 { position: [X1, 0mm] }
                Point2 P2 { position: [X2, 20mm] }
                Point2 P3 { position: [X3, 20mm] }
                Path Outline { start: Point2(X0, 0mm); heading: 0deg
                    Line Low { to: P1 }
                    Line Right { to: P2 }
                    Line High { to: P3 }
                    Close Left }
                Profile Section from Outline
                Extrude Body { profile: Section; from: 0mm; to: 20mm }
                Region Left { faces: [Body.Side("profile:Section.Outer.Left")] }
                Region Right { faces: [Body.Side("profile:Section.Outer.Right")] }
                expose { Region Left; Region Right; Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
            }

            """;
        var result = Solve(wedge + """
            Assembly Split {
                <Assembly Split>
                    <Part A = Wedge<X0:0mm, X1:40mm, X2:60mm, X3:0mm>> Placement { from: Foot.Frame; to: World; } </Part>
                    <Part B = Wedge<X0:40mm, X1:100mm, X2:100mm, X3:60mm>> Placement { from: Foot.Frame; to: World; } </Part>
                </Assembly>
                anchor: Split;
                Interface<Contact> Joint { a: A.Right; b: B.Left; kind: Seated }
                Analysis LinearElastic Pull {
                    Fixed Wall { region: A.Left }
                    Force Load { region: B.Right; vector: [400N, 0N, 0N] }
            """ + Uniform + "} }");
        Assert.All(result.Bodies, b => Assert.Equal(1e6, b.MaximumVonMisesPascal, 1e6 * 1e-4));
        var contact = Assert.Single(result.Contacts);
        Assert.Equal(400, contact.ForceNewton.X, 1e-3);
        Assert.Equal((400 / Math.Sqrt(2), 400 / Math.Sqrt(2)), (contact.AlongNewton, contact.AcrossNewton), Close(1e-3)); // tension and shear on a face at 45 degrees
        Assert.Equal(4e-4 * Math.Sqrt(2), contact.AreaSquareMeters, 1e-9);
    }

    private static IEqualityComparer<(double, double)> Close(double by) => EqualityComparer<(double, double)>.Create((x, y) => Math.Abs(x.Item1 - y.Item1) <= by && Math.Abs(x.Item2 - y.Item2) <= by, _ => 0);

    private static string Bent(string kind, string b) => Split($$"""
        Material M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0.3 }
        idealize: { {{kind}}: Bonded }
        Fixed Wall { region: A.Left }
        Force Load { region: B.Right; vector: [0N, 0N, -400N] }
        spacing: 7mm
        """, kind == "Fused" ? "Interface<Contact> Joint { a: A; b: B; kind: Fused }" : "Interface<Contact> Joint { a: A.Right; b: B.Left; kind: Seated }").Replace("Bar<L:63mm, S:20mm>> Placement { from: Foot.Frame; to: World; translateLocal: [68.5mm", b);

    [Fact]
    public void ABentBarDoesNotNoticeItsJoint()
    {
        // The same cantilever as two bonded parts, as two fused parts that touch, as two that run into each other, and by hand.
        var bonded = Solve(Bent("Seated", "Bar<L:63mm, S:20mm>> Placement { from: Foot.Frame; to: World; translateLocal: [68.5mm"));
        var touching = Solve(Bent("Fused", "Bar<L:63mm, S:20mm>> Placement { from: Foot.Frame; to: World; translateLocal: [68.5mm"));
        var overlapping = Solve(Bent("Fused", "Bar<L:83mm, S:20mm>> Placement { from: Foot.Frame; to: World; translateLocal: [58.5mm"));
        double Tip(AssemblyAnalysisResult r) => r.Bodies.Max(b => b.MaximumDisplacementMeters);
        double i = Math.Pow(.02, 4) / 12, byHand = 400 * 1e-3 / (3 * 200e9 * i) + 1.2 * 400 * .1 / (200e9 / 2.6 * 4e-4);
        output.WriteLine($"tip: bonded {Tip(bonded):E5}, touching {Tip(touching):E5}, overlapping {Tip(overlapping):E5}, by hand {byHand:E5}");
        Assert.Equal((2, 1, 1), (bonded.Bodies.Count, touching.Bodies.Count, overlapping.Bodies.Count));
        Assert.Equal(["A", "B"], overlapping.Analysis.Bodies[0].Parts);
        Assert.Equal("OnePiece", Assert.Single(overlapping.Analysis.Contacts).Idealization);
        Assert.Equal(Tip(touching), Tip(overlapping), Tip(touching) * 1e-9); // the shared 20 mm is there once
        Assert.Equal(Tip(touching), Tip(bonded), Tip(touching) * 3e-3);
        Assert.Equal(byHand, Tip(touching), byHand * .02);
        // The joint carries the shear, and the moment of a load 63 mm away.
        var contact = Assert.Single(bonded.Contacts);
        Assert.Equal(-400, contact.ForceNewton.Z, 1e-2); Assert.Equal(400 * .063, contact.MomentNewtonMeters.Y, 1e-3);
    }

    [Fact, Trait("Category", "Slow")]
    public void AShaftInATiltedSleeveIsHeldAllRound()
    {
        // A sleeve in a wall that is not analysed holds a shaft that is pushed along and twisted, on an axis no grid follows.
        const string round = """
            Template<R: Length, B: Length, L: Length> Struct Tube {
                Circle2 Out { center: [0mm,0mm]; radius: R }
                Circle2 In { center: [0mm,0mm]; radius: B }
                Profile P { Loop Outer { Out |> TraceLoop } Loop Inner { In |> TraceLoop } }
                Extrude Body { profile: P; from: 0mm; to: L }
                Region Bore { faces: [Body.Side("profile:P.Inner.In_Curve")] }
                Region Outside { faces: [Body.Side("profile:P.Outer.Out_Curve")] }
                Region End { faces: [Body.face(+Z)] }
                expose { Region Bore; Region Outside; Region End; Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
            }

            """;
        string Source(string at) => round + $$"""
            Assembly Held {
                <Assembly Held>
                    <Part Sleeve = Tube<R:12mm, B:8mm, L:20mm>> Placement { from: Foot.Frame; to: World; {{at}} } </Part>
                    <Part Shaft = Tube<R:8mm, B:3mm, L:28mm>> Placement { from: Foot.Frame; to: World; {{at}} } </Part>
                    <Part Wall = Tube<R:30mm, B:12mm, L:20mm>> Placement { from: Foot.Frame; to: World; {{at}} } </Part>
                </Assembly>
                anchor: Held;
                Interface<Contact> Grip { a: Sleeve.Bore; b: Shaft.Outside; kind: Seated }
                Interface<Contact> Seat { a: Wall.Bore; b: Sleeve.Outside; kind: Seated }
                Analysis LinearElastic Push {
                    bodies: [Sleeve, Shaft]
                    boundary: { Rigid: [Wall] }
                    Material M { bodies: [Held]; youngsModulus: 200GPa; poissonRatio: 0.3 }
                    idealize: { Seated: Bonded }
                    Pressure Push { region: Shaft.End; value: 2MPa }
                    Moment Twist { region: Shaft.End; vector: [0N*m, 0N*m, 3N*m] }
                    spacing: 6mm
                }
            }
            """;
        var result = Solve(Source("rotateLocal: { axis: X; angle: 35deg }"));
        var axis = new Vector3D(0, -Math.Sin(35 * Math.PI / 180), Math.Cos(35 * Math.PI / 180));
        double end = Math.PI * (64e-6 - 9e-6) * 2e6;
        var grip = result.Contacts.Single(c => c.Name == "Grip"); var seat = result.Contacts.Single(c => c.Name == "Seat");
        // What pushes the shaft goes through both contacts: the shaft gives it to the sleeve, and the wall holds it.
        Assert.Equal(-end, grip.ForceNewton.Dot(axis), end * 5e-3); Assert.Equal(end, seat.ForceNewton.Dot(axis), end * 5e-3);
        Assert.Equal(0, (grip.ForceNewton + seat.ForceNewton).Length, end * 1e-6);
        // Of the 3 N m about the world's Z, this is what turns the shaft.
        double turn = 3 * axis.Z; Assert.Equal((turn, -turn), (grip.MomentNewtonMeters.Dot(axis), seat.MomentNewtonMeters.Dot(axis)), Close(3e-2));
        Assert.Equal(("Bonded", "Bonded"), (grip.Idealization, seat.Idealization));
        Assert.Equal(2 * Math.PI * .008 * .020, grip.AreaSquareMeters, 1e-3 * grip.AreaSquareMeters);
    }

    [Fact, Trait("Category", "Slow")]
    public void TheCanonicalPostTakesItsMaterialsFromTheAssembly()
    {
        var compiled = AssemblyAnalysisCompiler.CompileFile(Path.Combine(Root(), "fixtures", "Canonical", "FEA", "loaded-post.firmament"));
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Equal([("Base", "Base, Pad"), ("Post", "Post")], compiled.Analysis!.Bodies.Select(b => (b.Name, string.Join(", ", b.Parts))));
        Assert.Equal(["ASTM A36 structural steel", "304 stainless steel, annealed"], compiled.Analysis.Bodies.Select(b => b.Analysis.Materials[0].Id));
        Assert.Equal([("Bolted", "Bonded", "Floor"), ("Grip", "Bonded", null), ("Rest", "Bonded", "Floor"), ("PadWeld", "OnePiece", null)], compiled.Analysis.Contacts.Select(c => (c.Contact, c.Idealization, c.Rigid)));
        var result = AssemblyAnalysisSolver.Solve(compiled.Analysis, adapt: false);
        Assert.True(result.IsSuccess);
        // The two contacts with the floor hold the 200 N between them.
        Assert.Equal(200, -result.Contacts.Where(c => c.Name is "Bolted" or "Rest").Sum(c => c.ForceNewton.X), 1e-3);
        // Bending of the post where the peak is read, by hand.
        var peak = result.Bodies[1].PeakClearOfSupports!; double byHand = 32 * 200 * (.040 - peak.Position.Z) / (Math.PI * Math.Pow(.012, 3));
        Assert.Equal(byHand, peak.VonMisesPascal, byHand * .1);
    }

    private static string Root()
    {
        var at = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(at, "fixtures"))) at = Path.GetDirectoryName(at)!;
        return at;
    }

    [Fact, Trait("Category", "Slow")]
    public void AStudyRefinesBothPartsAndReadsThePeakAwayFromTheJoint()
    {
        var source = Split("""
            Material Soft { bodies: [A]; material: Standard.Materials.StainlessSteel.304_Annealed }
            Material Hard { bodies: [B]; youngsModulus: 400GPa; poissonRatio: 0.2 }
            idealize: { Seated: Bonded }
            Fixed Wall { region: A.Left }
            Force Load { region: B.Right; vector: [0N, 0N, -400N] }
            """);
        var result = Solve(source, adapt: true);
        output.WriteLine($"{result.Study!.Status}: {result.Study.StopReason} peak {result.Study.Cycles[^1].PeakVonMisesPascal / 1e6:F3} MPa, {result.Study.Cycles.Count} cycles, error {result.Study.PeakErrorEstimate:P1}");
        Assert.NotEqual("failed", result.Study.Status);
        Assert.True(result.Study.Cycles.Count > 1);
        Assert.Equal(-400, Assert.Single(result.Contacts).ForceNewton.Z, 1e-2);
    }

    [Theory]
    [InlineData("Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }", "fea-contact-idealization-missing", "idealize: { Seated: Bonded }")]
    [InlineData("Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nidealize: { Seated: Bonded }", "fea-body-material-missing", "'A' has no material")]
    [InlineData("Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Separate }", "fea-rigid-body-mode", "Nothing holds B.")]
    [InlineData("Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Bonded }\noverride: { Separate: [Joint] }", "fea-rigid-body-mode", "Nothing holds B.")]
    [InlineData("Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Bonded }\noverride: { Separate: [Weld] }", "fea-contact-unknown", "It has Joint.")]
    [InlineData("Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Pin }", "fea-contact-idealization-invalid", "Pin is for Journal")]
    [InlineData("Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Unilateral }", "fea-contact-idealization-invalid", "Bonded, Sliding, Pin, Separate")]
    [InlineData("Fixed Wall { region: A.Left }\nHold H { joint: Swing }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Sliding }", "fea-hold-invalid", "not a joint that moves")]
    [InlineData("bodies: [B]\nFixed Wall { region: B.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [B]; youngsModulus: 200GPa; poissonRatio: 0 }", "fea-contact-boundary-undeclared", "boundary: { Rigid: [A] }")]
    [InlineData("bodies: [C]\nFixed Wall { region: B.Left }", "fea-body-unknown", "'C'")]
    [InlineData("Fixed Wall { region: A.Side }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Bonded }", "fea-boundary-region-unresolved", "'A.Side' is not a Region")]
    [InlineData("Fixed Wall { region: A.Left }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Bonded }", "fea-missing-load", "on one of the bodies")]
    [InlineData("pose: Open\nFixed Wall { region: A.Left }", "fea-pose-invalid", "pose: { motion: Cycle; at: 0.5s }")]
    [InlineData("pose: { motion: Cycle; at: 0.5s }", "fea-pose-invalid", "The assembly has none")]
    [InlineData("Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\nMaterial M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0 }\nidealize: { Seated: Bonded }\nsolver: fast", "firmament-v2-canonical-field-unknown", "solver")]
    public void WhatIsNotSaidIsAskedFor(string analysis, string code, string says)
    {
        var compiled = AssemblyAnalysisCompiler.Compile(Split(analysis));
        var error = compiled.Diagnostics.FirstOrDefault(d => d.Code == code);
        Assert.True(error is not null, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Contains(says, error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ATouchingPairMustBeDeclared()
    {
        var compiled = AssemblyAnalysisCompiler.Compile(Split(Uniform + "Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }", contact: ""));
        Assert.Contains("A | B", Assert.Single(compiled.Diagnostics, d => d.Code == "fea-contact-undeclared").Message, StringComparison.Ordinal);
    }

    private const string Pull = "Fixed Wall { region: A.Left }\nForce F { region: B.Right; vector: [1N,0N,0N] }\n";

    [Fact]
    public void PartsThatShareSpaceAreOnePieceOrRefused()
    {
        string Overlapping(string analysis) => Split(analysis, "Interface<Contact> Joint { a: A; b: B; kind: Fused }").Replace("Bar<L:63mm, S:20mm>> Placement { from: Foot.Frame; to: World; translateLocal: [68.5mm", "Bar<L:83mm, S:20mm>> Placement { from: Foot.Frame; to: World; translateLocal: [58.5mm");
        const string two = "Material S { bodies: [A]; youngsModulus: 70GPa; poissonRatio: 0.3 }\nMaterial H { bodies: [B]; youngsModulus: 200GPa; poissonRatio: 0.3 }\nidealize: { Fused: Bonded }\n";
        Assert.Contains("share space", Assert.Single(AssemblyAnalysisCompiler.Compile(Overlapping(two + Pull)).Diagnostics, d => d.Code == "fea-fused-overlap").Message, StringComparison.Ordinal);
        // B covers the end of A.
        const string one = "Material M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0.3 }\nidealize: { Fused: Bonded }\nFixed Wall { region: A.Left }\nForce F { region: A.Right; vector: [0N,0N,-1N] }\n";
        Assert.Contains("inside 'B'", Assert.Single(AssemblyAnalysisCompiler.Compile(Overlapping(one)).Diagnostics, d => d.Code == "fea-region-covered").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASeparateContactPassesNothing()
    {
        // Each half is held on its own, so the half without a load stays still.
        var result = Solve(Split("Material M { bodies: [Split]; youngsModulus: 200GPa; poissonRatio: 0.3 }\nidealize: { Seated: Separate }\nFixed Wall { region: A.Left }\nFixed Far { region: B.Right }\nForce F { region: A.Top; vector: [0N,0N,-10N] }\nspacing: 10mm"));
        Assert.Empty(result.Contacts); Assert.Equal("Separate", Assert.Single(result.Analysis.Contacts).Idealization);
        Assert.True(result.Bodies[0].MaximumDisplacementMeters > 1e-9); Assert.Equal(0, result.Bodies[1].MaximumDisplacementMeters);
    }

    // Unlike materials that may swell sideways each in its own way. A bond would not let them.
    private const string Squeezed = """
        Material Soft { bodies: [A]; youngsModulus: 3GPa; poissonRatio: 0.4 }
        Material Hard { bodies: [B]; youngsModulus: 200GPa; poissonRatio: 0.3 }
        idealize: { Seated: Sliding }
        Fixed Wall { region: A.Left; components: [X] }
        Fixed FloorA { region: A.Bottom; components: [Z] }
        Fixed SideA { region: A.Front; components: [Y] }
        Fixed FloorB { region: B.Bottom; components: [Z] }
        Fixed SideB { region: B.Front; components: [Y] }
        spacing: 7mm

        """;

    [Fact]
    public void ASlidingJointPressesUnlikeMaterialsWithoutShear()
    {
        var result = Solve(Split(Squeezed + "Force Load { region: B.Right; vector: [-400N, 0N, 0N] }"));
        Assert.All(result.Bodies, b => Assert.Equal(1e6, b.MaximumVonMisesPascal, 1e6 * 1e-5));
        foreach (var (body, young, poisson, from) in new[] { (result.Bodies[0], 3e9, .4, 0d), (result.Bodies[1], 200e9, .3, .037) })
            foreach (var n in body.Displacements)
            {
                var strain = 1e6 / young; var p = n.Position; var pushed = from == 0 ? -strain * p.X : -(1e6 / 3e9) * .037 - strain * (p.X - .037);
                Assert.InRange((n.DisplacementMeters - new Vector3D(pushed, poisson * strain * (p.Y + .01), poisson * strain * (p.Z - body.Displacements.Min(q => q.Position.Z)))).Length, 0, 1e-10);
            }
        var contact = Assert.Single(result.Contacts);
        Assert.Equal(("Sliding", -400d, 0d), (contact.Idealization, Math.Round(contact.AlongNewton, 3), Math.Round(contact.AcrossNewton, 6)));
        Assert.Equal((400d, 0d), (contact.PushNewton, contact.PullNewton), Close(1e-2));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "fea-contact-pulls");
    }

    [Fact]
    public void ASlidingJointThatPullsIsReported()
    {
        var result = Solve(Split(Squeezed + "Force Load { region: B.Right; vector: [400N, 0N, 0N] }"));
        Assert.Contains("'Joint' slides, and pulls with 400 N", Assert.Single(result.Diagnostics, d => d.Code == "fea-contact-pulls").Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Fixed FloorB { region: B.Bottom; components: [Z] }", "B can slide along (0, 0, 1)")]
    [InlineData("Fixed SideB { region: B.Front; components: [Y] }", "B can slide along (0, 1, 0)")]
    public void AMechanismIsNamedWithItsMotion(string without, string says)
    {
        var compiled = AssemblyAnalysisCompiler.Compile(Split((Squeezed + "Force Load { region: B.Right; vector: [-400N, 0N, 0N] }").Replace(without, "")));
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Message)));
        var result = AssemblyAnalysisSolver.Solve(compiled.Analysis!, adapt: false);
        Assert.False(result.IsSuccess);
        Assert.Contains(says, Assert.Single(result.Diagnostics, d => d.Code == "fea-rigid-body-mode").Message, StringComparison.Ordinal);
    }

    // A shaft with 0.2 mm all round in a sleeve that does not give, on an axis no grid follows.
    private static string Turning(string analysis) => """
        Template<R: Length, B: Length, L: Length> Struct Tube {
            Circle2 Out { center: [0mm,0mm]; radius: R }
            Circle2 In { center: [0mm,0mm]; radius: B }
            Profile P { Loop Outer { Out |> TraceLoop } Loop Inner { In |> TraceLoop } }
            Extrude Body { profile: P; from: 0mm; to: L }
            Region Bore { faces: [Body.Side("profile:P.Inner.In_Curve")] }
            Region Outside { faces: [Body.Side("profile:P.Outer.Out_Curve")] }
            Region End { faces: [Body.face(+Z)] }
            expose { Region Bore; Region Outside; Region End; Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } }
        }

        """ + $$"""
        Assembly Held {
            <Assembly Held>
                <Part Sleeve = Tube<R:12mm, B:8.2mm, L:20mm>> Placement { from: Foot.Frame; to: World; rotateLocal: { axis: X; angle: 35deg } } </Part>
                <Part Shaft = Tube<R:8mm, B:3mm, L:28mm>></Part>
            </Assembly>
            anchor: Held;
            Interface<Revolute> Swing {
                a: Held.Sleeve.Foot.Frame
                b: Held.Shaft.Foot.Frame
                contact: Journal { a: Held.Sleeve.Bore; b: Held.Shaft.Outside; clearance: 0.2mm }
            }
            Analysis LinearElastic Push {
                bodies: [Shaft]
                boundary: { Rigid: [Sleeve] }
                Material M { bodies: [Shaft]; youngsModulus: 200GPa; poissonRatio: 0.3 }
                Pressure Push { region: Shaft.End; value: 2MPa }
                Moment Twist { region: Shaft.End; vector: [0N*m, 0N*m, 3N*m] }
                spacing: 6mm
                {{analysis}}
            }
        }
        """;

    [Fact]
    public void AHeldJointSaysWhatItsDriveMustSupply()
    {
        var result = Solve(Turning("idealize: { Journal: Pin }\nHold Drive { joint: Swing }"));
        var tilt = 35 * Math.PI / 180;
        var hold = Assert.Single(result.Holds);
        Assert.Equal(("Drive", "Swing", "Shaft"), (hold.Name, hold.Joint, hold.Moved));
        // The drive supplies the opposite of what turns the shaft. The push goes into the pin.
        Assert.Equal(-3 * Math.Cos(tilt), hold.MomentNewtonMeters!.Value, 1e-2);
        Assert.Null(hold.ForceNewton);
        Assert.Equal(("Pin", "Sleeve"), (result.Analysis.Contacts[0].Idealization, result.Analysis.Contacts[0].Rigid));
    }

    [Theory]
    [InlineData("Pin", "Shaft can turn about (0, 0.574, -0.819) through")]
    [InlineData("Sliding", "That is one of 2 free motions.")]
    public void AJointThatNothingHoldsIsAMechanism(string how, string says)
    {
        var compiled = AssemblyAnalysisCompiler.Compile(Turning($"idealize: {{ Journal: {how} }}"));
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Message)));
        var message = Assert.Single(AssemblyAnalysisSolver.Solve(compiled.Analysis!, adapt: false).Diagnostics, d => d.Code == "fea-rigid-body-mode").Message;
        Assert.Contains(says, message, StringComparison.Ordinal);
    }

    [Fact]
    public void AHeldSlideSaysWhatItsDriveMustPushWith()
    {
        // A block on a rail, pushed down and along it. The keeper beside it stops it from drifting off.
        var result = Solve("""
            Template<L: Length, H: Length> Struct Slab {
                Box Body { size: [L, 20mm, H] }
                Region Top { faces: [Body.face(+Z)] }
                Region Bottom { faces: [Body.face(-Z)] }
                Region Front { faces: [Body.face(-Y)] }
                expose {
                    Region Top; Region Bottom; Region Front;
                    Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; }
                    Semantic Under { DatumFrame Frame = [0,0,0] x [0,1,0] y [0,0,1] z [1,0,0]; }
                    Semantic Along { DatumFrame Frame = [0mm,0mm,H] x [0,1,0] y [0,0,1] z [1,0,0]; }
                }
            }
            Assembly Bench {
                <Assembly Bench>
                    <Part Rail = Slab<L:80mm, H:10mm>> Placement { from: Foot.Frame; to: World; } </Part>
                    <Part Block = Slab<L:30mm, H:15mm>></Part>
                </Assembly>
                anchor: Bench;
                Interface<Prismatic> Travel {
                    a: Bench.Rail.Along.Frame
                    b: Bench.Block.Under.Frame
                    contact: Guide { a: Rail.Top; b: Block.Bottom; clearance: 0mm }
                }
                Analysis LinearElastic Push {
                    Material M { bodies: [Bench]; youngsModulus: 200GPa; poissonRatio: 0.3 }
                    idealize: { Guide: Sliding }
                    Fixed Ground { region: Rail.Bottom }
                    Fixed Keeper { region: Block.Front; components: [Y] }
                    Hold Screw { joint: Travel }
                    Force Load { region: Block.Top; vector: [50N, 0N, -200N] }
                    spacing: 7mm
                }
            }
            """);
        var hold = Assert.Single(result.Holds);
        Assert.Equal(-50, hold.ForceNewton!.Value, 1e-3); Assert.Null(hold.MomentNewtonMeters); Assert.Equal("Block", hold.Moved);
        Assert.Equal(200, Math.Abs(Assert.Single(result.Contacts).AlongNewton), 1e-3);
    }

    [Fact]
    public void AHoldNeedsAContactThatMoves()
    {
        var compiled = AssemblyAnalysisCompiler.Compile(Turning("idealize: { Journal: Bonded }\nHold Drive { joint: Swing }"));
        Assert.Contains("it has Swing (Bonded)", Assert.Single(compiled.Diagnostics, d => d.Code == "fea-hold-no-contact").Message, StringComparison.Ordinal);
    }

    [Fact, Trait("Category", "Slow")]
    public void TheCanonicalHingeIsInBalance()
    {
        var compiled = AssemblyAnalysisCompiler.CompileFile(Path.Combine(Root(), "fixtures", "Canonical", "FEA", "held-hinge.firmament"));
        Assert.True(compiled.IsSuccess, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var result = AssemblyAnalysisSolver.Solve(compiled.Analysis!, adapt: false);
        Assert.True(result.IsSuccess);
        // 200 N at 30 mm from the pin.
        Assert.Equal(6, Assert.Single(result.Holds).MomentNewtonMeters!.Value, 1e-4);
        var pin = result.Contacts.Single(c => c.Name == "Swing");
        Assert.Equal(200, pin.AcrossNewton, 1e-2);
        // The seat has no friction, and the load is above it.
        Assert.Equal(0, result.Contacts.Single(c => c.Name == "ArmOnBracket").AcrossNewton, 1e-6);
        Assert.Contains(result.Diagnostics, d => d.Code == "fea-contact-pulls");
    }

    // A block that a screw moves along a rail, or lifts off it.
    private static string Travelling(string pose, string toward) => $$"""
        Template<L: Length, H: Length> Struct Slab {
            Box Body { size: [L, 20mm, H] }
            Region Top { faces: [Body.face(+Z)] }
            Region Bottom { faces: [Body.face(-Z)] }
            expose {
                Region Top; Region Bottom;
                Semantic Foot { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; }
                Semantic Under { DatumFrame Frame = [0,0,0] {{toward}}; }
                Semantic Along { DatumFrame Frame = [0mm,0mm,H] {{toward}}; }
            }
        }
        Assembly Bench {
            <Assembly Bench>
                <Part Rail = Slab<L:80mm, H:10mm>> Placement { from: Foot.Frame; to: World; } </Part>
                <Part Stop = Slab<L:10mm, H:12mm>> Placement { from: Foot.Frame; to: World; translateLocal: [30mm, 0mm, 10mm]; } </Part>
                <Part Block = Slab<L:20mm, H:15mm>></Part>
            </Assembly>
            anchor: Bench;
            Interface<Prismatic> Travel { a: Bench.Rail.Along.Frame; b: Bench.Block.Under.Frame }
            Interface<Contact> Seat { a: Rail.Top; b: Block.Bottom; kind: Seated }
            Interface<Contact> StopSeat { a: Rail.Top; b: Stop.Bottom; kind: Seated }
            Analysis LinearElastic Push {
                {{pose}}
                bodies: [Block]
                boundary: { Rigid: [Rail]; Separate: [Stop] }
                Material M { bodies: [Block]; youngsModulus: 200GPa; poissonRatio: 0.3 }
                idealize: { Seated: Bonded }
                Force Load { region: Block.Top; vector: [50N, 0N, -200N] }
                spacing: 10mm
            }
        }
        Motion Go {
            duration: 1s
            repeat: Once
            Track Screw { target: Bench.Travel.translation; interpolation: Linear
                Keyframe Near { at: 0s; value: 0mm }
                Keyframe Far { at: 1s; value: 20mm } }
        }
        """;
    private const string AlongX = "x [0,1,0] y [0,0,1] z [1,0,0]", Up = "x [1,0,0] y [0,1,0] z [0,0,1]";

    [Fact]
    public void APoseMovesThePartsAndTheirContacts()
    {
        var result = Solve(Travelling("pose: { motion: Go; at: 500ms }", AlongX));
        Assert.Equal(new AssemblyAnalysisPose("Go", .5), result.Analysis.Pose);
        // The block now stands 10 mm along the rail, and is loaded and held there.
        Assert.Equal((0, .020), (result.Bodies[0].Displacements.Min(d => d.Position.X), result.Bodies[0].Displacements.Max(d => d.Position.X)), Close(1e-9));
        var seat = Assert.Single(result.Contacts);
        Assert.Equal(.010, seat.CentreMeters.X, 1e-9); Assert.Equal(200, Math.Abs(seat.AlongNewton), 1e-3);
    }

    [Theory]
    [InlineData("pose: { motion: Go; at: 1s }", AlongX, "assembly-solid", "At 1 s of 'Go': ")] // it runs into the stop
    [InlineData("pose: { motion: Go; at: 1s }", Up, "fea-rigid-body-mode", "Nothing holds Block.")] // it hangs over the rail
    [InlineData("pose: { motion: Go; at: 1.2s }", AlongX, "fea-pose-invalid", "'Go' runs from 0 to 1 s")]
    [InlineData("pose: { motion: Return; at: 1s }", AlongX, "fea-pose-invalid", "The assembly has Go.")]
    [InlineData("pose: { motion: Go; at: 5mm }", AlongX, "fea-pose-invalid", "Write pose: { motion: Cycle; at: 0.5s }")]
    [InlineData("pose: { motion: Go; at: 0s }\nconfiguration: Compiled", AlongX, "fea-pose-invalid", "or neither")]
    public void WhatGoesWrongAtAPoseSaysSo(string pose, string toward, string code, string says)
    {
        var compiled = AssemblyAnalysisCompiler.Compile(Travelling(pose, toward));
        var error = compiled.Diagnostics.FirstOrDefault(d => d.Code.StartsWith(code, StringComparison.Ordinal));
        Assert.True(error is not null, string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.Contains(says, error!.Message, StringComparison.Ordinal);
    }

    [Theory, Trait("Category", "Slow")]
    [InlineData(60)]
    [InlineData(250)]
    public void ThePressNeedsTheTorqueOfVirtualWork(int degrees)
    {
        // Statics are exact on any grid, so this one is coarse.
        var source = File.ReadAllText(Path.Combine(Root(), "fixtures", "Canonical", "FEA", "eccentric-press.firmament")).Replace("at: 60s/360 }", $"at: {degrees}s/360 }}\n        spacing: 12mm");
        var result = Solve(source);
        double t = degrees * Math.PI / 180, r = 15, l = 90, travel = r * Math.Sin(t) * (1 + r * Math.Cos(t) / Math.Sqrt(l * l - Math.Pow(r * Math.Sin(t), 2)));
        Assert.Equal(-1000 * travel / 1000, Assert.Single(result.Holds).MomentNewtonMeters!.Value, 1e-4);
    }

    [Fact, Trait("Category", "Slow")]
    public void APoseEqualsAFileCompiledInThatPosition()
    {
        var source = File.ReadAllText(Path.Combine(Root(), "fixtures", "Canonical", "FEA", "held-hinge.firmament")).Replace("Fixed Ground", "spacing: 9mm\n        Fixed Ground");
        var posed = Solve(source.Replace("spacing: 9mm", "spacing: 9mm\n        pose: { motion: Open; at: 1s }")
            + "Motion Open { duration: 2s; repeat: Once\n Track T { target: Hinge.Swing.angle; interpolation: Linear\n Keyframe A { at: 0s; value: 0deg }\n Keyframe B { at: 2s; value: 60deg } } }");
        var compiled = Solve(source.Replace("b: Hinge.Arm.Hub.Frame", "b: Hinge.Arm.Hub.Frame\n        state: 30deg"));
        Assert.Equal(6 * Math.Cos(Math.PI / 6), posed.Holds[0].MomentNewtonMeters!.Value, 1e-4);
        foreach (var (p, c) in posed.Bodies.Zip(compiled.Bodies))
        {
            Assert.Equal(c.MaximumVonMisesPascal, p.MaximumVonMisesPascal, c.MaximumVonMisesPascal * 1e-6);
            Assert.Equal(c.MaximumDisplacementMeters, p.MaximumDisplacementMeters, c.MaximumDisplacementMeters * 1e-6);
        }
    }
}
