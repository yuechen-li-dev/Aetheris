using System.Collections.Immutable;
using System.Numerics;
using Aetheris.Cloth3D;
using Aetheris.Humanoid;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Humanoid;

namespace Aetheris.Kernel.Firmament.Garment;

public sealed record GarmentFitSettings
{
    public int Substeps { get; init; } = 24;
    /// <summary>Longest time the finished garment is given to come to rest.</summary>
    public float SettleSeconds { get; init; } = 5;
    /// <summary>Metres per second. The garment is at rest when 95% of it stays slower than this.</summary>
    public float StillSpeed { get; init; } = .004f;
}

/// <summary>One garment after sewing: a single continuous sheet with no seam gaps to measure.</summary>
public sealed record GarmentFit(CompiledGarment Garment, ClothFabric3D Fabric, ClothFabricMesh3D Mesh,
    IReadOnlyList<Vector3> Positions, IReadOnlyList<int> SheetVertexOfPattern, GarmentFitReport Report)
{
    /// <summary>Skin positions in the finished pose, in millimetres. Empty for a fixed reference surface.</summary>
    public IReadOnlyList<Point3D> BodyPositions { get; init; } = [];
    /// <summary>How the garment looked on the way: after sewing, after hanging, after moving and at rest.</summary>
    public IReadOnlyList<GarmentFitStage> Stages { get; init; } = [];
    /// <summary>Panel index of every triangle.</summary>
    public required IReadOnlyList<int> PanelOfTriangle { get; init; }
}

public sealed record GarmentFitStage(string Name, IReadOnlyList<Vector3> Positions, IReadOnlyList<int> Triangles,
    IReadOnlyList<Point3D> BodyPositions);

/// <summary>What the fitted garment did, in the terms a tailor would check.</summary>
public sealed record GarmentFitReport
{
    public int Vertices { get; init; }
    public int Triangles { get; init; }
    public double SewnSeconds { get; init; }
    public double SettledSeconds { get; init; }
    public bool Still { get; init; }
    public float Speed95 { get; init; }
    /// <summary>Widest seam opening at the moment the seams were closed for good, in millimetres.</summary>
    public float SeamGapBeforeClosingMm { get; init; }
    /// <summary>Strain along the threads: 0.05 means 5% longer than cut.</summary>
    public float ThreadStretch99 { get; init; }
    public float ThreadStretchMaximum { get; init; }
    public float ShearDegrees95 { get; init; }
    public float ShearDegreesMaximum { get; init; }
    /// <summary>Deepest place where cloth lies under the skin, measured over whole triangles.</summary>
    public float SkinThroughMm { get; init; }
    public int SkinThroughTriangles { get; init; }
    /// <summary>Pairs of cloth pieces that pass through one another.</summary>
    public int SelfCrossings { get; init; }
    public int CrossingsWhenSewn { get; init; }

    /// <summary>What still has to be put right, in words. Empty when the garment fits.</summary>
    public IReadOnlyList<string> Problems
    {
        get
        {
            var problems = new List<string>();
            if (SkinThroughMm > 0)
            {
                problems.Add(FormattableString.Invariant($"Skin shows through in {SkinThroughTriangles} places, up to {SkinThroughMm:0.0} mm."));
            }
            if (SelfCrossings > 0)
            {
                problems.Add($"The cloth passes through itself in {SelfCrossings} places.");
            }
            if (SeamGapBeforeClosingMm > 25)
            {
                problems.Add(FormattableString.Invariant($"A seam was still {SeamGapBeforeClosingMm:0} mm open when it was joined; look at the laid-out frame of film.png."));
            }
            if (ThreadStretch99 > .2f)
            {
                problems.Add(FormattableString.Invariant($"One percent of the cloth is stretched beyond {ThreadStretch99 * 100:0}%; it is cut too small somewhere."));
            }
            if (!Still)
            {
                problems.Add("The garment had not come to rest; raise --settle, or it is slipping off.");
            }
            return problems;
        }
    }
}

