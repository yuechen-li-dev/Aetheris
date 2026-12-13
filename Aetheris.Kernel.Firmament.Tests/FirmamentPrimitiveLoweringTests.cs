using Aetheris.Kernel.Firmament.Lowering;
using Aetheris.Kernel.Firmament.ParsedModel;
using System.Linq;

namespace Aetheris.Kernel.Firmament.Tests;

[Trait("Suite", "Language")]
public sealed class FirmamentPrimitiveLoweringTests
{
    [Fact]
    public void Compile_Lowers_Box_Primitive()
    {
        var result = Compile(
            """
            firmament:
              version: 1

            model:
              name: demo
              units: mm

            ops[1]:
              -
                op: box
                id: base
                size[3]:
                  10
                  20
                  30
            """);

        Assert.True(result.Compilation.IsSuccess);
        var primitive = Assert.Single(result.Compilation.Value.PrimitiveLoweringPlan!.Primitives);
        var parameters = Assert.IsType<FirmamentLoweredBoxParameters>(primitive.Parameters);
        Assert.Equal(0, primitive.OpIndex);
        Assert.Equal("base", primitive.FeatureId);
        Assert.Equal(FirmamentLoweredPrimitiveKind.Box, primitive.Kind);
        Assert.Equal(10, parameters.SizeX);
        Assert.Equal(20, parameters.SizeY);
        Assert.Equal(30, parameters.SizeZ);
    }

    [Fact]
    public void Compile_Lowers_Cylinder_Primitive()
    {
        var result = Compile(
            """
            firmament:
              version: 1

            model:
              name: demo
              units: mm

            ops[1]:
              -
                op: cylinder
                id: hole
                radius: 3.5
                height: 8
            """);

        Assert.True(result.Compilation.IsSuccess);
        var primitive = Assert.Single(result.Compilation.Value.PrimitiveLoweringPlan!.Primitives);
        var parameters = Assert.IsType<FirmamentLoweredCylinderParameters>(primitive.Parameters);
        Assert.Equal("hole", primitive.FeatureId);
        Assert.Equal(3.5, parameters.Radius);
        Assert.Equal(8, parameters.Height);
    }

    [Fact]
    public void Compile_Lowers_Cone_Primitive()
    {
        var result = Compile(
            """
            firmament:
              version: 1

            model:
              name: demo
              units: mm

            ops[1]:
              -
                op: cone
                id: frustum1
                bottom_radius: 8
                top_radius: 3
                height: 20
            """);

        Assert.True(result.Compilation.IsSuccess);
        var primitive = Assert.Single(result.Compilation.Value.PrimitiveLoweringPlan!.Primitives);
        var parameters = Assert.IsType<FirmamentLoweredConeParameters>(primitive.Parameters);
        Assert.Equal("frustum1", primitive.FeatureId);
        Assert.Equal(FirmamentLoweredPrimitiveKind.Cone, primitive.Kind);
        Assert.Equal(8, parameters.BottomRadius);
        Assert.Equal(3, parameters.TopRadius);
        Assert.Equal(20, parameters.Height);
    }

    [Fact]
    public void Compile_Lowers_PointedCone_Primitive_Without_Forking_The_Cone_Surface()
    {
        var result = Compile(
            """
            firmament:
              version: 1

            model:
              name: demo
              units: mm

            ops[1]:
              -
                op: cone
                id: pointed1
                bottom_radius: 8
                top_radius: 0
                height: 20
            """);

        Assert.True(result.Compilation.IsSuccess);
        var primitive = Assert.Single(result.Compilation.Value.PrimitiveLoweringPlan!.Primitives);
        var parameters = Assert.IsType<FirmamentLoweredConeParameters>(primitive.Parameters);
        Assert.Equal("pointed1", primitive.FeatureId);
        Assert.Equal(FirmamentLoweredPrimitiveKind.Cone, primitive.Kind);
        Assert.Equal(8, parameters.BottomRadius);
        Assert.Equal(0, parameters.TopRadius);
        Assert.Equal(20, parameters.Height);
    }

