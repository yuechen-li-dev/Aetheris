using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// A slider-crank loop closed declaratively. The crank's coordinate is independent; the rod's angle and the slider's
/// travel are derived from it so that the rod's wrist pin meets the slider's pin. Every quantity is measured from the
/// posed geometry, so an edit to a part moves the mechanism with it.
/// </summary>
/// <param name="WristOccurrenceId">The rod occurrence that owns the wrist pin.</param>
/// <param name="WristLocal">The wrist pin centre in that occurrence's local coordinates, millimetres.</param>
/// <param name="Branch">+1 or -1: which of the two closures along the bore the mechanism keeps.</param>
/// <param name="BankDegrees">The bore's direction in the crank frame at the zero pose, from +Y toward +X, as SliderCrank's bank.</param>
/// <param name="CrankpinPhaseDegrees">The crank throw's direction at the crank's zero, from +Y toward +X, as SliderCrank's phase.</param>
public sealed record AssemblyClosureIr(string Name, string Kind, string CrankJoint, string RodJoint, string SliderJoint,
    string WristOccurrenceId, double[] WristLocal, int Branch,
    double CrankRadiusMm, double RodLengthMm, double BoreOffsetMm, double BankDegrees, double CrankpinPhaseDegrees,
    SemanticSourceSpan? SourceSpan)
{
    public IEnumerable<string> DerivedJoints => [RodJoint, SliderJoint];
}

/// <summary>Admits <c>Closure Name: SliderCrank { crank; rod; slider; wristPin }</c> against the compiled joint tree.</summary>
internal static class AssemblyClosureAuthoring
{
    internal const double Tolerance = 1e-9;
    internal const int CompileSamples = 360;