public static class GarmentFitting
{
    private const float CoarseMesh = .022f;

    /// <summary>The outer skin of a body, in metres.</summary>
    public static ClothTriangleBody3D BodySurface(HumanoidGameplayBody body, IReadOnlyList<Point3D>? posed = null)
    {
        ArgumentNullException.ThrowIfNull(body);
        var positions = (posed ?? body.Surface.Vertices.Select(vertex => vertex.Position).ToArray())
            .Select(point => new Vector3((float)point.X, (float)point.Y, (float)point.Z) * .001f).ToImmutableArray();
        var skin = body.Surface.Components.Where(component => component.Kind == HumanoidComponentKind.OuterSkin)
            .SelectMany(component => component.FaceIndices).Distinct().Order().Select(index => body.Surface.Faces[index]).ToArray();
        if (skin.Length == 0)
        {
            throw new InvalidDataException("garment-body-skin-missing: Body needs its declared OuterSkin component.");
        }
        return new(positions, skin.SelectMany(face => new[] { face.A, face.B, face.C }).ToImmutableArray());
    }

    /// <summary>Sew on the authored fitting pose, then move the body into the pose it is worn in.</summary>
    public static GarmentFit Fit(CompiledGarment garment, HumanoidGameplayBody body,
        GarmentFitSettings? settings = null, Action<string>? progress = null)
    {
        if (garment.Source.Figure is null || garment.Source.Pose is null)
        {
            throw new InvalidOperationException("garment-drape-binding-required: Declare a Drape figure and pose, and supply its body artifact.");
        }
        if (garment.Source.FigureFits.Count > 0)
        {
            string surface = HumanoidFigureFitting.SurfaceHash(body);
            if (garment.Source.FigureFits.Any(fit => fit.Measurements.BodyId != body.Id || fit.Measurements.RestSurfaceHash != surface))
            {
                throw new InvalidOperationException("garment-fit-body-changed: Recompile the pattern for the supplied body before fitting it.");
            }
        }
        if (garment.Source.Pose == "Rest" && garment.Source.Transition is null)
        {
            return Fit(garment, BodySurface(body), settings, progress) with
            {
                BodyPositions = body.Surface.Vertices.Select(vertex => vertex.Position).ToArray(),
            };
        }
        var posing = garment.Source.Posing ?? throw new InvalidOperationException(
            "garment-pose-program-required: Compile the authored pose declarations before draping.");
        var motion = new HumanoidClothMotion(body, posing, garment.Source.Figure, garment.Source.Pose, garment.Source.Transition);
        return Fit(garment, motion.Surface, settings, progress, motion);
    }

    /// <summary>Sew the flat panels around the body without gravity, close the seams into one sheet,
    /// then let the garment hang until it is still.</summary>
    public static GarmentFit Fit(CompiledGarment garment, IClothBodySurface3D body,
        GarmentFitSettings? settings = null, Action<string>? progress = null) => Fit(garment, body, settings, progress, null);

