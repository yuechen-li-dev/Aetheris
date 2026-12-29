using Aetheris.Interop;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;

namespace Aetheris.CLI;

/// <summary>Project a checked simple spur stage onto a fixed ring and a sun input.</summary>
internal static class PlanetaryExchange
{
    internal static ExchangeJoint[] Plan(AssemblyIr ir, string carrierPath)
    {
        if (ir.Planetary == null) ir = AssemblyPlanetary.WithFixedRing(ir, carrierPath, "Reduction");
        var stage = ir.Planetary!;
        var parts = ir.Instances.Where(x => x.Kind == AssemblyInstanceKind.Part).ToDictionary(x => x.StableId);
        string PathOf(string id) => string.Join(".", parts[id].Path.Segments.Skip(1));
        if (PathOf(stage.Carrier) != carrierPath)
            throw new InvalidDataException($"Use the declared carrier {PathOf(stage.Carrier)}.");
        var instances = ir.Instances.ToDictionary(x => x.StableId);
        Transform3D World(string id) => Transform3D.FromRowMajor(instances[id].ResolvedTransform!.Matrix);
        var basis = World(ir.RootInstanceStableId).Inverse();
        string carrier = stage.Carrier, ring = stage.Ring, sun = stage.Sun;
        var bindings = ir.FrameDependencies.Concat(ir.Joints ?? []).ToDictionary(j => j.ChildOccurrenceId, j => j.ParentOccurrenceId);
        bool Carried(string id)
        {
            var seen = new HashSet<string>();
            while (seen.Add(id) && instances[id].ParentStableId is { } parent)
            {
                if (id == carrier) return true;
                id = bindings.GetValueOrDefault(id, parent);
            }
            return false;
        }

        var exchange = new List<ExchangeJoint>();
        const double angle = 35;
        Add("Sun", ring, sun, World(sun), null);
        // Only one ring mesh is independent. Adding all of them overconstrains the carrier.
        var ratios = stage.Followers.ToDictionary(r => r.Joint);
        foreach (var joint in ir.Joints!.Where(j => ratios.ContainsKey(j.Name)))
        {
            var ratio = ratios[joint.Name];
            bool arm = joint.ChildOccurrenceId == carrier;
            var first = arm ? ring : sun;
            var second = arm ? stage.Planets[0] : joint.ChildOccurrenceId;
            Add(joint.Name[(stage.Name.Length+1)..], joint.ParentOccurrenceId, joint.ChildOccurrenceId, World(arm ? sun : second),
                new("Sun", ratio.Numerator, ratio.Denominator, new(PathOf(first), PathOf(second),
                    arm ? stage.RingTeeth : stage.SunTeeth, stage.PlanetTeeth, arm)));
        }
        foreach (var id in parts.Keys.Except(stage.Planets).Except([ring, sun, carrier]))
        {
            if (!Carried(id)) throw new InvalidDataException($"Attach {PathOf(id)} to the carrier or remove it from this stage.");
            Add($"Rigid{exchange.Count}", carrier, id, World(id), null, true);
        }
        var solved = AssemblyKinematics.Evaluate(ir, new Dictionary<string,double> { [stage.Driver] = angle });
        if (!solved.IsSuccess) throw new InvalidDataException(string.Join(" | ",solved.Diagnostics.Select(d => d.Message)));
        var targets = solved.Instances.Where(x => parts.ContainsKey(x.StableId)).ToDictionary(x => PathOf(x.StableId),
            x => (Transform3D.FromRowMajor(x.ResolvedTransform!.Matrix) * basis).ToRowMajor());
        exchange[0] = exchange[0] with { Delta = angle, Expected = targets };
        return exchange.ToArray();

        void Add(string name, string parent, string child, Transform3D frame, ExchangeRatio? ratio, bool rigid = false)
        {
            exchange.Add(new(name, rigid ? "Fixed" : "Revolute", PathOf(parent), PathOf(child),
                (frame * basis).ToRowMajor(), 0, null, ratio));
        }
    }
}