    internal static IReadOnlyList<AssemblyClosureIr> Bind(AssemblySource source, AssemblyIr assembly, List<AssemblyDiagnostic> diagnostics)
    {
        var declarations = source.MotionSyntax.Where(d => d.Type.Name.Text == "Closure").ToArray();
        if (declarations.Length == 0) return [];
        // A closure solves over a valid joint graph; graph errors are already reported.
        if (diagnostics.Any(d => d.Severity == AssemblyDiagnosticSeverity.Error)) return [];
        var joints = (assembly.Joints ?? []).Where(j => j.DegreesOfFreedom == 1).ToArray();
        var result = new List<AssemblyClosureIr>();
        foreach (var declaration in declarations)
        {
            var span = new SemanticSourceSpan(source.SourceIdentity, declaration.Span.Start, declaration.Span.Length);
            var declared = declaration.Name?.Text ?? "<unnamed>";
            // A Closure inside a Pattern entry is reported by its occurrence path, not its private expansion name.
            var name = source.PatternNames.GetValueOrDefault(declared, declared);
            void Error(string code, string message) => diagnostics.Add(new("assembly-closure-" + code, $"Closure '{name}': {message}") { SourceSpan = span });
            var kind = declaration.Annotation is ReferenceSyntax reference ? reference.Name.Text : null;
            if (declaration.Name is null || declaration.Body is null || kind is null || declaration.Modifiers.Count > 0 || declaration.Clauses.Count > 0
                || declaration.ResultType is not null || declaration.Initializer is not null || declaration.Target is not null
                || declaration.HasParameterList || declaration.Occurrence || declaration.Type.Arguments.Count > 0)
            { Error("header-invalid", "write 'Closure Name: SliderCrank { ... }'."); continue; }
            if (kind != "SliderCrank") { Error("kind-unsupported", $"'{kind}' is not a closure kind; SliderCrank is admitted."); continue; }
            var fieldErrors = new List<string>();
            var fields = new FirmamentSyntaxFields(declaration, fieldErrors);
            string? crankName = fields.Reference("Crank"), rodName = fields.Reference("Rod"), sliderName = fields.Reference("Slider"), wristName = fields.Reference("WristPin");
            fields.Complete(admitAnnotation: true);
            foreach (var message in fieldErrors)
                Error("field-invalid", Aetheris.Kernel.Firmament.FirmamentV2.FirmamentInterop.FirmamentV2DiagnosticAdapter.MessageFor(message));
            if (crankName is null || rodName is null || sliderName is null || wristName is null)
            { Error("field-missing", "crank, rod, slider and wristPin are required."); continue; }

            AssemblyJointIr? Joint(string reference, MechanicalInterfaceFamily family, string role)
            {
                var found = joints.Where(j => j.PublicNames.Contains(reference, StringComparer.Ordinal) || j.Name == reference
                    || j.PublicNames.Any(n => assembly.Name + "." + n == reference)).DistinctBy(j => j.MateStableId).ToArray();
                if (found.Length != 1) { Error("joint-unresolved", $"{role} '{reference}' must name one realized {family} Mate."); return null; }
                if (found[0].Family != family) { Error("joint-family-invalid", $"{role} '{reference}' is {found[0].Family}; a SliderCrank {role} is {family}."); return null; }
                return found[0];
            }
            var crank = Joint(crankName, MechanicalInterfaceFamily.Revolute, "crank");
            var rod = Joint(rodName, MechanicalInterfaceFamily.Revolute, "rod");
            var slider = Joint(sliderName, MechanicalInterfaceFamily.Prismatic, "slider");
            if (crank is null || rod is null || slider is null) continue;
            if (crank.MateStableId == rod.MateStableId) { Error("joint-unresolved", "crank and rod must be different Mates."); continue; }

            // Topology: the crank must carry the rod's pivot, and nothing the closure derives may carry the crank side or the bore.
            var drivers = (assembly.Joints ?? []).Concat(assembly.FrameDependencies).DistinctBy(j => j.ChildOccurrenceId)
                .ToDictionary(j => j.ChildOccurrenceId, StringComparer.Ordinal);
            var parents = assembly.Instances.ToDictionary(i => i.StableId, i => i.ParentStableId, StringComparer.Ordinal);
            IEnumerable<string> Ancestry(string id)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (string? current = id; current is not null && seen.Add(current);)
                {
                    yield return current;
                    current = drivers.TryGetValue(current, out var joint) ? joint.ParentOccurrenceId : parents.GetValueOrDefault(current);
                }
            }
            var pivotCarriers = Ancestry(rod.ParentOccurrenceId).ToHashSet(StringComparer.Ordinal);
            var boreCarriers = Ancestry(slider.ParentOccurrenceId).ToHashSet(StringComparer.Ordinal);
            if (!pivotCarriers.Contains(crank.ChildOccurrenceId))
            { Error("topology-invalid", $"the rod '{rod.Name}' must pivot on the crank's moving side ('{crank.Name}' does not carry it)."); continue; }
            if (boreCarriers.Contains(crank.ChildOccurrenceId))
            { Error("topology-invalid", $"the bore of '{slider.Name}' turns with the crank; it must be carried by the crank's fixed side."); continue; }
            if (new[] { rod.ChildOccurrenceId, slider.ChildOccurrenceId }.Any(id => pivotCarriers.Contains(id) || boreCarriers.Contains(id) || Ancestry(crank.ParentOccurrenceId).Contains(id)))
            { Error("topology-invalid", "the rod or slider carries the crank, its pivot or the bore; the loop must close through them, not hang the mechanism on them."); continue; }

            // The wrist pin: an exact DatumFrame on the rod occurrence.
            if (!AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(wristName), assembly.Instances, out var wrist) || wrist is null)
            { Error("wrist-unresolved", $"wristPin '{wristName}' is not reachable in the Assembly tree."); continue; }
            var owner = OwnerOf(assembly.Instances, AssemblyPath.Parse(wristName));
            var value = wrist.Value;
            var aliases = new HashSet<string>(StringComparer.Ordinal);
            while (owner is not null && value.TryBinding<AssemblyExposedSemanticBinding>(out var alias) && aliases.Add(value.StableIdentity))
                (owner, value) = AssemblyWorldQuery.ExposedTarget(assembly.Instances, owner, alias);
            if (owner is null || !value.TryBinding<ExactDatumFrameBinding>(out var wristFrame))
            { Error("wrist-frame-missing", $"wristPin '{wristName}' must be an exact DatumFrame."); continue; }
            if (owner.StableId != rod.ChildOccurrenceId)
            { Error("wrist-owner-invalid", $"wristPin '{wristName}' belongs to '{owner.Path}', not to the rod '{rod.Name}' moves."); continue; }

