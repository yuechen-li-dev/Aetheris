using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>Unwrapped follower rotation relative to its parent, per turn of the sun.</summary>
public sealed record AssemblyGearRatioIr(string Joint, int Numerator, int Denominator)
{
    public double At(double input) => input * Numerator / Denominator;
}

public sealed record AssemblyPlanetaryIr(string Name, string Sun, string Ring, string Carrier, IReadOnlyList<string> Planets,
    int SunTeeth, int RingTeeth, int PlanetTeeth, string Driver, IReadOnlyList<AssemblyGearRatioIr> Followers,
    SemanticSourceSpan? SourceSpan);

public static class AssemblyPlanetary
{
    internal static AssemblyIr Bind(AssemblySource source, AssemblyIr ir, List<AssemblyDiagnostic> diagnostics)
    {
        if (diagnostics.Any(d => d.Severity == AssemblyDiagnosticSeverity.Error)) return ir;
        foreach (var d in source.MotionSyntax.Where(d => d.Type.Name.Text == "Coupling"))
        {
            var span = new SemanticSourceSpan(source.SourceIdentity, d.Span.Start, d.Span.Length);
            void Error(string message) => diagnostics.Add(new("assembly-coupling-invalid", message) { SourceSpan = span });
            if (d.Name == null || d.Body == null || d.Annotation is not ReferenceSyntax { Name.Text: "Planetary" }
                || d.Modifiers.Count != 0 || d.Clauses.Count != 0 || d.ResultType != null || d.Initializer != null
                || d.Target != null || d.HasParameterList || d.Occurrence || d.Type.Arguments.Count != 0)
            {
                Error("Write Coupling Name: Planetary { sun: ...; ring: ...; carrier: ...; fixed: Ring }.");
                continue;
            }
            var errors = new List<string>();
            var fields = new FirmamentSyntaxFields(d, errors);
            string? sun = fields.Reference("Sun"), ring = fields.Reference("Ring"), arm = fields.Reference("Carrier");
            var grounded = fields.Reference("Fixed");
            fields.Complete(admitAnnotation: true);
            foreach (var message in errors) Error(FirmamentV2.FirmamentInterop.FirmamentV2DiagnosticAdapter.MessageFor(message));
            if (errors.Count > 0) continue;
            if (sun == null || ring == null || arm == null || grounded != "Ring")
            {
                Error("Name the sun, ring and carrier occurrences and set fixed: Ring. Only fixed-ring stages are supported.");
                continue;
            }
            string Relative(string path) => path.StartsWith(ir.Name + ".", StringComparison.Ordinal)
                ? path[(ir.Name.Length + 1)..] : path;
            try
            {
                var bound = WithFixedRing(ir, Relative(arm), d.Name.Text);
                var stage = bound.Planetary!;
                string PathOf(string id) => string.Join(".", ir.Instances.Single(x => x.StableId == id).Path.Segments.Skip(1));
                if (PathOf(stage.Sun) != Relative(sun) || PathOf(stage.Ring) != Relative(ring))
                    Error("Name the common external input gear as sun and the internal gear as ring. Use part occurrence paths.");
                else ir = bound with { Planetary = stage with { SourceSpan = span } };
            }
            catch (InvalidDataException ex) { Error(ex.Message); }
        }
        return ir;
    }

    /// <summary>Use a root-relative carrier path. Derive the sun and planets from checked Gear engagements.</summary>
    public static AssemblyIr WithFixedRing(AssemblyIr ir, string carrierPath, string name)
    {
        if (ir.Planetary != null) throw new InvalidDataException("Declare one planetary stage per assembly.");
        var parts = ir.Instances.Where(x => x.Kind == AssemblyInstanceKind.Part).ToDictionary(x => x.StableId);
        string PathOf(string id) => string.Join(".", parts[id].Path.Segments.Skip(1));
        string carrier = parts.Keys.SingleOrDefault(id => PathOf(id) == carrierPath)
            ?? throw new InvalidDataException("Choose a carrier part relative to the root: " + string.Join(", ", parts.Keys.Select(PathOf)));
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

        // Willis: S(ωs−ωc) = −R(ωr−ωc). The planet spins −R/P times
        // the carrier travel relative to its moving spindle.
        var joints = new List<AssemblyJointIr>();
        var ratios = new List<AssemblyGearRatioIr>();
        var driver = Add("Sun", ring, sun, axis);
        ratios.Add(new(Add("Carrier", ring, carrier, axis), s, checked(s+r)));
        for (int i = 0; i < planets.Length; i++)
        {
            var id = planets[i];
            ratios.Add(new(Add($"Planet{i+1}", carrier, id, World(id)), checked(-r*s), checked((s+r)*p)));
        }

        // Keep the authored zero pose and all other dependencies, including station pins.
        var shafts = joints.Select(j => j.ChildOccurrenceId).ToHashSet(StringComparer.Ordinal);
        var frames = ir.FrameDependencies.Where(j => !shafts.Contains(j.ChildOccurrenceId)).ToArray();
        var all = (ir.Joints ?? []).Concat(joints).ToArray();
        var issues = AssemblyKinematics.ValidateGraph(ir.Instances, all.Concat(frames).ToArray());
        if (issues.Count > 0) throw new InvalidDataException(string.Join(" ", issues.Select(d => d.Message)));
        return ir with { Joints = all, FrameDependencies = frames,
            Planetary = new(name, sun, ring, carrier, planets, s, r, p, driver, ratios, null) };

        string Add(string role, string parent, string child, Transform3D frame)
        {
            var key = $"{name}.{role}";
            AssemblyTransform Local(string id) => new((frame * World(id).Inverse()).ToRowMajor());
            joints.Add(new($"coupling:{key}", key, MechanicalInterfaceFamily.Revolute, parent, child, parent, child,
                Local(parent), Local(child), 1) { PublicNames = [key] });
            return key;
        }
    }
}
