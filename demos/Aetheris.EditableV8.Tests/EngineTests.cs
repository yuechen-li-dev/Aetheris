using System.Text.Json;
using Aetheris.EditableV8;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Core.Geometry.Surfaces;
using Aetheris.Kernel.Core.Topology;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Mechanisms;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.EditableV8.Tests;

public sealed class EngineTests
{
    [Fact]
    public void RevisionRebuildsGeometryAndMotionWithoutChangingOccurrenceIdentity()
    {
        var baseline = new EngineAuthor(new()); var revised = new EngineAuthor(new(Stroke: 94));
        var source = baseline.Engine(8); var revision = revised.Engine(8);
        Assert.NotEqual(source.Documents["design.firmament"], revision.Documents["design.firmament"]);
        var a = baseline.Motion(); var b = revised.Motion();
        Assert.Equal(a.Bindings.Select(x => x.Name), b.Bindings.Select(x => x.Name));
        Assert.Equal(3, b.Spec.DeckHeight - a.Spec.DeckHeight);
        Assert.Equal(3, b.Spec.CrankRadius - a.Spec.CrankRadius);
        Assert.NotEqual(a.Spec.CrankcaseFloor, b.Spec.CrankcaseFloor);
        var repeat = new EngineAuthor(new()); Assert.Equal(source.Documents.OrderBy(p => p.Key), repeat.Engine(8).Documents.OrderBy(p => p.Key));
        Assert.Equal(JsonSerializer.Serialize(a), JsonSerializer.Serialize(repeat.Motion()));
        EngineMotion.Validate(a); EngineMotion.Validate(b);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void PhysicalEngineUsesInterfacePlacementAndDimensionalFits()
    {
        var engine = new EngineAuthor(new()); var source = engine.Engine(8);
        var result = new AssemblyM1Pipeline().CompileProject(source.Snapshot);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal(21, result.Ir!.Instances.Count(i => i.Kind == AssemblyInstanceKind.Assembly && i.ParentStableId is not null));
        Assert.Contains(result.Ir.Instances, i => i.Path.ToString() == "EditableV8.Crankshaft.Crankpin1");
        Assert.Contains(result.Ir.Instances, i => i.Path.ToString() == "EditableV8.Cylinders.C1.Cylinder.Piston");
        Assert.Equal(32, EngineMotion.Fits(result.Ir).Count);
        Assert.All(EngineMotion.Fits(result.Ir), fit => Assert.True(fit.Compatible));
        Assert.All(result.Geometry!.Artifact.MateResiduals, residual => Assert.True(residual.Passed));
        var localPlacements = result.Ir.AssemblyDefinitions!.SelectMany(d => d.LocalPlacements).ToArray();
        Assert.NotEmpty(localPlacements);
        Assert.All(localPlacements, p => Assert.True(p.Status is PlacementStatus.Anchored or PlacementStatus.Resolved));
        var export = AssemblyDisplayMeshExporter.Export(result);
        Assert.Equal(engine.Bindings.Count, export.Occurrences.Count(o => o.DefinitionId != null));
        Assert.Equal(export.Occurrences.Count, export.Occurrences.Select(o => o.Id).Distinct().Count());
        Assert.Equal(21, export.Definitions.Count);
        var solved = EngineMotion.BindAssembly(engine.Motion(), result);
        AssertValveRetainerFit(result);
        EngineMotion.ValidateSpringAlignment(solved, result.Ir!);
        Assert.Equal(55, solved.Bindings.Single(b => b.Name == "MainJournal1").Rest[14] - engine.Bindings.Single(b => b.Name == "MainJournal1").Rest[14], 8);
        Assert.All(solved.Bindings, b => Assert.Equal("assembly-instance:" + b.SourcePath, b.OccurrenceId));
        var start = EngineMotion.Sample(solved, result.Ir!, 0); var end = EngineMotion.Sample(solved, result.Ir!, 720);
        foreach (var binding in solved.Bindings.Where(b => b.SpringAxis != null))
            Assert.All(start[binding.OccurrenceId!].Zip(end[binding.OccurrenceId!]), p => Assert.InRange(double.Abs(p.First - p.Second), 0, 1e-10));
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void CompilerPosesEveryPartAsTheAnalyticalLawsDo()
    {
        var engine = new EngineAuthor(new()); var source = engine.Engine(8);
        // Rods and pistons carry no rest data: the compiler derives them from the crank angle.
        Assert.DoesNotContain("pistonY", source.Documents["cylinder-config.firmament"], StringComparison.Ordinal);
        Assert.DoesNotContain("rodX", source.Documents["rest-configurations.firmament"], StringComparison.Ordinal);
        var result = new AssemblyM1Pipeline().CompileProject(source.Snapshot);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var ir = result.Ir!;
        Assert.Equal(8, ir.Closures.Count);
        Assert.All(ir.Closures, closure => Assert.Equal("Crank", closure.CrankJoint));
        Assert.Equal(["EditableV8.Cylinders.C1.RodOnPin", "EditableV8.Cylinders.C1.Cylinder.PistonSlide"], ir.Closures
            .Where(c => c.Name == "EditableV8.Cylinders.C1.Loop").SelectMany(c => c.DerivedJoints));
        var solved = EngineMotion.BindAssembly(engine.Motion(), result);

        // The compiled configuration is the closed pose, and it is where the original implementation placed every part.
        var reference = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "geometry-reference.expected.json")));
        var compiled = ir.Instances.ToDictionary(i => i.Path.ToString(), StringComparer.Ordinal);
        var paths = solved.Bindings.ToDictionary(b => b.Name, b => b.SourcePath!, StringComparer.Ordinal);
        var checkedReference = 0;
        foreach (var binding in reference.RootElement.GetProperty("bindings").EnumerateArray())
        {
            var rest = binding.GetProperty("rest").EnumerateArray().Select(v => v.GetDouble()).ToArray();
            var matrix = compiled[paths[binding.GetProperty("name").GetString()!]].ResolvedTransform!.Matrix;
            Assert.All(rest.Zip(matrix), p => Assert.InRange(double.Abs(p.First - p.Second), 0, 1e-9));
            checkedReference++;
        }
        Assert.Equal(171, checkedReference);