            // Measure at the compiled pose with every coordinate at its default.
            var zero = AssemblyKinematics.Pose(assembly, Defaults(assembly), []);
            if (zero is null) { Error("pose-unavailable", "the joint tree has no compiled zero pose."); continue; }
            var crankFrame = AssemblyKinematics.JointFrame(crank, zero);
            var pinFrame = AssemblyKinematics.JointFrame(rod, zero);
            var boreFrame = AssemblyKinematics.JointFrame(slider, zero);
            var rodWorld = Transform3D.FromRowMajor(zero[rod.ChildOccurrenceId].Matrix);
            var wristWorld = rodWorld.Apply(new Point3D(wristFrame.OriginX, wristFrame.OriginY, wristFrame.OriginZ));
            var wristAxis = rodWorld.Apply(new Vector3D(wristFrame.ZAxisX, wristFrame.ZAxisY, wristFrame.ZAxisZ));
            var axis = crankFrame.Z;
            static Vector3D Perp(Vector3D v, Vector3D a) => v - a * v.Dot(a);
            static double Parallel(Vector3D a, Vector3D b) => Cross(a, b).Length;
            if (Parallel(axis, pinFrame.Z) > Tolerance)
            { Error("axes-not-parallel", $"the crankpin axis of '{rod.Name}' is {Degrees(Math.Asin(Math.Min(1, Parallel(axis, pinFrame.Z)))):G6} deg off the crank axis."); continue; }
            if (Parallel(axis, wristAxis) > Tolerance)
            { Error("axes-not-parallel", $"the wrist pin axis is {Degrees(Math.Asin(Math.Min(1, Parallel(axis, wristAxis)))):G6} deg off the crank axis."); continue; }
            if (Math.Abs(boreFrame.Z.Dot(axis)) > Tolerance)
            { Error("bore-not-perpendicular", $"the bore of '{slider.Name}' is {90 - Degrees(Math.Acos(Math.Min(1, Math.Abs(boreFrame.Z.Dot(axis))))):G6} deg off perpendicular to the crank axis."); continue; }
            var height = (wristWorld - boreFrame.Origin).Dot(axis);
            if (Math.Abs(height) > Tolerance)
            { Error("out-of-plane", $"the wrist pin sits {height:G9} mm along the crank axis from the bore's line; they must share a plane."); continue; }

            var crankRadius = Perp(pinFrame.Origin - crankFrame.Origin, axis).Length;
            var wristInPin = AssemblyKinematics.InJointFrame(rod, wristWorld, zero);
            var rodLength = Math.Sqrt(wristInPin.X * wristInPin.X + wristInPin.Y * wristInPin.Y);
            var bore = boreFrame.Z;
            var lateral = Perp(boreFrame.Origin - crankFrame.Origin, axis);
            var offset = Cross(axis, bore).Dot(lateral);
            if (!(rodLength > crankRadius + Math.Abs(offset) + Tolerance))
            { Error("does-not-close", $"rod length {rodLength:G9} mm must exceed crank radius {crankRadius:G9} mm plus bore offset {Math.Abs(offset):G9} mm for the loop to close at every angle."); continue; }
            if (crankRadius <= Tolerance)
            { Error("does-not-close", "the crankpin lies on the crank axis; the crank radius must be positive."); continue; }

