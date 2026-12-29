using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Brep.Queries;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Analysis;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>The witness is an evaluated pose, not an estimate of the time of first impact.
/// A lower bound is published only when the entire clip was covered.</summary>
public sealed record AssemblySweepEvidence(string Motion, int Samples, double? WitnessSeconds,
    double? ClearanceLowerBoundMm, double? UnresolvedFromSeconds, double? UnresolvedToSeconds);

internal static class AssemblyClearanceSweep
{
    private const int SampleLimit = 512;
    internal sealed record Result(AssemblySweepEvidence Evidence, SolidPairMeasurement? Witness, string? Error);

    internal static Result Check(AssemblyIr ir, AssemblyExecutedGeometry geometry, AssemblyInstanceIr a,
        AssemblyInstanceIr b, string motion, double minimum, double tolerance,
        Func<double, BrepBody, BrepBody, SolidPairMeasurement> query)
    {
        int count = 0;
        double? time = null;
        SolidPairMeasurement? witness = null;
        Result Finish(string? error = null, double? lower = null, double? from = null, double? to = null) =>
            new(new(motion, count, time, lower, from, to), witness, error);
        if (ir.Motions.SingleOrDefault(c => c.Name == motion) is not { } clip)
            return Finish($"No Motion named '{motion}'. Use the name of a compiled Motion in the root assembly.");
        if (ir.Closures.Count != 0 || ir.Springs.Any(s => s.SpringOccurrenceId == a.StableId || s.SpringOccurrenceId == b.StableId))
            return Finish("Sweep requires rigid parts without closure-driven motion. Check individual poses for this mechanism.");
        if (clip.Tracks.Any(t => t.Input != null || t.Curve.Period != null ||
            t.Curve.Domain != AssemblyMotionDimension.Time || t.Curve.Interpolation == AssemblyMotionInterpolation.Hold))
            return Finish($"Use continuous Linear or Cosine tracks driven directly by time in '{motion}'. Split jumps into separate clips.");

        // Within a key interval every supported coordinate is monotone, including unwrapped turns.
        var keys = clip.Tracks.SelectMany(t => t.Curve.Keys).Select(k => k.At)
            .Where(t => t > 0 && t < clip.DurationSeconds).Append(0).Append(clip.DurationSeconds).Distinct().Order().ToArray();
        var pending = new Queue<(double From, double To)>(keys.Zip(keys.Skip(1)));
        var instances = ir.Instances.ToDictionary(i => i.StableId);
        var drivers = (ir.Joints ?? []).Concat(ir.FrameDependencies).ToDictionary(j => j.ChildOccurrenceId);
        var first = Chain(a);
        var second = Chain(b);
        // Common ancestors carry the pair rigidly, preserving their separation.
        var left = first.Except(second).ToArray();
        var right = second.Except(first).ToArray();
        var lower = double.PositiveInfinity;
        foreach (var key in keys)
        {
            if (count >= SampleLimit) return Limit(0, clip.DurationSeconds);
            if (Probe(key, out _, out _) is { } stop) return stop;
        }
        while (pending.TryDequeue(out var interval))
        {
            var (lo, hi) = interval;
            var mid = lo + (hi - lo) / 2;
            if (count >= SampleLimit || mid <= lo || mid >= hi) return Limit(lo, hi);
            if (Probe(mid, out var pose, out var sample) is { } stop) return stop;
            var world = pose.Instances.ToDictionary(i => i.StableId, i => i.ResolvedTransform!);
            var travel = Travel(left, a) + Travel(right, b);
            if (!double.IsFinite(travel))
                return Finish("Cannot bound the rotating solid. Check its trim geometry or inspect individual poses.", null, lo, hi);
            var gap = sample.DistanceMm - travel;
            if (travel == 0 || gap > 0 && gap + tolerance >= minimum)
                lower = Math.Min(lower, gap);
            else
            {
                pending.Enqueue((lo, mid));
                pending.Enqueue((mid, hi));
            }

            double Travel(AssemblyJointIr[] chain, AssemblyInstanceIr part)
            {
                double total = 0;
                foreach (var joint in chain)
                {
                    var ratio = ir.Planetary?.Followers.FirstOrDefault(f => f.Joint == joint.Name);
                    var input = ratio == null ? joint.Name : ir.Planetary!.Driver;
                    var track = clip.Tracks.FirstOrDefault(t => t.JointName == input);
                    if (track == null) continue;
                    double TravelAt(double time)
                    {
                        var value = AssemblyMotion.Sample(track.Curve, time);
                        return Math.Abs((ratio?.At(value) ?? value) - pose.State[joint.Name]);
                    }
                    var delta = Math.Max(TravelAt(lo), TravelAt(hi));
                    if (delta == 0) continue;
                    if (joint.Family == MechanicalInterfaceFamily.Prismatic) { total += delta; continue; }
                    // Change joints root first. Each downstream lever arm is still in its
                    // midpoint configuration, merely transported by the upstream rigid moves.
                    var radius = Radius(geometry.DefinitionBodies[part.DefinitionIdentity], part.StableId, joint, world);
                    total += 2 * radius * Math.Sin(Math.Min(180, delta) * (Math.PI / 360));
                }
                return total;
            }
        }
        return Finish(lower: lower);

        Result Limit(double from, double to) => Finish(FormattableString.Invariant(
            $"Could not bound '{motion}' from {from:G12} to {to:G12} s after {count} poses. Split the clip or increase separation near contact."), null, from, to);

        HashSet<AssemblyJointIr> Chain(AssemblyInstanceIr occurrence)
        {
            var chain = new HashSet<AssemblyJointIr>();
            var seen = new HashSet<string>();
            for (string? id = occurrence.StableId; id != null; )
            {
                if (!seen.Add(id)) throw new InvalidDataException("Cyclic pose dependency.");
                if (drivers.TryGetValue(id, out var driver))
                {
                    chain.Add(driver);
                    id = driver.ParentOccurrenceId;
                }
                else id = instances[id].ParentStableId;
            }
            return chain;
        }

        Result? Probe(double t, out AssemblyPoseResult pose, out SolidPairMeasurement sample)
        {
            pose = AssemblyMotion.Evaluate(ir, motion, t, preserveEndpoint: true);
            sample = null!;
            if (!pose.IsSuccess)
                return Finish(string.Join(" | ", pose.Diagnostics.Select(d => d.Message)), null, t, t);
            var placed = pose.Instances;
            BrepBody At(AssemblyInstanceIr part) => FirmasmAssemblyExecutor.TransformBody(
                geometry.DefinitionBodies[part.DefinitionIdentity],
                Transform3D.FromRowMajor(placed.Single(i => i.StableId == part.StableId).ResolvedTransform!.Matrix));
            sample = query(t, At(a), At(b));
            ++count;
            if (witness == null || sample.CommonVolumeMm3 > 0 || sample.DistanceMm < witness.DistanceMm)
            {
                witness = sample;
                time = t;
            }
            return sample.CommonVolumeMm3 > 0 || sample.DistanceMm + tolerance < minimum ? Finish() : null;
        }
    }

    // A convex distance-to-axis function on an enclosing box is bounded by its eight corners.
    private static double Radius(BrepBody body, string id, AssemblyJointIr joint, Dictionary<string, AssemblyTransform> world)
    {
        var box = FirmamentMeasurements.BoundaryExtrema(body, allowConservative: true);
        if (box == null) return double.NaN;
        var transform = Transform3D.FromRowMajor(world[id].Matrix);
        double radius = 0;
        for (int bits = 0; bits < 8; ++bits)
        {
            double Coord(int i) => ((bits & (1 << i)) == 0 ? box.MinimumMm : box.MaximumMm)[i];
            var corner = transform.Apply(new Point3D(Coord(0), Coord(1), Coord(2)));
            var p = AssemblyKinematics.InJointFrame(joint, corner, world);
            radius = Math.Max(radius, Math.Sqrt(p.X * p.X + p.Y * p.Y));
        }
        return radius;
    }
}
