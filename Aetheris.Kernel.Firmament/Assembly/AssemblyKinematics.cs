using Aetheris.Kernel.Core.Math;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>Pure occurrence pose evaluation. State keys are realized Mate names (qualified by occurrence in reusable definitions); values are
/// degrees for Revolute and millimetres for Prismatic. Geometry definitions are reused.</summary>
public static class AssemblyKinematics
{
    internal static bool IsRigidPort(AssemblyInstanceIr occurrence, Aetheris.Semantics.SemanticValue value,
        IReadOnlyList<AssemblyInstanceIr> instances, IReadOnlyList<AssemblyJointIr> joints)
    {
        var owner = occurrence;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (value.TryBinding<AssemblyExposedSemanticBinding>(out var alias))
        {
            if (!seen.Add(value.StableIdentity)) return false;
            var target = AssemblyWorldQuery.ExposedTarget(instances, owner, alias);
            owner = target.Owner; value = target.Value;
        }
        var drivers = joints.DistinctBy(j => j.ChildOccurrenceId).ToDictionary(j => j.ChildOccurrenceId, StringComparer.Ordinal);
        seen.Clear();
        while (owner.StableId != occurrence.StableId)
        {
            if (!seen.Add(owner.StableId)) return false;
            string? parent;
            if (drivers.TryGetValue(owner.StableId, out var joint))
            {
                if (joint.DegreesOfFreedom > 0) return false;
                parent = joint.ParentOccurrenceId;
            }
            else parent = owner.ParentStableId;
            if (parent is null || instances.FirstOrDefault(i => i.StableId == parent) is not { } next) return false;
            owner = next;
        }
        return true;
    }

