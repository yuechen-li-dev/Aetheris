using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Mechanisms;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>Closure milestone 1: a root-level SliderCrank derives its rod and slider coordinates from the crank,
/// and the assembly's poses match the analytical slider-crank at every crank angle.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblyClosureTests
{
    private const string Fixture = "fixtures/Canonical/AssemblyInterfaces/slider-crank-closure.firmament";
    private const double R = 44, L = 145, BoreY = 200;

    [Fact]
    public void Witness_AdmitsClosureAndCompilesTheClosedPose()
    {
        var compiled = Compile(File.ReadAllText(Path()));
        Assert.True(compiled.IsSuccess, Evidence(compiled.Diagnostics));
        var ir = compiled.Ir!;
        var closure = Assert.Single(ir.Closures);
        Assert.Equal(("Loop", "Crank", "RodOnPin", "PistonInBore"), (closure.Name, closure.CrankJoint, closure.RodJoint, closure.SliderJoint));
        Assert.Equal(R, closure.CrankRadiusMm, 9);
        Assert.Equal(L, closure.RodLengthMm, 9);
        Assert.Equal(0, closure.BoreOffsetMm, 9);
        // The compiled configuration is closed: the piston already sits at top dead centre.
        Assert.Equal(R + L - BoreY, ir.Joints!.Single(j => j.Name == "PistonInBore").DefaultState, 9);
        Assert.Equal(R + L, Origin(ir.Instances, "Engine.Piston").Y, 9);
        Assert.Equal(R + L, World(ir.Instances, "Engine.Rod", new(0, L, 0)).Y, 9);
    }

    [Fact]
    public void Witness_MatchesAnalyticalSliderCrankEveryDegreeOverTwoTurns()
    {
        var compiled = Compile(File.ReadAllText(Path()));
        Assert.True(compiled.IsSuccess, Evidence(compiled.Diagnostics));
        var ir = compiled.Ir!;
        var mechanism = new SliderCrank(R, L);
        double? previousRod = null;
        for (var degree = 0; degree <= 720; degree++)
        {
            var pose = AssemblyMotion.Evaluate(ir, "Turn", degree / 360d, preserveEndpoint: true);
            Assert.True(pose.IsSuccess, $"{degree}°: {Evidence(pose.Diagnostics)}");
            Assert.Equal(degree, pose.State["Crank"], 9);
            // SliderCrank measures clockwise from +Y; the revolute joint turns counter-clockwise about +Z.
            var expected = mechanism.Evaluate(-degree * Math.PI / 180);
            Assert.True(Math.Abs(pose.State["PistonInBore"] - (expected.PistonPositionMm - BoreY)) <= 1e-9, $"{degree}°: slider");
            // The rod's frame turns with the crank, so its joint angle is the rod's swing less the crank angle.
            var rod = pose.State["RodOnPin"] * Math.PI / 180;
            Assert.True(Math.Abs(rod - (-expected.RodAngleRadians - degree * Math.PI / 180)) <= 1e-9, $"{degree}°: rod");
            if (previousRod is { } last) Assert.True(Math.Abs(pose.State["RodOnPin"] - last) < 5, $"{degree}°: rod coordinate jumped");
            previousRod = pose.State["RodOnPin"];
            var pin = World(pose.Instances, "Engine.Crankshaft", new(0, R, 0));
            Assert.True((pin - new Point3D(expected.CrankPin.X, expected.CrankPin.Y, 0)).Length <= 1e-9, $"{degree}°: crank pin");
            var wrist = World(pose.Instances, "Engine.Rod", new(0, L, 0));
            Assert.True((wrist - Origin(pose.Instances, "Engine.Piston")).Length <= 1e-9, $"{degree}°: wrist pin");
            Assert.True(Math.Abs(wrist.Y - expected.PistonPositionMm) <= 1e-9 && Math.Abs(wrist.X) <= 1e-9, $"{degree}°: piston");
        }
    }

    [Fact]
    public void Evaluate_RejectsWritesToDerivedCoordinates()
    {
        var compiled = Compile(File.ReadAllText(Path()));
        Assert.True(compiled.IsSuccess, Evidence(compiled.Diagnostics));
        var pose = AssemblyKinematics.Evaluate(compiled.Ir!, new Dictionary<string, double> { ["Crank"] = 30, ["PistonInBore"] = -40 });
        Assert.Contains(pose.Diagnostics, d => d.Code == "assembly-closure-derived-write");
    }

    [Theory]
    [InlineData("Closure Loop: SliderCrank", "Closure Loop: FourBar", "assembly-closure-kind-unsupported")]
    [InlineData("    slider: PistonInBore\n", "", "assembly-closure-field-missing")]
    [InlineData("slider: PistonInBore", "slider: Crank", "assembly-closure-joint-family-invalid")]
    [InlineData("rod: RodOnPin", "rod: Missing", "assembly-closure-joint-unresolved")]
    [InlineData("wristPin: Engine.Rod.SmallEnd.Frame", "wristPin: Engine.Piston.Pin.Frame", "assembly-closure-wrist-owner-invalid")]
    [InlineData("DatumFrame Frame = [0,145,0]", "DatumFrame Frame = [0,40,0]", "assembly-closure-does-not-close")]
    [InlineData("Bore { DatumFrame Frame = [0,200,0] x [1,0,0] y [0,0,-1] z [0,1,0]",
        "Bore { DatumFrame Frame = [0,200,0] x [1,0,0] y [0,1,0] z [0,0,1]", "assembly-closure-bore-not-perpendicular")]
    [InlineData("Bore { DatumFrame Frame = [0,200,0]", "Bore { DatumFrame Frame = [0,200,5]", "assembly-closure-out-of-plane")]
    [InlineData("Pin { DatumFrame Frame = [0,44,0] x [1,0,0] y [0,1,0] z [0,0,1]",
        "Pin { DatumFrame Frame = [0,44,0] x [0,1,0] y [0,0,1] z [1,0,0]", "assembly-closure-axes-not-parallel")]
    [InlineData("target: Engine.Crank.angle", "target: Engine.PistonInBore.translation", "assembly-closure-derived-write")]
    [InlineData("b: Engine.Piston.Pin.Frame; }", "b: Engine.Piston.Pin.Frame; state: -40mm; }", "assembly-closure-derived-write")]
    public void Admission_RejectsWithNamedDiagnostic(string find, string replace, string code)
    {
        var text = File.ReadAllText(Path()).ReplaceLineEndings("\n");
        Assert.Contains(find, text);
        var compiled = Compile(text.Replace(find, replace));
        Assert.False(compiled.IsSuccess);
        Assert.Contains(compiled.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void Motion_RejectsTrackInputThatReadsADerivedCoordinate()
    {
        // Track inputs run on time or angle; the rod angle is the derived coordinate an input could read.
        var text = File.ReadAllText(Path()).ReplaceLineEndings("\n").Replace("Motion Turn {", """
            Keyframes<Angle,Angle> Follow {
              interpolation: Linear
              Keyframe Low { at: -180deg; value: 0deg }
              Keyframe High { at: 0deg; value: 90deg }
            }
            Motion Turn {
            """);
        text = System.Text.RegularExpressions.Regex.Replace(text, @"  Track Shaft \{.*?\n  \}\n",
            "  Track Echo { target: Engine.Crank.angle; values: Follow; input: Engine.RodOnPin.angle }\n",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.Contains("Track Echo", text);
        var compiled = Compile(text);
        Assert.Contains(compiled.Diagnostics, d => d.Code == "assembly-closure-derived-read");
    }

    [Fact]
    public void PatternEntries_EachOwnTheirJointsAndClosure()
    {
        var compiled = new AssemblyM0Pipeline().CompileFile(FirmamentCorpusHarness.ResolveFixtureFullPath(TwinFixture));
        Assert.True(compiled.IsSuccess, Evidence(compiled.Diagnostics));
        var ir = compiled.Ir!;
        // A typed joint declared in a Pattern entry is realized there and named by the entry's occurrence path.
        var rod = Assert.Single(ir.Joints!, j => j.Name == "Twin.Cylinders.B.RodOnPin");
        Assert.Equal(MechanicalInterfaceFamily.Revolute, rod.Family);
        Assert.Equal(MechanicalInterfaceFamily.Prismatic, Assert.Single(ir.Joints!, j => j.Name == "Twin.Cylinders.B.Slide").Family);
        Assert.Collection(ir.Closures.OrderBy(c => c.Name, StringComparer.Ordinal),
            a => Assert.Equal(("Twin.Cylinders.A.Loop", "Crank", "Twin.Cylinders.A.RodOnPin", 0d, 0d), (a.Name, a.CrankJoint, a.RodJoint, Math.Round(a.BankDegrees, 9), Math.Round(a.CrankpinPhaseDegrees, 9))),
            b => Assert.Equal(("Twin.Cylinders.B.Loop", "Crank", "Twin.Cylinders.B.RodOnPin", 90d, 0d), (b.Name, b.CrankJoint, b.RodJoint, Math.Round(b.BankDegrees, 9), Math.Round(b.CrankpinPhaseDegrees, 9))));
        var write = AssemblyKinematics.Evaluate(ir, new Dictionary<string, double> { ["Twin.Cylinders.B.Slide"] = 3 });
        Assert.Contains(write.Diagnostics, d => d.Code == "assembly-closure-derived-write");
    }

    [Fact]
    public void PatternEntries_OneCrankDrivesBothBanksEveryDegree()
    {
        var compiled = new AssemblyM0Pipeline().CompileFile(FirmamentCorpusHarness.ResolveFixtureFullPath(TwinFixture));
        Assert.True(compiled.IsSuccess, Evidence(compiled.Diagnostics));
        var mechanism = new SliderCrank(R, L);
        for (var degree = 0; degree <= 720; degree++)
        {
            var pose = AssemblyMotion.Evaluate(compiled.Ir!, "Turn", degree / 360d, preserveEndpoint: true);
            Assert.True(pose.IsSuccess, $"{degree}°: {Evidence(pose.Diagnostics)}");
            foreach (var (entry, bank, z) in new[] { ("A", 0d, -10d), ("B", Math.PI / 2, 10d) })
            {
                var expected = mechanism.Evaluate(-degree * Math.PI / 180, bank);
                var wrist = World(pose.Instances, $"Twin.Cylinders.{entry}.Rod", new(0, L, 0));
                Assert.True((wrist - new Point3D(expected.WristPin.X, expected.WristPin.Y, z)).Length <= 1e-9, $"{degree}° {entry}: wrist pin");
                Assert.True((wrist - Origin(pose.Instances, $"Twin.Cylinders.{entry}.Piston")).Length <= 1e-9, $"{degree}° {entry}: piston pin");
                Assert.True(Math.Abs(pose.State[$"Twin.Cylinders.{entry}.Slide"] - (expected.PistonPositionMm - 200)) <= 1e-9, $"{degree}° {entry}: travel");
                var pin = World(pose.Instances, $"Twin.Cylinders.{entry}.Rod", new(0, 0, 0));
                Assert.True((pin - new Point3D(expected.CrankPin.X, expected.CrankPin.Y, z)).Length <= 1e-9, $"{degree}° {entry}: crank pin");
            }
        }
    }

    private const string TwinFixture = "fixtures/Canonical/AssemblyInterfaces/slider-crank-vtwin.firmament";

    private static string Path() => FirmamentCorpusHarness.ResolveFixtureFullPath(Fixture);

    private static AssemblyCompilationResult Compile(string text)
    {
        var directory = Directory.CreateTempSubdirectory("closure-");
        try
        {
            var file = System.IO.Path.Combine(directory.FullName, "slider-crank-closure.firmament");
            File.WriteAllText(file, text);
            return new AssemblyM0Pipeline().CompileFile(file);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static Point3D World(IEnumerable<AssemblyInstanceIr> instances, string path, Point3D local) =>
        Transform3D.FromRowMajor(instances.Single(i => i.Path.ToString() == path).ResolvedTransform!.Matrix).Apply(local);

    private static Point3D Origin(IEnumerable<AssemblyInstanceIr> instances, string path) => World(instances, path, new(0, 0, 0));

    private static string Evidence(IEnumerable<AssemblyDiagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => d.Code + ": " + d.Message));
}
