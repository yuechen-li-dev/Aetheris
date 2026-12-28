using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>An axial Spring keeps its coil on its seat and compresses it under a moving retainer: checked at the
/// compiled configuration, reported as a deformation at every other pose.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblySpringTests
{
    private const string Fixture = "fixtures/Canonical/AssemblyInterfaces/axial-spring.firmament";

    [Fact]
    public void Witness_AdmitsTheCoilFromItsPublishedWinding()
    {
        var compiled = Compile(File.ReadAllText(Path()));
        Assert.True(compiled.IsSuccess, Evidence(compiled.Diagnostics));
        var spring = Assert.Single(compiled.Ir!.Springs);
        Assert.Equal(("Coil", "Axial", 30d, 5d, 2d), (spring.Name, spring.Kind, spring.HeightMm, spring.PitchMm, spring.WireDiameterMm));
        Assert.Equal(12, spring.SolidHeightMm, 12);
    }

    [Fact]
    public void AtAPoseACompressedSpringHasNoBody()
    {
        var compiled = new AssemblyM1Pipeline().Compile(File.ReadAllText(Path()), "axial-spring.firmament");
        var posed = AssemblyM1Pipeline.At(compiled, "Press", .5, out var deformed);
        Assert.True(posed.IsSuccess, Evidence(posed.Diagnostics));
        Assert.Equal(["Press.Spring"], deformed);
        Assert.Equal(compiled.Geometry!.InstanceBodies.Count - 1, posed.Geometry!.InstanceBodies.Count);
        // As compiled it has its full height, and nothing is left out.
        Assert.Equal(compiled.Geometry.InstanceBodies.Count, AssemblyM1Pipeline.At(compiled, "Press", 0, out var none).Geometry!.InstanceBodies.Count);
        Assert.Empty(none);
    }

    [Fact]
    public void Witness_CompressesUnderThePlungerAndStaysSeated()
    {
        var compiled = Compile(File.ReadAllText(Path()));
        Assert.True(compiled.IsSuccess, Evidence(compiled.Diagnostics));
        // The winding origin is the helix axis at the seated end, one coil radius from the wire's start point.
        var spring = Assert.Single(compiled.Ir!.Springs);
        var seated = new Point3D(spring.WindingOrigin[0], spring.WindingOrigin[1], spring.WindingOrigin[2]);
        var top = seated + new Vector3D(spring.WindingAxis[0], spring.WindingAxis[1], spring.WindingAxis[2]) * 30;
        var rigid = compiled.Ir.Instances.Single(i => i.Path.ToString() == "Press.Spring").ResolvedTransform!.Matrix;
        for (var step = 0; step <= 200; step++)
        {
            var pose = AssemblyMotion.Evaluate(compiled.Ir!, "Press", step / 100d, preserveEndpoint: true);
            Assert.True(pose.IsSuccess, $"{step}: {Evidence(pose.Diagnostics)}");
            var stroke = pose.State["Stroke"];
            var deformation = Assert.Single(pose.Deformations);
            Assert.Equal((30 + stroke) / 30, deformation.Scale, 12);
            // A compressed coil is affine, not rigid: apply its row-major matrix directly.
            Point3D Coil(Point3D p) => new(p.X * deformation.Matrix[0] + p.Y * deformation.Matrix[4] + p.Z * deformation.Matrix[8] + deformation.Matrix[12],
                p.X * deformation.Matrix[1] + p.Y * deformation.Matrix[5] + p.Z * deformation.Matrix[9] + deformation.Matrix[13],
                p.X * deformation.Matrix[2] + p.Y * deformation.Matrix[6] + p.Z * deformation.Matrix[10] + deformation.Matrix[14]);
            // The seated end never moves; the free end's wire centreline sits half a wire below the plunger face.
            Assert.True((Coil(seated) - new Point3D(0, 0, 1)).Length <= 1e-9, $"{step}: seat");
            var face = Transform3D.FromRowMajor(pose.Instances.Single(i => i.Path.ToString() == "Press.Plunger").ResolvedTransform!.Matrix).Apply(new Point3D(0, 0, 0));
            Assert.True((Coil(top) - (face - new Vector3D(0, 0, 1))).Length <= 1e-9, $"{step}: free end");
            // The occurrence itself keeps its rigid compiled placement; only its display matrix is compressed.
            Assert.Equal(rigid, pose.Instances.Single(i => i.Path.ToString() == "Press.Spring").ResolvedTransform!.Matrix);
        }
    }

    [Theory]
    [InlineData("Frame = [0mm,0mm,32mm]", "Frame = [0mm,0mm,33mm]", "assembly-spring-unseated")]
    [InlineData("Semantic Face { DatumFrame Frame = [0,0,0]", "Semantic Face { DatumFrame Frame = [1mm,0,0]", "assembly-spring-misaligned")]
    [InlineData("Spring Coil: Axial", "Spring Coil: Torsion", "assembly-spring-kind-unsupported")]
    [InlineData("winding: Press.Spring.Winding", "winding: Press.Base.Seat", "assembly-spring-winding-invalid")]
    [InlineData("winding: Press.Spring.Winding", "winding: Press.Spring.Nowhere", "assembly-spring-winding-unresolved")]
    [InlineData("retainer: Press.Plunger.Face", "retainer: Press.Spring.Mount", "assembly-spring-retainer-invalid")]
    [InlineData("; retainer: Press.Plunger.Face }", " }", "assembly-spring-field-missing")]
    [InlineData("  Spring Coil: Axial { winding: Press.Spring.Winding; retainer: Press.Plunger.Face }\n",
        "  Spring Coil: Axial { winding: Press.Spring.Winding; retainer: Press.Plunger.Face }\n  Spring Twin: Axial { winding: Press.Spring.Winding; retainer: Press.Plunger.Face }\n",
        "assembly-spring-conflict")]
    public void Admission_RejectsWithNamedDiagnostic(string find, string replace, string code)
    {
        var text = File.ReadAllText(Path()).ReplaceLineEndings("\n");
        Assert.Contains(find, text);
        var compiled = Compile(text.Replace(find, replace));
        Assert.False(compiled.IsSuccess);
        Assert.Contains(compiled.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void Motion_RejectsCoilBind()
    {
        // 30 mm of coil with 6 turns of 2 mm wire is solid at 12 mm; a 25 mm stroke would need 5 mm.
        var compiled = Compile(File.ReadAllText(Path()).Replace("value: -12mm", "value: -25mm"));
        Assert.True(compiled.IsSuccess, Evidence(compiled.Diagnostics));
        Assert.True(AssemblyMotion.Evaluate(compiled.Ir!, "Press", 0.25).IsSuccess);
        var bound = AssemblyMotion.Evaluate(compiled.Ir!, "Press", 1);
        Assert.Contains(bound.Diagnostics, d => d.Code == "assembly-spring-coil-bind");
        Assert.Empty(bound.Instances);
    }

    private static string Path() => FirmamentCorpusHarness.ResolveFixtureFullPath(Fixture);

    private static AssemblyCompilationResult Compile(string text)
    {
        var directory = Directory.CreateTempSubdirectory("spring-");
        try
        {
            var file = System.IO.Path.Combine(directory.FullName, "axial-spring.firmament");
            File.WriteAllText(file, text);
            return new AssemblyM0Pipeline().CompileFile(file);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string Evidence(IEnumerable<AssemblyDiagnostic> diagnostics) =>
        string.Join("\n", diagnostics.Select(d => d.Code + ": " + d.Message));
}