    private static GarmentFit Fit(CompiledGarment garment, IClothBodySurface3D body,
        GarmentFitSettings? settings, Action<string>? progress, HumanoidClothMotion? motion)
    {
        settings ??= new();
        var fabric = garment.Source.Fabric;
        // Sewing and moving are the hard part and need no detail. They are done on a coarse cut; the fine one
        // starts from that result, found again through the flat pattern both share.
        if (garment.Source.MeshSize < CoarseMesh * .85f)
        {
            var rough = GarmentCompiler.Compile(garment.Source with { MeshSize = CoarseMesh });
            return Refine(garment, Fit(rough, body, settings, progress, motion), body, settings, progress);
        }
        var definition = garment.Cut;
        int count = definition.Positions.Length;
        int[] corners = [.. definition.Indices];
        var rest = corners.Select(index => definition.Coordinates[index]).ToArray();
        var seams = garment.Seams.SelectMany(seam => seam.Pairs).ToArray();
        float clearance = MathF.Max(garment.Source.BodyClearance, fabric.Thickness);
        var step = new ClothFabricStep3D { Substeps = settings.Substeps, Body = body, Clearance = clearance };

        var (sheet, joined) = Join(garment);
        var pieces = new ClothFabricSolver3D(new(count, corners, rest), fabric, definition.Placed, null, garment.Stays, sheet);
        int frames = 0;
        const int sewing = 60;
        for (int frame = 0; frame < 5 * sewing / 2; frame++, frames++)
        {
            float progressed = MathF.Min(1, (float)frame / sewing);
            pieces.Step(step with
            {
                Gravity = Vector3.Zero,
                Damping = 12,
                Seams = seams,
                // Contact can wedge two panels before their seam meets. The last part then closes without it,
                // and whatever crossed is let go afterwards until it comes free.
                SelfContact = frame < sewing * 3 / 2,
                SeamCompliance = MathF.Pow(10, -1 - 5 * progressed),
            });
            if (progressed == 1 && Gap(pieces.Positions) < .002f)
            {
                break;
            }
        }
        float gap = Gap(pieces.Positions);
        progress?.Invoke($"sewn in {frames / 60f:0.00} s, widest seam {gap * 1000:0.0} mm");

        var positions = Average(sheet, joined, pieces.Positions);
        var mesh = new ClothFabricMesh3D(positions.Length, corners.Select(index => sheet[index]).ToArray(), rest);
        int crossed = GarmentFitInspection.SelfCrossings(mesh.Triangles, positions);
        progress?.Invoke($"closed into one sheet of {positions.Length} vertices, {crossed} crossings");

        var solver = Sheet(garment, fabric, mesh, sheet, positions);
        var stages = new List<GarmentFitStage> { new("laid out", definition.Placed, corners, motion?.Positions ?? []) };
        void Stage(string name) => stages.Add(new(name, solver.Positions.ToArray(), mesh.Triangles, motion?.Positions ?? []));

        Stage("sewn");
        Untangle(solver, mesh);
        if (motion is { DurationSeconds: > 0 })
        {
            // Hang briefly on the fitting pose, then follow the body. The skin is resampled several times a frame.
            for (int i = 0; i < 24; i++)
            {
                if (i % 4 == 0)
                {
                    Untangle(solver, mesh);
                }
                solver.Step(step with { Gravity = new(0, 0, -9.81f * MathF.Min(1, (i + 1) / 12f)), Damping = 8 });
            }
            Stage("hung");
            const int parts = 6;
            int total = (int)MathF.Ceiling((float)motion.DurationSeconds * 60) * parts;
            for (int part = 1; part <= total; part++)
            {
                if (part % (4 * parts) == 0)
                {
                    Untangle(solver, mesh);
                }
                var before = motion.Positions;
                motion.Sample(motion.DurationSeconds * part / total);
                float travel = 0;
                for (int i = 0; i < before.Count; i++)
                {
                    travel = MathF.Max(travel, (float)(motion.Positions[i] - before[i]).Length * .001f);
                }
                solver.Step(step with { Seconds = 1f / 60 / parts, Substeps = Math.Max(1, settings.Substeps / parts), BodyTravel = MathF.Max(travel, 1e-6f), Damping = 6 });
            }
            Stage("moved");
            progress?.Invoke($"followed the body for {motion.DurationSeconds:0.0} s");
        }
        var (settled, still) = Settle(solver, mesh, step, settings, Stage);
        var final = solver.Positions.ToArray();
        var report = GarmentFitInspection.Measure(mesh, final, body) with
        {
            SewnSeconds = frames / 60d,
            SettledSeconds = settled / 60d,
            Still = still,
            Speed95 = Percentile(solver.Velocities.Select(v => v.Length()), .95f),
            SeamGapBeforeClosingMm = gap * 1000,
            CrossingsWhenSewn = crossed,
        };
        progress?.Invoke($"settled for {settled / 60f:0.0} s" + (report.Still ? "" : ", still moving"));
        return new(garment, fabric, mesh, final, sheet, report) { PanelOfTriangle = PanelOfTriangles(garment), BodyPositions = motion?.Positions ?? [], Stages = stages };

        float Gap(IReadOnlyList<Vector3> x) => seams.Length == 0 ? 0 : seams.Max(pair => Vector3.Distance(x[pair.A], x[pair.B]));
    }

