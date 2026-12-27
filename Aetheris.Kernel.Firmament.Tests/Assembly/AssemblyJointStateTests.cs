using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.Kernel.Firmament.Tests.Assembly;

/// <summary>A joint's <c>state:</c> is its coordinate in the compiled configuration; its zero stays the authored
/// frame coincidence that motion is measured from.</summary>
[Trait("Suite", "Assembly")]
public sealed class AssemblyJointStateTests
{
    private static string Pair(string family, string state) => $$"""
        Assembly Pair {
          <Assembly Pair>
            <Part Base = Block> Semantic Port { DatumFrame Frame = [0,0,10] x [1,0,0] y [0,1,0] z [0,0,1]; } </Part>
            <Part Child = Block> Semantic Port { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } </Part>
          </Assembly>
          Anchor: Pair.Base.Port;
          Interface<{{family}}> Joint { A: Pair.Base.Port; B: Pair.Child.Port; {{state}} }
        }
        """;

    [Fact]
    public void StatedPrismatic_CompilesDisplacedAndMeasuresMotionFromItsZero()
    {
        var compiled = Compile(Pair("Prismatic", "state: 15mm;"));
        Assert.True(compiled.IsSuccess, Evidence(compiled));
        var joint = Assert.Single(compiled.Ir!.Joints!);
        Assert.Equal(15, joint.DefaultState);
        Assert.Equal(25, Child(compiled.Ir.Instances)[14], 12);
        // State overrides the default; motion is measured from the frame coincidence, not from the stated pose.
        var moved = AssemblyKinematics.Evaluate(compiled.Ir, new Dictionary<string, double> { ["Joint"] = 5 });
        Assert.True(moved.IsSuccess);
        Assert.Equal(15, Child(moved.Instances)[14], 12);
    }

    [Fact]
    public void StatedRevolute_CompilesTurned()
    {
        var compiled = Compile(Pair("Revolute", "state: 90deg;"));
        Assert.True(compiled.IsSuccess, Evidence(compiled));
        var matrix = Child(compiled.Ir!.Instances);
        Assert.Equal(0, matrix[0], 12);
        Assert.Equal(1, matrix[1], 12);
        Assert.Equal(10, matrix[14], 12);
    }

    [Theory]
    [InlineData("Prismatic", "state: 15deg;", "assembly-joint-state-invalid")]
    [InlineData("Revolute", "state: 15mm;", "assembly-joint-state-invalid")]
    [InlineData("Fixed", "state: 15mm;", "assembly-joint-state-invalid")]
    [InlineData("Prismatic", "state: 1mm; state: 2mm;", "assembly-joint-state-invalid")]
    public void InvalidState_Rejects(string family, string state, string code)
    {
        var compiled = Compile(Pair(family, state));
        Assert.False(compiled.IsSuccess);
        Assert.Contains(compiled.Diagnostics, d => d.Code == code);
    }

    [Fact]
    public void StateOnAContractWithoutEndpoints_Rejects()
    {
        var compiled = Compile(Pair("Prismatic", "").Replace("Interface<Prismatic> Joint { A: Pair.Base.Port; B: Pair.Child.Port;  }",
            "Interface<Prismatic> Joint { state: 3mm; }\n  Mate Slide: Joint { A: Pair.Base.Port; B: Pair.Child.Port; }"));
        Assert.Contains(compiled.Diagnostics, d => d.Code == "assembly-interface-statement-unknown");
    }

    [Fact]
    public void PatternEntryJoint_CarriesItsState()
    {
        var compiled = Compile("""
            Record Offset { lift: Length }
            Static offsets: Set<Offset> {
              A => Offset { lift: 2mm }
              B => Offset { lift: 5mm }
            }
            Assembly Rig {
              <Assembly Rig>
                <Part Base = Block> Semantic Port { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } </Part>
                Pattern Sliders over offsets {
                  offset => {
                    <Part Slider = Block> Semantic Port { DatumFrame Frame = [0,0,0] x [1,0,0] y [0,1,0] z [0,0,1]; } </Part>
                    Interface<Prismatic> Lift { a: Rig.Base.Port; b: Slider.Port; state: offset.lift; }
                  }
                }
              </Assembly>
              Anchor: Rig.Base.Port;
            }
            """);
        Assert.True(compiled.IsSuccess, Evidence(compiled));
        Assert.Equal([("Rig.Sliders.A.Lift", 2d), ("Rig.Sliders.B.Lift", 5d)],
            compiled.Ir!.Joints!.Select(j => (j.Name, j.DefaultState)).OrderBy(j => j.Name, StringComparer.Ordinal));
        Assert.Equal(5, compiled.Ir.Instances.Single(i => i.Path.ToString() == "Rig.Sliders.B.Slider").ResolvedTransform!.Matrix[14], 12);
    }

    private static double[] Child(IEnumerable<AssemblyInstanceIr> instances) =>
        instances.Single(i => i.Path.ToString() == "Pair.Child").ResolvedTransform!.Matrix;

    private static AssemblyCompilationResult Compile(string source)
    {
        var directory = Directory.CreateTempSubdirectory("joint-state-");
        try
        {
            var file = Path.Combine(directory.FullName, "joint-state.firmament");
            File.WriteAllText(file, source);
            return new AssemblyM0Pipeline().CompileFile(file);
        }
        finally { directory.Delete(recursive: true); }
    }

    private static string Evidence(AssemblyCompilationResult result) =>
        string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message));
}