            // Both angles follow SliderCrank: measured in the crank frame from +Y toward +X.
            var throwVector = Perp(pinFrame.Origin - crankFrame.Origin, axis);
            var bank = Degrees(Math.Atan2(bore.Dot(crankFrame.X), bore.Dot(crankFrame.Y)));
            var phase = Degrees(Math.Atan2(throwVector.Dot(crankFrame.X), throwVector.Dot(crankFrame.Y)));
            var wristLocal = new[] { wristFrame.OriginX, wristFrame.OriginY, wristFrame.OriginZ };
            // The branch kept is the one nearest the slider's authored position.
            var roots = AssemblyKinematics.SliderRoots(pinFrame.Origin, rodLength, boreFrame.Origin, bore, axis);
            if (roots is null) { Error("does-not-close", "the wrist pin cannot reach the bore at the default crank angle."); continue; }
            var authored = slider.DefaultState;
            var branch = Math.Abs(roots.Value.Plus - authored) <= Math.Abs(roots.Value.Minus - authored) ? 1 : -1;
            result.Add(new(name, kind, crank.Name, rod.Name, slider.Name, owner.StableId, wristLocal, branch,
                crankRadius, rodLength, offset, bank, phase, span));
        }

        // A derived coordinate is solved, never authored: a state on it would be silently overwritten.
        foreach (var closure in result)
            foreach (var joint in (assembly.Joints ?? []).Where(j => closure.DerivedJoints.Contains(j.Name) && j.DefaultState != 0))
                diagnostics.Add(new("assembly-closure-derived-write", $"Mate '{joint.Name}' declares state {joint.DefaultState:G9}, but Closure '{closure.Name}' derives it; drive its crank instead.") { SourceSpan = closure.SourceSpan });
        foreach (var group in result.SelectMany(c => c.DerivedJoints.Select(j => (Joint: j, Closure: c))).GroupBy(p => p.Joint).Where(g => g.Count() > 1))
            diagnostics.Add(new("assembly-closure-conflict", $"Mate '{group.Key}' is derived by more than one closure: {string.Join(", ", group.Select(p => p.Closure.Name))}.") { SourceSpan = group.First().Closure.SourceSpan });
        var derived = result.SelectMany(c => c.DerivedJoints).ToHashSet(StringComparer.Ordinal);
        foreach (var closure in result.Where(c => derived.Contains(c.CrankJoint)))
            diagnostics.Add(new("assembly-closure-conflict", $"Closure '{closure.Name}' takes crank '{closure.CrankJoint}', which another closure derives; a crank must be an independent coordinate.") { SourceSpan = closure.SourceSpan });
        if (diagnostics.Any(d => d.Severity == AssemblyDiagnosticSeverity.Error)) return result;

        // Checked, not assumed: a full turn of every crank closes within tolerance. Each pose solves and
        // checks every closure, so one sweep per crank covers all the loops it drives.
        var closed = assembly with { Closures = result };
        foreach (var group in result.GroupBy(c => c.CrankJoint, StringComparer.Ordinal))
        {
            var crankDefault = (assembly.Joints ?? []).First(j => j.Name == group.Key).DefaultState;
            for (var step = 0; step < CompileSamples; step++)
            {
                var pose = AssemblyKinematics.Evaluate(closed, new Dictionary<string, double> { [group.Key] = crankDefault + step * 360d / CompileSamples });
                if (pose.IsSuccess) continue;
                diagnostics.AddRange(pose.Diagnostics.Select(d => d with { SourceSpan = d.SourceSpan ?? group.First().SourceSpan }));
                break;
            }
        }
        return result;
    }

    internal static Dictionary<string, double> Defaults(AssemblyIr assembly) =>
        (assembly.Joints ?? []).Where(j => j.DegreesOfFreedom == 1).DistinctBy(j => j.Name).ToDictionary(j => j.Name, j => j.DefaultState, StringComparer.Ordinal);

    private static AssemblyInstanceIr? OwnerOf(IReadOnlyList<AssemblyInstanceIr> instances, AssemblyPath path) =>
        instances.Where(x => path.Segments.Count >= x.Path.Segments.Count && path.Segments.Take(x.Path.Segments.Count).SequenceEqual(x.Path.Segments))
            .OrderByDescending(x => x.Path.Segments.Count).FirstOrDefault();

    internal static Vector3D Cross(Vector3D a, Vector3D b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    private static double Degrees(double radians) => radians * 180 / Math.PI;
}