        // Two turns of the engine's own clip, every degree: the crank, both camshafts, each rod, piston stack,
        // valve train and compressed valve spring match the analytical law.
        Assert.Equal(16, ir.Springs.Count);
        var moving = solved.Bindings.Where(b => b.Kind is "Crank" or "Cam" or "Rod" or "Piston" or "Intake" or "Exhaust" or "IntakeSpring" or "ExhaustSpring").ToArray();
        Assert.Equal(16, moving.Count(b => b.Kind.EndsWith("Spring", StringComparison.Ordinal)));
        Assert.Equal(8 * 6, moving.Count(b => b.Kind is "Rod" or "Piston"));
        Assert.Equal(8 * 6, moving.Count(b => b.Kind is "Intake" or "Exhaust"));
        Assert.Equal(2 + 16, moving.Count(b => b.Kind == "Cam"));
        double worst = 0;
        for (var degree = 0; degree <= 720; degree++)
        {
            var posed = EngineMotion.Sample(solved, ir, degree);
            foreach (var binding in moving)
            {
                var expected = AnalyticalPose(solved, binding, degree);
                var actual = posed[binding.OccurrenceId!];
                worst = double.Max(worst, expected.Zip(actual).Max(p => double.Abs(p.First - p.Second)));
            }
        }
        Assert.InRange(worst, 0, 1e-9);
    }

    [Trait("Category", "Slow")]
    [Fact]
    public void ValveStackStageCompilesBothSpringOccurrences()
    {
        var stage = new EngineAuthor(new()).StageA(withValves: true);
        var result = new AssemblyM1Pipeline().CompileProject(stage.Snapshot);
        Assert.True(result.IsSuccess, string.Join("\n", result.Diagnostics.Select(d => d.Message)));

        var springs = result.Ir!.Instances.Where(instance =>
            instance.Path.Segments[^1] is "IntakeSpring1" or "ExhaustSpring1").ToArray();
        Assert.Equal(2, springs.Length);
        var definition = Assert.Single(springs.Select(instance => instance.DefinitionIdentity).Distinct());
        Assert.Contains(definition, result.Geometry!.DefinitionBodies.Keys);
    }

    [Fact]
    public void InvalidDesignFailsBeforeArtifactGeneration()
    {
        Assert.Throws<ArgumentException>(() => new V8Spec(Stroke: double.NaN).Validate());
        Assert.Throws<ArgumentException>(() => new V8Spec(BankAngle: 60).Validate());
        var unsafeDesign = new EngineAuthor(new(Bore: 80, Stroke: 100, RodLength: 135));
        unsafeDesign.Engine(8);
        var failure = Assert.Throws<InvalidOperationException>(() => EngineMotion.Validate(unsafeDesign.Motion()));
        Assert.Contains("engine-sweep-failed", failure.Message);
    }

    /// <summary>The analytical law each rigid part follows, independent of the compiler: the crank and cams turn
    /// clockwise about +Z (cams at half speed), rods and pistons follow SliderCrank, and valve trains drop by their
    /// sin² lift from the cylinder's firing angle. Translations are measured from the compiled rest pose.</summary>
    private static double[] AnalyticalPose(EngineMotionManifest manifest, EngineBinding binding, double degrees)
    {
        var transform = binding.Rest.ToArray();
        var angle = degrees * double.Pi / 180;
        if (binding.Kind is "Crank" or "Cam")
        {
            var turn = binding.Kind == "Cam" ? angle * manifest.CamRatio : angle;
            var s = double.Sin(turn); var c = double.Cos(turn);
            for (var i = 0; i < 12; i += 4)
            {
                transform[i] = c * binding.Rest[i] + s * binding.Rest[i + 1];
                transform[i + 1] = -s * binding.Rest[i] + c * binding.Rest[i + 1];
            }
            if (binding.Kind == "Crank")
            {
                transform[12] = c * binding.Rest[12] + s * binding.Rest[13];
                transform[13] = -s * binding.Rest[12] + c * binding.Rest[13];
            }
            return transform;
        }
        var cylinder = manifest.Cylinders.Single(c => c.Number == binding.Cylinder);
        var mechanism = new SliderCrank(manifest.Spec.CrankRadius, manifest.Spec.RodLength);
        var pose = mechanism.Evaluate(angle, cylinder.BankRadians, cylinder.CrankpinRadians);
        if (binding.Kind == "Rod")
        {
            var s = double.Sin(pose.RodAngleRadians); var c = double.Cos(pose.RodAngleRadians);
            return [c, -s, 0, 0, s, c, 0, 0, 0, 0, 1, 0, pose.CrankPin.X, pose.CrankPin.Y, cylinder.Z, 1];
        }
        double displacement;
        if (binding.Kind == "Piston")
            displacement = pose.PistonPositionMm - mechanism.Evaluate(0, cylinder.BankRadians, cylinder.CrankpinRadians).PistonPositionMm;
        else
        {
            var opening = binding.Kind.StartsWith("Intake", StringComparison.Ordinal) ? manifest.Spec.IntakeOpeningDegrees : manifest.Spec.ExhaustOpeningDegrees;
            double Lift(double at) => PrescribedMotion.ValveLift(at - cylinder.IgnitionDegrees, opening, manifest.Spec.ValveDurationDegrees, manifest.Spec.ValveLift, manifest.CycleDegrees);
            if (binding.Kind.EndsWith("Spring", StringComparison.Ordinal))
            {
                // The coil stays on its seat and compresses along its winding axis to the free height less the lift.
                var datum = binding.SpringAxis!;
                var rest = Transform3D.FromRowMajor(binding.Rest);
                var origin = rest.Apply(new Point3D(datum.LocalOrigin[0], datum.LocalOrigin[1], datum.LocalOrigin[2]));
                var direction = rest.Apply(new Vector3D(datum.LocalDirection[0], datum.LocalDirection[1], datum.LocalDirection[2]));
                direction /= direction.Length;
                var scale = (manifest.Spec.SpringFreeHeight - Lift(degrees)) / (manifest.Spec.SpringFreeHeight - Lift(0));
                for (var i = 0; i < 16; i += 4)
                {
                    var vector = new Vector3D(transform[i], transform[i + 1], transform[i + 2]);
                    var relative = i == 12 ? vector - new Vector3D(origin.X, origin.Y, origin.Z) : vector;
                    vector += direction * ((scale - 1) * relative.Dot(direction));
                    transform[i] = vector.X; transform[i + 1] = vector.Y; transform[i + 2] = vector.Z;
                }
                return transform;
            }
            displacement = -(Lift(degrees) - Lift(0));
        }
        transform[12] += double.Sin(cylinder.BankRadians) * displacement;
        transform[13] += double.Cos(cylinder.BankRadians) * displacement;
        return transform;
    }

    private static void AssertValveRetainerFit(AssemblyM1CompilationResult result)
    {
        var parts = result.Ir!.Instances.Where(instance => instance.Kind == AssemblyInstanceKind.Part).ToArray();
        var retainers = parts.Where(instance => instance.Path.Segments[^1] is "IntakeRetainer" or "ExhaustRetainer").ToArray();
        var stems = parts.Where(instance => instance.Path.Segments[^1] is "IntakeStem" or "ExhaustStem").ToArray();
        Assert.Equal(16, retainers.Length);
        Assert.Equal(retainers.Length, stems.Length);

        var definitions = result.Geometry!.DefinitionBodies;
        var retainer = definitions[Assert.Single(retainers.Select(instance => instance.DefinitionIdentity).Distinct())];
        var stem = definitions[Assert.Single(stems.Select(instance => instance.DefinitionIdentity).Distinct())];

        var stemWall = Assert.Single(stem.Topology.Faces.Select(face => Surface(stem, face.Id).Cylinder)
            .OfType<CylinderSurface>());
        var walls = retainer.Topology.Faces
            .Where(face => Surface(retainer, face.Id).Cylinder.HasValue)
            .ToArray();
        Assert.Equal(2, walls.Length);
        var bore = Assert.Single(walls, face => !retainer.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface);
        var outside = Assert.Single(walls, face => retainer.Bindings.GetFaceBinding(face.Id).Orientation.IsAlignedWithSurface);
        var boreSurface = Surface(retainer, bore.Id).Cylinder!.Value;
        LengthNear(4, stemWall.Radius);
        LengthNear(12, Surface(retainer, outside.Id).Cylinder!.Value.Radius);
        LengthNear(.2, boreSurface.Radius - stemWall.Radius);
        Assert.InRange(double.Hypot(boreSurface.Origin.X, boreSurface.Origin.Y), 0, 1e-8);
        Assert.InRange(double.Hypot(boreSurface.Axis.X, boreSurface.Axis.Y), 0, 1e-8);

        var capStations = retainer.Topology.Faces
            .Where(face => Surface(retainer, face.Id).Plane.HasValue)
            .Select(face =>
            {
                Assert.Equal(2, face.LoopIds.Count);
                return Surface(retainer, face.Id).Plane!.Value.Origin.Z;
            }).Order().ToArray();
        Assert.Collection(capStations, z => LengthNear(-1.5, z), z => LengthNear(1.5, z));

        static SurfaceGeometry Surface(BrepBody body, FaceId face) =>
            body.Geometry.GetSurface(body.Bindings.GetFaceBinding(face).SurfaceGeometryId);

        static void LengthNear(double expected, double measured)
        {
            const double toleranceMm = 1e-8;
            Assert.InRange(measured, expected - toleranceMm, expected + toleranceMm);
        }
    }
}
