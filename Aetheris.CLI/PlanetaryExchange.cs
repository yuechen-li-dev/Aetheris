using Aetheris.Interop;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Assembly;
using Aetheris.Kernel.Firmament.FirmamentV2;

namespace Aetheris.CLI;

/// <summary>Project a checked simple spur stage onto a fixed ring and a sun input.</summary>
internal static class PlanetaryExchange
{
    internal static ExchangeJoint[] Plan(AssemblyIr ir, string carrierPath)
    {
        var parts = ir.Instances.Where(x => x.Kind == AssemblyInstanceKind.Part).ToDictionary(x => x.StableId);
        string PathOf(string id) => string.Join(".", parts[id].Path.Segments.Skip(1));
        string carrier = parts.Keys.SingleOrDefault(id => PathOf(id) == carrierPath)
            ?? throw new ArgumentException("Choose a carrier part relative to the root: " + string.Join(", ", parts.Keys.Select(PathOf)));
        var meshes = ir.Mates.Select(m => m.GearResult).OfType<GearInterfaceResultIr>().ToArray();
        if (meshes.Length == 0 || meshes.Any(m => m.CompatibilityStatus != "compatible" || m.Engagement?.Status != "aligned"))
            throw new InvalidDataException("Require aligned Gear interfaces with EngagementPhase on both meshes of every planet.");
        if (ir.Closures.Count != 0 || ir.Springs.Count != 0 || ir.Joints?.Any(j => j.DegreesOfFreedom != 0) == true)
            throw new InvalidDataException("Use a static stage without other motion drivers or closures.");
        var gears = meshes.SelectMany(m => new[] { m.A, m.B }).DistinctBy(g => g.OccurrenceIdentity).ToArray();
        if (gears.Any(g => g.Teeth is not > 0 || g.Family is not (GearFamily.SpurGear or GearFamily.InternalSpurGear)
            || !parts.ContainsKey(g.OccurrenceIdentity) || g.OccurrenceIdentity == carrier))
            throw new InvalidDataException("Choose a separate carrier and cylindrical spur gears with declared tooth counts.");
        if (gears.Where(g => g.Family == GearFamily.InternalSpurGear).ToArray() is not [var annulus])
            throw new InvalidDataException("A simple stage requires one internal ring.");
        string ring = annulus.OccurrenceIdentity;
        string[] Neighbors(string id) => meshes.Where(m => m.A.OccurrenceIdentity == id || m.B.OccurrenceIdentity == id)
            .Select(m => m.A.OccurrenceIdentity == id ? m.B.OccurrenceIdentity : m.A.OccurrenceIdentity).ToArray();
        var planets = Neighbors(ring).Order(StringComparer.Ordinal).ToArray();
        if (planets.Length == 0 || planets.Distinct().Count() != planets.Length || meshes.Length != 2 * planets.Length ||
            gears.Where(g => g.OccurrenceIdentity != ring && !planets.Contains(g.OccurrenceIdentity)).ToArray() is not [var input] ||
            planets.Any(p => !Neighbors(p).Order().SequenceEqual(new[]{ring,input.OccurrenceIdentity}.Order())))
            throw new InvalidDataException("Each planet must mesh once with the same sun and once with the fixed internal ring.");
        string sun = input.OccurrenceIdentity;
        var instances = ir.Instances.ToDictionary(x => x.StableId);
        Transform3D World(string id) => Transform3D.FromRowMajor(instances[id].ResolvedTransform!.Matrix);
        var basis = World(ir.RootInstanceStableId).Inverse();
        var axis = World(sun);
        var inverse = axis.Inverse();
        int s = input.Teeth!.Value, r = annulus.Teeth!.Value;
        int p = gears.Single(g => g.OccurrenceIdentity == planets[0]).Teeth!.Value;
        foreach (var gear in gears)
        {
            var id = gear.OccurrenceIdentity;
            var m = (World(id) * inverse).ToRowMajor();
            if (Math.Abs(m[10]-1) > 1e-10 || id == ring && Math.Sqrt(m[12]*m[12]+m[13]*m[13]) > 1e-6 ||
                planets.Contains(id) && s + 2 * gear.Teeth != r)
                throw new InvalidDataException("Require coaxial sun and ring, consistently directed axes and ring teeth = sun + 2 × planet.");
        }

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

        // Willis: S(ωs−ωc) = −R(ωr−ωc). At a fixed ring, a planet
        // spins by −R/P times carrier travel relative to the carrier.
        var joints = new List<AssemblyJointIr>();
        var exchange = new List<ExchangeJoint>();
        var state = new Dictionary<string,double>();
        const double angle = 35;
        Add("Sun", ring, sun, axis, null);
        // Only one ring mesh is independent. Adding all of them overconstrains the carrier.
        Add("Carrier", ring, carrier, axis, new("Sun", s, checked(s+r),
            new(PathOf(ring), PathOf(planets[0]), r, p, true)));
        for (int i = 0; i < planets.Length; i++)
        {
            var id = planets[i];
            Add($"Planet{i+1}", carrier, id, World(id), new("Sun", checked(-r*s), checked((s+r)*p),
                new(PathOf(sun), PathOf(id), s, p, false)));
        }
        foreach (var id in parts.Keys.Except(gears.Select(g => g.OccurrenceIdentity)).Where(id => id != carrier))
        {
            if (!Carried(id)) throw new InvalidDataException($"Attach {PathOf(id)} to the carrier or remove it from this stage.");
            Add($"Rigid{exchange.Count}", carrier, id, World(id), null, true);
        }
        var projected = ir with { Joints = joints, FrameDependencies = [] };
        var solved = AssemblyKinematics.Evaluate(projected, state);
        if (!solved.IsSuccess) throw new InvalidDataException(string.Join(" | ",solved.Diagnostics.Select(d => d.Message)));
        var targets = solved.Instances.Where(x => parts.ContainsKey(x.StableId)).ToDictionary(x => PathOf(x.StableId),
            x => (Transform3D.FromRowMajor(x.ResolvedTransform!.Matrix) * basis).ToRowMajor());
        exchange[0] = exchange[0] with { Delta = angle, Expected = targets };
        return exchange.ToArray();

        void Add(string name, string parent, string child, Transform3D frame, ExchangeRatio? ratio, bool rigid = false)
        {
            var family = rigid ? MechanicalInterfaceFamily.Fixed : MechanicalInterfaceFamily.Revolute;
            AssemblyTransform Local(string id) => new((frame * World(id).Inverse()).ToRowMajor());
            joints.Add(new(name, name, family, parent, child, parent, child, Local(parent), Local(child), rigid ? 0 : 1));
            exchange.Add(new(name, family.ToString(), PathOf(parent), PathOf(child), (frame * basis).ToRowMajor(), 0, null, ratio));
            if (!rigid) state[name] = ratio == null ? angle : angle * ratio.Relative / ratio.Denominator;
        }
    }
}
