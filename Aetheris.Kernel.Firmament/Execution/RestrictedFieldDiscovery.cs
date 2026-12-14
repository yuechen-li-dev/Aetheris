using Aetheris.Continuum.Backends.Sdf;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Numerics;

namespace Aetheris.Kernel.Firmament.Execution;

internal readonly record struct RestrictedCandidate(int I, int J, FieldInterval Range);

/// <summary>
/// Possible zero sets of the opposite tape on a normalized source patch.
/// Exclusion is numerical evidence only. Candidate cells include contacts,
/// coincident regions and interval overestimates, even without a sign change.
/// </summary>
internal sealed record RestrictedFieldDiscovery(
    SurfaceRestrictedField Field, ToleranceContext Tolerance, int Depth, int Queries,
    IReadOnlyList<RestrictedCandidate> Candidates, string? DeferredReason)
{
    internal bool Complete => DeferredReason is null;
    internal int Divisions => 1 << Depth;

    internal static RestrictedFieldDiscovery Discover(SurfaceRestrictedField field,
        int depth = 10, int queryBudget = 65536, ToleranceContext? tolerance = null)
    {
        if (depth is < 0 or > 24) throw new ArgumentOutOfRangeException(nameof(depth));
        if (queryBudget < 1) throw new ArgumentOutOfRangeException(nameof(queryBudget));

        var tol = tolerance ?? ToleranceContext.Default;
        var queries = 0;
        // Never expose a partial search as an empty or complete set of branches.
        RestrictedFieldDiscovery Deferred(string reason) => new(field, tol, depth, queries, [], reason);
        if (field.Status != SurfaceRestrictedFieldStatus.Ready ||
            field.Parameterization is not { } patch || field.OppositeTape is not { } tape)
            return Deferred(field.Diagnostics.FirstOrDefault(d => d.StartsWith("opposite-tape-lowering-failed:", StringComparison.Ordinal))
                ?? field.Diagnostics.FirstOrDefault() ?? "restricted-field-not-ready");

        var cells = new List<RestrictedCandidate>();
        var pending = new Stack<(int I, int J, int Level)>();
        pending.Push((0, 0, 0));
        while (pending.TryPop(out var cell))
        {
            if (queries == queryBudget) return Deferred("interval-query-budget-exhausted");
            var (i, j, level) = cell;
            var step = 1d / (1 << level);
            var bounds = patch.Bounds(new(i * step, (i + 1) * step, j * step, (j + 1) * step));
            // Allow for cancellation on translated parts. This is a numerical
            // guard, not a directed-rounding guarantee for the entire tape.
            var scale = double.Max(Magnitude(bounds.Min), Magnitude(bounds.Max));
            if (!double.IsFinite(scale)) return Deferred("invalid-patch-bounds");
            var pad = tol.Relative * double.Max(1, scale);
            var delta = new Vector3D(pad, pad, pad);
            var range = tape.EvaluateInterval(new(bounds.Min - delta, bounds.Max + delta));
            queries++;
            if (!double.IsFinite(range.MinValue) || !double.IsFinite(range.MaxValue) || range.MinValue > range.MaxValue)
                return Deferred("invalid-field-interval");
            if (!range.IsMixed(tol)) continue;
            if (level == depth)
            {
                cells.Add(new(i, j, range));
                continue;
            }
            for (var y = 1; y >= 0; y--)
                for (var x = 1; x >= 0; x--)
                    pending.Push((2 * i + x, 2 * j + y, level + 1));
        }
        return new(field, tol, depth, queries, cells.AsReadOnly(), null);

        static double Magnitude(Point3D p) => double.Max(double.Abs(p.X), double.Max(double.Abs(p.Y), double.Abs(p.Z)));
    }

    // Survivors all share a dyadic depth. Adjacent cells reuse exact corner indices.
    internal RestrictedFieldSampleGrid SampleCandidates()
    {
        if (!Complete) throw new InvalidOperationException(DeferredReason);
        var n = Divisions;
        var samples = new List<RestrictedFieldGridSample>();
        var indices = new Dictionary<(int, int), int>();
        var cells = new List<RestrictedFieldCell>();
        var counts = new int[Enum.GetValues<RestrictedFieldCellClassification>().Length];
        foreach (var (i, j, _) in Candidates)
        {
            int[] corners = [Sample(i, j), Sample(i + 1, j), Sample(i, j + 1), Sample(i + 1, j + 1)];
            var kind = RestrictedFieldGridSampler.ClassifyCell(corners.Select(k => samples[k]).ToArray());
            counts[(int)kind]++;
            cells.Add(new(i, j, (double)i / n, (double)(i + 1) / n, (double)j / n, (double)(j + 1) / n,
                corners, kind, []));
        }

        return new(Field.SourceSurface, n + 1, n + 1, samples, cells,
            new(samples.Count, cells.Count, Count(RestrictedFieldCellClassification.Inside),
                Count(RestrictedFieldCellClassification.Outside), Count(RestrictedFieldCellClassification.Boundary),
                Count(RestrictedFieldCellClassification.Mixed), Count(RestrictedFieldCellClassification.Unknown)),
            ["sparse-interval-candidates", $"interval-queries:{Queries}"]);

        int Count(RestrictedFieldCellClassification kind) => counts[(int)kind];
        int Sample(int i, int j)
        {
            if (indices.TryGetValue((i, j), out var index)) return index;
            index = samples.Count;
            var u = (double)i / n;
            var v = (double)j / n;
            samples.Add(new(i, j, u, v, Field.Evaluate(u, v, Tolerance)));
            indices.Add((i, j), index);
            return index;
        }
    }
}