    private static int[] PanelOfTriangles(CompiledGarment garment)
    {
        var panel = new int[garment.Cut.Indices.Length / 3];
        for (int p = 0; p < garment.Panels.Length; p++)
        {
            Array.Fill(panel, p, garment.Panels[p].IndexStart / 3, garment.Panels[p].IndexCount / 3);
        }
        return panel;
    }

    /// <summary>Which vertex of the finished sheet every cut vertex belongs to, once all seams are closed.</summary>
    private static (int[] Sheet, int Count) Join(CompiledGarment garment)
    {
        int[] root = Enumerable.Range(0, garment.Cut.Positions.Length).ToArray();
        foreach (var (a, b) in garment.Seams.SelectMany(seam => seam.Pairs))
        {
            int ra = Root(a), rb = Root(b);
            root[Math.Max(ra, rb)] = Math.Min(ra, rb);
        }
        int[] sheet = new int[root.Length];
        int joined = 0;
        for (int i = 0; i < root.Length; i++)
        {
            sheet[i] = Root(i) == i ? joined++ : sheet[Root(i)];
        }
        return (sheet, joined);

        int Root(int i)
        {
            while (root[i] != i)
            {
                i = root[i] = root[root[i]];
            }
            return i;
        }
    }

    private static Vector3[] Average(int[] sheet, int count, IReadOnlyList<Vector3> cut)
    {
        var sum = new Vector3[count];
        var members = new int[count];
        for (int i = 0; i < sheet.Length; i++)
        {
            sum[sheet[i]] += cut[i];
            members[sheet[i]]++;
        }
        return sum.Select((total, i) => total / members[i]).ToArray();
    }

    private static ClothFabricSolver3D Sheet(CompiledGarment garment, ClothFabric3D fabric, ClothFabricMesh3D mesh, int[] sheet, Vector3[] positions)
    {
        return new(mesh, fabric, positions, null,
            garment.Stays.Select(stay => stay with { A = sheet[stay.A], B = sheet[stay.B] }).Where(stay => stay.A != stay.B).ToArray());
    }

    private static void Untangle(ClothFabricSolver3D solver, ClothFabricMesh3D mesh)
    {
        solver.Release(GarmentFitInspection.Crossings(mesh.Triangles, solver.Positions).SelectMany(crossing => crossing));
    }

    private static (int Frames, bool Still) Settle(ClothFabricSolver3D solver, ClothFabricMesh3D mesh, ClothFabricStep3D step,
        GarmentFitSettings settings, Action<string> stage)
    {
        int quiet = 0, settled = 0;
        int limit = (int)MathF.Ceiling(settings.SettleSeconds * 60);
        while (settled < limit && quiet < 3)
        {
            Untangle(solver, mesh);
            var before = solver.Positions.ToArray();
            for (int i = 0; i < 6 && settled < limit; i++, settled++)
            {
                // Gravity comes in over the first tenth of a second so that a new start is not a drop.
                solver.Step(step with { Gravity = new(0, 0, -9.81f * MathF.Min(1, (settled + 1) / 6f)), Damping = settled < 30 ? 8 : 3 });
            }
            if (settled == 60)
            {
                stage("after 1 s");
            }
            float moved = Percentile(solver.Positions.Select((p, i) => Vector3.Distance(p, before[i]) * 10), .95f);
            quiet = settled > 30 && moved < settings.StillSpeed ? quiet + 1 : 0;
        }
        return (settled, quiet >= 3);
    }