    [Fact]
    public void Compile_Lowers_Sphere_Primitive()
    {
        var result = Compile(
            """
            firmament:
              version: 1

            model:
              name: demo
              units: mm

            ops[1]:
              -
                op: sphere
                id: ball
                radius: 2
            """);

        Assert.True(result.Compilation.IsSuccess);
        var primitive = Assert.Single(result.Compilation.Value.PrimitiveLoweringPlan!.Primitives);
        var parameters = Assert.IsType<FirmamentLoweredSphereParameters>(primitive.Parameters);
        Assert.Equal("ball", primitive.FeatureId);
        Assert.Equal(2, parameters.Radius);
    }

    [Fact]
    public void Compile_Lowers_Torus_Primitive()
    {
        var result = Compile(
            """
            firmament:
              version: 1

            model:
              name: demo
              units: mm

            ops[1]:
              -
                op: torus
                id: donut1
                major_radius: 10
                minor_radius: 3
            """);

        Assert.True(result.Compilation.IsSuccess);
        var primitive = Assert.Single(result.Compilation.Value.PrimitiveLoweringPlan!.Primitives);
        var parameters = Assert.IsType<FirmamentLoweredTorusParameters>(primitive.Parameters);
        Assert.Equal("donut1", primitive.FeatureId);
        Assert.Equal(FirmamentLoweredPrimitiveKind.Torus, primitive.Kind);
        Assert.Equal(10, parameters.MajorRadius);
        Assert.Equal(3, parameters.MinorRadius);
    }

    [Fact]
    public void SemanticPlacement_And_OnOffset_Lower_To_Coherent_Result()
    {
        const string source = """
firmament:
  version: 1

model:
  name: placement_c0_lowering_unification
  units: mm

ops[2]:
  -
    op: box
    id: base
    size[3]:
      20
      20
      10

  -
    op: box
    id: semantic
    size[3]:
      4
      4
      4
    place:
      on_face: base.top_face
      offset[3]:
        1
        2
        3
""";

        var semanticResult = Compile(source);
        Assert.True(semanticResult.Compilation.IsSuccess);
        var semantic = semanticResult.Compilation.Value.PrimitiveLoweringPlan!.Primitives.Single(p => p.FeatureId == "semantic");
        var semanticAnchor = Assert.IsType<FirmamentLoweredPlacementSelectorAnchor>(semantic.Placement!.On);
        Assert.Equal("base.top_face", semanticAnchor.Selector);
        Assert.Equal(new[] { 1d, 2d, 3d }, semantic.Placement.Offset);

        var explicitResult = Compile(source.Replace("on_face", "on", StringComparison.Ordinal));
        Assert.True(explicitResult.Compilation.IsSuccess);
        var explicitPlacement = explicitResult.Compilation.Value.PrimitiveLoweringPlan!.Primitives.Single(p => p.FeatureId == "semantic").Placement!;
        var explicitAnchor = Assert.IsType<FirmamentLoweredPlacementSelectorAnchor>(explicitPlacement.On);
        Assert.Equal("base.top_face", explicitAnchor.Selector);
        Assert.Equal(semantic.Placement.Offset, explicitPlacement.Offset);
        Assert.Equal(semantic.Placement.AroundAxis, explicitPlacement.AroundAxis);
        Assert.Equal(semantic.Placement.RadialOffset, explicitPlacement.RadialOffset);
        Assert.Equal(semantic.Placement.AngleDegrees, explicitPlacement.AngleDegrees);
    }

    [Fact]
    public void Compile_ValidationFailure_Prevents_Lowering()
    {
        var result = Compile(FirmamentCorpusHarness.ReadFixtureText("fixtures/Compatibility/LegacyV1/Corpus/invalid/m1a-invalid-sphere-missing-radius.firmament"));

        Assert.False(result.Compilation.IsSuccess);
    }

    private static FirmamentCompileResult Compile(string source)
    {
        var compiler = new FirmamentCompiler();
        return compiler.Compile(new FirmamentCompileRequest(new FirmamentSourceDocument(source)));
    }
}