    internal static IReadOnlyList<AssemblyDiagnostic> ValidateGraph(IReadOnlyList<AssemblyInstanceIr> instances, IReadOnlyList<AssemblyJointIr> joints)
    {
        var diagnostics = new List<AssemblyDiagnostic>();
        foreach (var group in joints.GroupBy(j => j.ChildOccurrenceId).Where(g => g.Count() > 1))
            diagnostics.Add(new("assembly-kinematic-duplicate-child", $"Occurrence '{group.Key}' has multiple pose drivers: {string.Join(", ", group.Select(j => j.Name))}."));
        foreach (var group in joints.GroupBy(j => j.Name).Where(g => g.Count() > 1))
            diagnostics.Add(new("assembly-kinematic-duplicate-name", $"Realized Mate name '{group.Key}' is ambiguous."));
        var drivers = joints.DistinctBy(j => j.ChildOccurrenceId).ToDictionary(j => j.ChildOccurrenceId, StringComparer.Ordinal);
        var dependencies = instances.ToDictionary(i => i.StableId,
            i => drivers.TryGetValue(i.StableId, out var joint) ? joint.ParentOccurrenceId : i.ParentStableId, StringComparer.Ordinal);
        var complete = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in dependencies.Keys)
        {
            var active = new HashSet<string>(StringComparer.Ordinal);
            string? current = id;
            while (current is not null && !complete.Contains(current))
            {
                if (!active.Add(current))
                {
                    diagnostics.Add(new("assembly-kinematic-loop-unsupported", $"Kinematic dependency cycle at occurrence '{current}'."));
                    break;
                }
                if (!dependencies.TryGetValue(current, out var next))
                {
                    diagnostics.Add(new("assembly-kinematic-unresolved-parent", $"Kinematic dependency '{current}' is outside the assembly."));
                    break;
                }
                current = next;
            }
            complete.UnionWith(active);
        }
        return diagnostics;
    }

    public static AssemblyPoseResult Evaluate(AssemblyIr assembly, IReadOnlyDictionary<string, double> state)
    {
        var joints = (assembly.Joints ?? []).Concat(assembly.FrameDependencies).ToArray();
        var diagnostics = ValidateGraph(assembly.Instances, joints).ToList();
        var movable = joints.Where(joint => joint.DegreesOfFreedom == 1)
            .DistinctBy(joint => joint.Name).ToDictionary(joint => joint.Name, StringComparer.Ordinal);
        var derived = assembly.Closures.SelectMany(c => c.DerivedJoints.Select(j => (Joint: j, Closure: c.Name)))
            .GroupBy(p => p.Joint, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Closure, StringComparer.Ordinal);
        foreach (var (name, value) in state)
        {
            if (!movable.ContainsKey(name) || !double.IsFinite(value))
                diagnostics.Add(new("assembly-kinematic-invalid-state", $"State '{name}' must name a movable realized Mate and have a finite value."));
            else if (derived.TryGetValue(name, out var closure))
                diagnostics.Add(new("assembly-closure-derived-write", $"State '{name}' is derived by Closure '{closure}'; write its crank instead."));
        }
        var snapshot = movable.Values.ToDictionary(joint => joint.Name, joint => state.GetValueOrDefault(joint.Name, joint.DefaultState), StringComparer.Ordinal);
        if (diagnostics.Count > 0) return new([], diagnostics, new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(
            state.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal)));

        if (assembly.Planetary is { } stage)
        {
            foreach (var follower in stage.Followers)
            {
                if (state.ContainsKey(follower.Joint))
                    diagnostics.Add(new("assembly-coupling-derived-write", $"'{follower.Joint}' follows the sun. Drive {stage.Driver} instead."));
                var angle = follower.At(snapshot[stage.Driver]);
                if (!double.IsFinite(angle))
                    diagnostics.Add(new("assembly-coupling-invalid-angle", $"The input exceeds the finite range of {follower.Joint}."));
                snapshot[follower.Joint] = angle;
            }
            if (diagnostics.Count != 0) return new([], diagnostics, snapshot);
        }
        var world = Pose(assembly, snapshot, diagnostics);
        if (world is not null && assembly.Closures.Count > 0)
        {
            // Derived coordinates follow from poses that do not depend on them (admission checks the topology),
            // so one pass solves every closure and a second poses the result.
            foreach (var closure in assembly.Closures)
            {
                if (Close(assembly, closure, world, snapshot) is not { } solved)
                {
                    diagnostics.Add(new("assembly-closure-unreachable", $"Closure '{closure.Name}' cannot close at {closure.CrankJoint} = {snapshot[closure.CrankJoint]:G9}: the wrist pin cannot reach the bore."));
                    continue;
                }
                snapshot[closure.RodJoint] = solved.Rod;
                snapshot[closure.SliderJoint] = solved.Slider;
            }
            if (diagnostics.Count == 0) world = Pose(assembly, snapshot, diagnostics);
            if (world is not null && diagnostics.Count == 0)
                foreach (var closure in assembly.Closures)
                {
                    var residual = Residual(assembly, closure, world);
                    if (!(residual <= AssemblyClosureAuthoring.Tolerance))
                        diagnostics.Add(new("assembly-closure-residual", $"Closure '{closure.Name}' leaves the wrist pin {residual:G6} mm from the slider's pin at {closure.CrankJoint} = {snapshot[closure.CrankJoint]:G9}."));
                }
        }
        var deformations = new List<AssemblyDeformationIr>();
        if (world is not null && diagnostics.Count == 0)
            foreach (var spring in assembly.Springs)
                if (AssemblySpringAuthoring.Deform(spring, world, diagnostics) is { } deformation) deformations.Add(deformation);
        var readOnly = new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(snapshot);
        if (world is null || diagnostics.Count > 0) return new([], diagnostics, readOnly);
        return new(assembly.Instances.Select(instance => instance with
        {
            ResolvedTransform = world.GetValueOrDefault(instance.StableId)
        }).ToArray(), diagnostics, readOnly) { Deformations = deformations };
    }

    /// <summary>World transforms of every occurrence for complete joint state; null with diagnostics when the tree cannot be posed.</summary>
    internal static Dictionary<string, AssemblyTransform>? Pose(AssemblyIr assembly, IReadOnlyDictionary<string, double> snapshot, List<AssemblyDiagnostic> diagnostics)
    {
        var joints = (assembly.Joints ?? []).Concat(assembly.FrameDependencies).ToArray();
        var baseline = assembly.Instances.Where(instance => instance.ResolvedTransform is not null)
            .ToDictionary(instance => instance.StableId, instance => instance.ResolvedTransform!, StringComparer.Ordinal);
        var world = new Dictionary<string, AssemblyTransform>(StringComparer.Ordinal);
        var instances = assembly.Instances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
        // Two pose drivers on one occurrence leave it undefined; graph validation names them.
        if (joints.GroupBy(j => j.ChildOccurrenceId, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1) is { } doubled)
        {
            diagnostics.Add(new("assembly-kinematic-duplicate-child", $"Occurrence '{doubled.Key}' has multiple pose drivers: {string.Join(", ", doubled.Select(j => j.Name))}."));
            return null;
        }
        var drivers = joints.ToDictionary(j => j.ChildOccurrenceId, StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var failed = new HashSet<string>(StringComparer.Ordinal);
        var count = diagnostics.Count;
        bool Resolve(string id)
        {
            if (world.ContainsKey(id)) return true;
            if (failed.Contains(id)) return false;
            if (!visiting.Add(id))
            {
                diagnostics.Add(new("assembly-kinematic-loop-unsupported", $"Kinematic dependency cycle at occurrence '{id}'."));
                failed.Add(id); return false;
            }
            try
            {
                if (!instances.TryGetValue(id, out var instance) || !baseline.TryGetValue(id, out var zero))
                {
                    diagnostics.Add(new("assembly-kinematic-unresolved-parent", $"Occurrence '{id}' has no compiled zero pose."));
                    failed.Add(id); return false;
                }
                if (drivers.TryGetValue(id, out var joint))
                {
                    if (!Resolve(joint.ParentOccurrenceId)) { failed.Add(id); return false; }
                    var child = Transform3D.FromRowMajor(joint.ChildLocalFrame.Matrix).Inverse()
                        * Motion(joint.Family, snapshot.GetValueOrDefault(joint.Name, joint.DefaultState))
                        * Transform3D.FromRowMajor(joint.ParentLocalFrame.Matrix)
                        * Transform3D.FromRowMajor(world[joint.ParentOccurrenceId].Matrix);
                    world[id] = new(child.ToRowMajor());
                }
                else if (instance.ParentStableId is { } parent)
                {
                    if (!Resolve(parent)) { failed.Add(id); return false; }
                    var relative = Transform3D.FromRowMajor(zero.Matrix) * Transform3D.FromRowMajor(baseline[parent].Matrix).Inverse();
                    world[id] = new((relative * Transform3D.FromRowMajor(world[parent].Matrix)).ToRowMajor());
                }
                else world[id] = zero;
                return true;
            }
            finally { visiting.Remove(id); }
        }
        // Resolve rigid ancestry and joints together. A joint on a rigid grandchild
        // of a moving parent must read that parent's current pose, never its rest pose.
        foreach (var instance in assembly.Instances) Resolve(instance.StableId);
        return diagnostics.Count > count ? null : world;
    }

    /// <summary>A joint's motion frame in world: the parent-side port, whose Z is the joint axis.</summary>
    internal static (Point3D Origin, Vector3D X, Vector3D Y, Vector3D Z) JointFrame(AssemblyJointIr joint, IReadOnlyDictionary<string, AssemblyTransform> world)
    {
        var frame = Transform3D.FromRowMajor(joint.ParentLocalFrame.Matrix) * Transform3D.FromRowMajor(world[joint.ParentOccurrenceId].Matrix);
        return (frame.Apply(new Point3D(0, 0, 0)), frame.Apply(new Vector3D(1, 0, 0)), frame.Apply(new Vector3D(0, 1, 0)), frame.Apply(new Vector3D(0, 0, 1)));
    }

    /// <summary>A world point in a joint's motion frame (the parent-side port).</summary>
    internal static Point3D InJointFrame(AssemblyJointIr joint, Point3D point, IReadOnlyDictionary<string, AssemblyTransform> world)
    {
        var (origin, x, y, z) = JointFrame(joint, world);
        var v = point - origin;
        return new(v.Dot(x), v.Dot(y), v.Dot(z));
    }

    /// <summary>
    /// Slider travels s at which a point fixed at distance <paramref name="length"/> from <paramref name="pivot"/>, in the plane
    /// normal to <paramref name="axis"/>, lies on the bore line origin + s·direction. Null when the line is out of reach.
    /// </summary>
    internal static (double Plus, double Minus)? SliderRoots(Point3D pivot, double length, Point3D origin, Vector3D direction, Vector3D axis)
    {
        var v = origin - pivot;
        v -= axis * v.Dot(axis);
        var along = v.Dot(direction);
        var discriminant = along * along - (v.Dot(v) - length * length);
        if (!(discriminant >= 0)) return null;
        var root = Math.Sqrt(discriminant);
        return (-along + root, -along - root);
    }

    private static (double Rod, double Slider)? Close(AssemblyIr assembly, AssemblyClosureIr closure, IReadOnlyDictionary<string, AssemblyTransform> world,
        IReadOnlyDictionary<string, double> snapshot)
    {
        var joints = assembly.Joints ?? [];
        var crank = joints.First(j => j.Name == closure.CrankJoint);
        var rod = joints.First(j => j.Name == closure.RodJoint);
        var slider = joints.First(j => j.Name == closure.SliderJoint);
        var pin = JointFrame(rod, world);
        var bore = JointFrame(slider, world);
        if (SliderRoots(pin.Origin, closure.RodLengthMm, bore.Origin, bore.Z, pin.Z) is not { } roots) return null;
        var travel = closure.Branch > 0 ? roots.Plus : roots.Minus;
        // The rod angle that carries its wrist pin onto the slider's pin at that travel.
        var target = InJointFrame(rod, bore.Origin + bore.Z * travel, world);
        var wristInChild = Transform3D.FromRowMajor(rod.ChildLocalFrame.Matrix).Inverse()
            .Apply(new Point3D(closure.WristLocal[0], closure.WristLocal[1], closure.WristLocal[2]));
        var angle = (Math.Atan2(target.Y, target.X) - Math.Atan2(wristInChild.Y, wristInChild.X)) * 180 / Math.PI;
        // The rod's frame turns with the crank while the rod itself only swings, so its joint angle winds
        // against the crank: report the turn nearest that winding, which keeps the coordinate continuous
        // in the crank angle rather than jumping by 360° each revolution.
        var turn = JointFrame(crank, world).Z.Dot(pin.Z) >= 0 ? 1d : -1d;
        var reference = rod.DefaultState - turn * (snapshot.GetValueOrDefault(crank.Name, crank.DefaultState) - crank.DefaultState);
        angle = reference + ((angle - reference) % 360 + 540) % 360 - 180;
        return (angle, travel);
    }

    private static double Residual(AssemblyIr assembly, AssemblyClosureIr closure, IReadOnlyDictionary<string, AssemblyTransform> world)
    {
        var slider = (assembly.Joints ?? []).First(j => j.Name == closure.SliderJoint);
        var wrist = Transform3D.FromRowMajor(world[closure.WristOccurrenceId].Matrix)
            .Apply(new Point3D(closure.WristLocal[0], closure.WristLocal[1], closure.WristLocal[2]));
        // The slider's pin is the origin of its child-side port.
        var pinOrigin = Transform3D.FromRowMajor(slider.ChildLocalFrame.Matrix) * Transform3D.FromRowMajor(world[slider.ChildOccurrenceId].Matrix);
        return (wrist - pinOrigin.Apply(new Point3D(0, 0, 0))).Length;
    }

    internal static Transform3D Motion(MechanicalInterfaceFamily family, double state)
    {
        var angle = family == MechanicalInterfaceFamily.Revolute ? state * Math.PI / 180d : 0;
        var cosine = Math.Cos(angle); var sine = Math.Sin(angle);
        return Transform3D.FromRowMajor([
            cosine, sine, 0, 0, -sine, cosine, 0, 0, 0, 0, 1, 0,
            0, 0, family == MechanicalInterfaceFamily.Prismatic ? state : 0, 1]);
    }
}

public sealed record AssemblyPoseResult(IReadOnlyList<AssemblyInstanceIr> Instances, IReadOnlyList<AssemblyDiagnostic> Diagnostics,
    IReadOnlyDictionary<string, double> State)
{
    public bool IsSuccess => Diagnostics.Count == 0;
    /// <summary>Springs compressed or extended at this pose: non-rigid display matrices, never placement.</summary>
    public IReadOnlyList<AssemblyDeformationIr> Deformations { get; init; } = [];
}