    private static GarmentFit Refine(CompiledGarment garment, GarmentFit rough, IClothBodySurface3D body,
        GarmentFitSettings settings, Action<string>? progress)
    {
        var fine = garment.Cut;
        var coarse = rough.Garment.Cut;
        var cut = new Vector3[fine.Positions.Length];
        for (int p = 0; p < garment.Panels.Length; p++)
        {
            var from = rough.Garment.Panels[p];
            var to = garment.Panels[p];
            Parallel.For(to.VertexStart, to.VertexStart + to.VertexCount, vertex =>
            {
                Vector2 at = fine.Coordinates[vertex];
                float best = float.NegativeInfinity;
                for (int t = from.IndexStart; t < from.IndexStart + from.IndexCount; t += 3)
                {
                    int a = coarse.Indices[t], b = coarse.Indices[t + 1], c = coarse.Indices[t + 2];
                    Vector2 pa = coarse.Coordinates[a], e1 = coarse.Coordinates[b] - pa, e2 = coarse.Coordinates[c] - pa, d = at - pa;
                    float area = e1.X * e2.Y - e1.Y * e2.X;
                    float v = (d.X * e2.Y - d.Y * e2.X) / area, w = (e1.X * d.Y - e1.Y * d.X) / area, u = 1 - v - w;
                    float inside = MathF.Min(u, MathF.Min(v, w));
                    if (inside > best)
                    {
                        // Slightly outside is normal: the two cuts follow a curved edge with different chords.
                        best = inside;
                        cut[vertex] = rough.Positions[rough.SheetVertexOfPattern[a]] * u + rough.Positions[rough.SheetVertexOfPattern[b]] * v
                            + rough.Positions[rough.SheetVertexOfPattern[c]] * w;
                    }
                }
            });
        }
        var (sheet, count) = Join(garment);
        var positions = Average(sheet, count, cut);
        int[] corners = [.. fine.Indices];
        var mesh = new ClothFabricMesh3D(count, corners.Select(index => sheet[index]).ToArray(), corners.Select(index => fine.Coordinates[index]).ToArray());
        var solver = Sheet(garment, rough.Fabric, mesh, sheet, positions);
        var stages = rough.Stages.ToList();
        var step = new ClothFabricStep3D
        {
            // Tension crosses one row of triangles per pass, so finer cloth needs more passes to feel as firm.
            Substeps = Math.Clamp((int)(settings.Substeps * CoarseMesh / garment.Source.MeshSize), settings.Substeps, 2 * settings.Substeps),
            Body = body,
            Clearance = MathF.Max(garment.Source.BodyClearance, rough.Fabric.Thickness),
        };
        progress?.Invoke($"refined to {count} vertices");
        var (settled, still) = Settle(solver, mesh, step, settings, _ => { });
        var final = solver.Positions.ToArray();
        stages.Add(new("refined", final, mesh.Triangles, rough.BodyPositions));
        var report = GarmentFitInspection.Measure(mesh, final, body) with
        {
            SewnSeconds = rough.Report.SewnSeconds,
            SettledSeconds = rough.Report.SettledSeconds + settled / 60d,
            Still = still,
            Speed95 = Percentile(solver.Velocities.Select(v => v.Length()), .95f),
            SeamGapBeforeClosingMm = rough.Report.SeamGapBeforeClosingMm,
            CrossingsWhenSewn = rough.Report.CrossingsWhenSewn,
        };
        progress?.Invoke($"settled for {settled / 60f:0.0} s" + (still ? "" : ", still moving"));
        return new(garment, rough.Fabric, mesh, final, sheet, report)
        {
            PanelOfTriangle = PanelOfTriangles(garment),
            BodyPositions = rough.BodyPositions,
            Stages = stages,
        };
    }

    internal static float Percentile(IEnumerable<float> values, float share)
    {
        var sorted = values.Order().ToArray();
        return sorted.Length == 0 ? 0 : sorted[(int)(share * (sorted.Length - 1))];
    }
}
