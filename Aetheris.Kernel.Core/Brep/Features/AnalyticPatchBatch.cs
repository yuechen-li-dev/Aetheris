using System.Collections.Concurrent;
using Aetheris.Kernel.Core.Execution;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Topology;

namespace Aetheris.Kernel.Core.Brep.Features;

/// <summary>
/// One local edit of a finished solid, split into its proof and its emission. The proof reads the solid and nothing
/// else (its entry, its clearance, the faces it will rewrite); the emission adds the edit's own entities to a shared
/// patch and appends loops to the faces it opens. A step knows the space it may touch, so the steps of a batch can be
/// shown to keep out of each other's way.
/// </summary>
internal abstract class AnalyticPatchStep
{
    /// <summary>A box holding everything the step may add, remove or reach.</summary>
    internal abstract (Point3D Low, Point3D High) Envelope { get; }

    /// <summary>Proves the step on the solid as it stands and returns what the emission needs; throws
    /// <see cref="ArgumentException"/> with the reason when the step does not fit.</summary>
    internal abstract object Prove(BrepBody body, AnalyticPatchBatch.Context context);

    internal abstract void Emit(AnalyticPatchBuilder patch, AnalyticPatchBatch.Faces faces, object proof);

    /// <summary>Whether this step and another keep apart, so that neither's proof can depend on the other's edit.
    /// By default their envelopes must be apart; a step may know a tighter test for its own kind.</summary>
    internal virtual bool KeepsApartFrom(AnalyticPatchStep other) => AnalyticPatchBatch.BoxesApart(Envelope, other.Envelope);

    /// <summary>The refusal for a shell the step's own emission leaves open.</summary>
    internal abstract string OpenShellReason { get; }
}

/// <summary>
/// Applies local edits to a solid in one splice when they are mutually exclusive: every proof runs concurrently against
/// the solid as it stands, the emissions go into one patch in step order, and the shell is built and validated once.
/// Edits that do not keep apart, or a batch that does not close, are applied one at a time instead, each proved on the
/// solid the earlier ones left; the result is then exactly what applying them in order gives, refusals included.
/// </summary>
internal static class AnalyticPatchBatch
{
    private const double Gap = 1e-4;

    /// <summary>State the proofs of one batch share: memoized measurements of the unchanged solid.</summary>
    internal sealed class Context
    {
        public ConcurrentDictionary<(FaceId Face, Vector3D Direction), object> Measurements { get; } = new();
    }

    /// <summary>The faces a batch has rewritten so far: steps that open the same face append their loops to one
    /// rewrite of it.</summary>
    internal sealed class Faces(AnalyticPatchBuilder patch)
    {
        private readonly Dictionary<FaceId, Face> replaced = [];

        public Face Current(Face face) => replaced.GetValueOrDefault(face.Id, face);

        public void AppendLoop(Face face, LoopId loop)
        {
            var current = Current(face);
            replaced[face.Id] = current = current with { LoopIds = [.. current.LoopIds, loop] };
            patch.ReplaceFace(current);
        }
    }

    internal static BrepBody Apply(BrepBody body, IReadOnlyList<AnalyticPatchStep> steps)
    {
        if (steps.Count == 0) return body;
        if (steps.Count == 1) return Splice(body, steps);
        if (!Apart(steps)) return OneAtATime(body, steps);
        try { return Splice(body, steps); }
        catch (ArgumentException) { return OneAtATime(body, steps); }
    }

    private static BrepBody OneAtATime(BrepBody body, IReadOnlyList<AnalyticPatchStep> steps)
    {
        foreach (var step in steps) body = Splice(body, [step]);
        return body;
    }

    private static BrepBody Splice(BrepBody body, IReadOnlyList<AnalyticPatchStep> steps)
    {
        var context = new Context();
        var proofs = KernelParallel.Map(steps, step => step.Prove(body, context));
        var patch = new AnalyticPatchBuilder(body);
        var faces = new Faces(patch);
        for (var i = 0; i < steps.Count; i++) steps[i].Emit(patch, faces, proofs[i]);
        var result = patch.Build();
        if (!BrepBindingValidator.Validate(result, requireAllEdgeAndFaceBindings: true).IsSuccess
            || result.Topology.Coedges.GroupBy(use => use.EdgeId).Any(uses => uses.Count() != 2))
            throw new ArgumentException(steps[^1].OpenShellReason);
        return result;
    }

    private static bool Apart(IReadOnlyList<AnalyticPatchStep> steps)
    {
        for (var i = 0; i < steps.Count; i++)
            for (var j = i + 1; j < steps.Count; j++)
                if (!steps[i].KeepsApartFrom(steps[j]) || !steps[j].KeepsApartFrom(steps[i])) return false;
        return true;
    }

    internal static bool BoxesApart((Point3D Low, Point3D High) a, (Point3D Low, Point3D High) b) =>
        a.Low.X > b.High.X + Gap || b.Low.X > a.High.X + Gap
        || a.Low.Y > b.High.Y + Gap || b.Low.Y > a.High.Y + Gap
        || a.Low.Z > b.High.Z + Gap || b.Low.Z > a.High.Z + Gap;

    internal static (Point3D Low, Point3D High) Box(IEnumerable<Point3D> points, double swell = 0)
    {
        var (lx, ly, lz, hx, hy, hz) = (double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity,
            double.NegativeInfinity, double.NegativeInfinity, double.NegativeInfinity);
        foreach (var p in points)
        {
            lx = double.Min(lx, p.X); ly = double.Min(ly, p.Y); lz = double.Min(lz, p.Z);
            hx = double.Max(hx, p.X); hy = double.Max(hy, p.Y); hz = double.Max(hz, p.Z);
        }
        return (new(lx - swell, ly - swell, lz - swell), new(hx + swell, hy + swell, hz + swell));
    }
}
