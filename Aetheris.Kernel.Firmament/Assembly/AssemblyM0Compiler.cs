using System.Diagnostics;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Core.Geometry;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed class AssemblyM0Compiler
{
    public const string MissingRole = "assembly-mate-missing-role";
    public const string DuplicateRole = "assembly-mate-duplicate-role";
    public const string CapabilityMismatch = "assembly-role-capability-mismatch";
    public const string InvalidParticipant = "assembly-mate-invalid-participant";
    public const string OutsideScope = "assembly-participant-outside-scope";
    public const string IncompatibleDimensions = "assembly-interface-incompatible-dimensions";
    public const string Underconstrained = "assembly-placement-underconstrained";
    public const string Overconstrained = "assembly-placement-overconstrained";
    public const string UnresolvedTransform = "assembly-placement-unresolved";
    public const string TolerancePathMissing = "assembly-tolerance-path-missing";
    public const string TolerancePathAmbiguous = "assembly-tolerance-path-ambiguous";
    public const string ToleranceAssertionFailure = "assembly-tolerance-assertion-failure";

    public AssemblyCompilationResult Compile(AssemblySource source, double parseMilliseconds = 0)
    {
        var total = Stopwatch.StartNew();
        var diagnostics = new List<AssemblyDiagnostic>();
        var bindWatch = Stopwatch.StartNew();
        var instances = BindInstances(source, diagnostics);
        // Resolve retained relations against the expanded tree. Lower publishes generated
        // frames into the same path index before any top-level mates are bound.
        var byPath = instances.ToDictionary(x => x.Path.ToString(), StringComparer.Ordinal);
        var retainedJoints = InstantiateRelations(source.Root, byPath).ToArray();
        var retainedFrames = InstantiateRelations(source.Root, byPath, frameDependencies: true).ToArray();
        var retainedRelations = retainedJoints.Concat(retainedFrames).ToArray();
        (source, instances) = AssemblyFrameAuthoring.Lower(source, instances, byPath, diagnostics, retainedRelations);
        var bySemanticRoot = instances.ToDictionary(i => i.SemanticRoot.StableIdentity, StringComparer.Ordinal);
        var interfaces = source.Interfaces.ToDictionary(x => x.StableId, StringComparer.Ordinal);
        bindWatch.Stop();

        var mateWatch = Stopwatch.StartNew();
        var mates = BindMates(source, source.Interfaces.ToDictionary(i => i.Name, StringComparer.Ordinal), byPath, diagnostics);
        mates = ValidateInterfaceRequirements(mates, interfaces, byPath, diagnostics);
        var panelMateEvidence = ValidatePanelEdgeMates(mates, interfaces, instances, diagnostics);
        mateWatch.Stop();

        var placementWatch = Stopwatch.StartNew();
        var constraints = LowerConstraints(mates, interfaces, instances, diagnostics);
        mates = mates.Select(m => m with { ConstraintIds = constraints.Where(c => c.MateStableId == m.StableId).Select(c => c.StableId).ToArray() }).ToArray();
        var placements = ResolvePlacements(source, instances, bySemanticRoot, mates, interfaces, constraints, diagnostics);
        var transforms = placements.ToDictionary(p => p.InstanceStableId, p => p.Transform, StringComparer.Ordinal);
        instances = instances.Select(instance => instance with { ResolvedTransform = transforms[instance.StableId] }).ToArray();
        foreach (var instance in instances) bySemanticRoot[instance.SemanticRoot.StableIdentity] = instance;
        mates = ValidateGearInterfaces(mates, interfaces, instances, bySemanticRoot, diagnostics);
        var joints = BindJoints(source.Anchor, mates, interfaces, instances, bySemanticRoot, constraints, diagnostics, retainedRelations)
            .Concat(retainedJoints).ToArray();
        var channels = BindPublicJointChannels(source.ExposedMates, joints, source.Root.Name, diagnostics);
        joints = joints.Select(j => j with { PublicNames = j.PublicNames.Concat(channels.Where(c => c.Value == j.MateStableId).Select(c => c.Key)).Distinct(StringComparer.Ordinal).ToArray() }).ToArray();
        // A Pattern entry's joint is named by its occurrence path, as a nested Subassembly's realized Mate is; the
        // private expansion name stays resolvable so the entry's own references (a Closure's fields) still bind.
        joints = ApplyStates(source.Mates, joints, diagnostics);
        joints = joints.Select(j => source.PatternNames.TryGetValue(j.Name, out var path)
            ? j with { Name = path, PublicNames = [path, .. j.PublicNames] } : j).ToArray();
        var frameDependencies = BindFrameDependencies(mates, interfaces, instances, bySemanticRoot, constraints).Concat(retainedFrames).ToArray();
        diagnostics.AddRange(AssemblyKinematics.ValidateGraph(instances, joints.Concat(frameDependencies).ToArray()));
        placementWatch.Stop();

        var graphWatch = Stopwatch.StartNew();
        var relations = BindDimensionalRelations(source, instances, diagnostics)
            .Concat(LowerAssemblyDefinitionRelations(source, instances))
            .Concat(LowerInterfaceDimensionalRelations(mates, interfaces, instances, diagnostics))
            .OrderBy(relation => relation.StableId, StringComparer.Ordinal).ToArray();
        graphWatch.Stop();

        var toleranceWatch = Stopwatch.StartNew();
        var fits = AnalyzeFits(mates, interfaces, instances, diagnostics);
        var stackups = AnalyzeStackups(source, relations, instances, diagnostics);
        toleranceWatch.Stop();
        total.Stop();

        var perf = new AssemblyPerformanceIr(parseMilliseconds, bindWatch.Elapsed.TotalMilliseconds,
            mateWatch.Elapsed.TotalMilliseconds, placementWatch.Elapsed.TotalMilliseconds,
            graphWatch.Elapsed.TotalMilliseconds, toleranceWatch.Elapsed.TotalMilliseconds);
        var assemblyDefinitions = source.Root.Flatten().Select(member => member.SolvedAssemblyDefinition).Where(definition => definition is not null)
            .Cast<AssemblyDefinitionIr>().DistinctBy(definition => definition.StableId).OrderBy(definition => definition.StableId, StringComparer.Ordinal).ToArray();
        var datums = instances.SelectMany(instance => Flatten([instance.SemanticRoot])
                .Where(value => value.Type.Name == "AssemblyDatumFrame" && value.TryBinding<ExactDatumFrameBinding>(out _))
                .Select(value => new AssemblyDatumIr(value.StableIdentity, SemanticPath(instance, value), "DatumFrame",
                    value.TryBinding<ExactDatumFrameBinding>(out var frame) ? frame.FrameStableId : value.StableIdentity)))
            .OrderBy(datum => datum.SemanticPath, StringComparer.Ordinal).ToArray();
        var datumSolutions = mates.SelectMany(mate => constraints.Where(constraint => constraint.MateStableId == mate.StableId && constraint.Kind == PlacementConstraintKind.FrameCoincident)
                .Select(constraint => new DatumMateSolutionIr(mate.StableId, constraint.FirstSemanticValueId, constraint.SecondSemanticValueId,
                    constraint.Orientation, 6, placements.Any(placement => placement.ConstraintIds.Contains(constraint.StableId) && placement.Status == PlacementStatus.Overconstrained) ? "conflicting" : "resolved",
                    placements.FirstOrDefault(placement => placement.ConstraintIds.Contains(constraint.StableId) && placement.Authority == PlacementAuthority.MateDerived)?.Transform)))
            .OrderBy(solution => solution.MateStableId, StringComparer.Ordinal).ToArray();
        AssemblyPmiAuthoring.Validate(source.Annotations, instances, diagnostics);
        var ir = new AssemblyIr("aetheris/assembly-ir/m0", $"assembly:{source.Name}", source.Name,
            instances.Single(x => x.ParentStableId is null).StableId, instances, source.Interfaces, mates,
            constraints, placements, relations, stackups, fits, diagnostics, assemblyDefinitions, panelMateEvidence, datums, datumSolutions, source.SourceDependencies, joints, source.Patterns, ConceptPoints: source.ConceptPoints, Annotations: source.Annotations) { InventoryBindings = source.ModuleGraph?.InventoryBindings.ToArray() ?? [], FrameDependencies = frameDependencies };
        if (source.ModuleGraph is { } modules)
            ir = ir with { DefinitionNames = modules.Names(instances.Concat((assemblyDefinitions ?? []).SelectMany(d => d.LocalInstances)).Select(i => i.DefinitionIdentity)) };
        ir = ir with { ContactSources = AssemblyContactAuthoring.Check(source, instances, mates, interfaces, fits, diagnostics) };
        ir = ir with { AxisSeats = AssemblyDatumAuthoring.ValidateAxisSeats(source, ir, diagnostics) };
        var motionStart = diagnostics.Count;
        var closures = AssemblyClosureAuthoring.Bind(source, ir, diagnostics);
        if (closures.Count > 0) ir = ir with { Closures = closures };
        // Pose only a well-formed graph: two drivers on one occurrence are reported by graph validation, not posed.
        if (!diagnostics.Any(d => d.Severity == AssemblyDiagnosticSeverity.Error)
            && (closures.Count > 0 || (ir.Joints ?? []).Any(j => j.DefaultState != 0)))
        {
            // The compiled engineering configuration is every joint at its authored state, with each closure closed.
            var closed = AssemblyKinematics.Evaluate(ir, new Dictionary<string, double>());
            if (!closed.IsSuccess) { if (closures.Count == 0) diagnostics.AddRange(closed.Diagnostics); } // closure Bind already reported its own
            else
            {
                // Derived joints carry their closed coordinates, so the IR's joint states and its poses agree.
                var derived = closures.SelectMany(c => c.DerivedJoints).ToHashSet(StringComparer.Ordinal);
                ir = ir with
                {
                    Instances = closed.Instances,
                    Joints = ir.Joints?.Select(j => derived.Contains(j.Name) ? j with { DefaultState = closed.State[j.Name] } : j).ToArray(),
                };
            }
        }
        ir = ir with { Springs = AssemblySpringAuthoring.Bind(source, ir, diagnostics) };
        ir = AssemblyPlanetary.Bind(source, ir, diagnostics);
        ir = ir with { PlanRequest = AssemblyPlanAuthoring.Bind(source, ir, diagnostics) };
        var motions = AssemblyMotionAuthoring.Bind(source, ir, diagnostics);
        if (source.MapMotionDiagnostic is { } map)
        {
            for (var i = motionStart; i < diagnostics.Count; i++) diagnostics[i] = map(diagnostics[i]);
            SemanticSourceSpan? MapSpan(SemanticSourceSpan? span) => span is null ? null : map(new("motion-origin", "") { SourceSpan = span }).SourceSpan;
            ir = ir with
            {
                Planetary = ir.Planetary is { } gear ? gear with { SourceSpan = MapSpan(gear.SourceSpan) } : null,
                PlanRequest = ir.PlanRequest is { } plan ? plan with { SourceSpan = MapSpan(plan.SourceSpan) } : null,
                Closures = ir.Closures.Select(c => c with { SourceSpan = MapSpan(c.SourceSpan) }).ToArray(),
                Springs = ir.Springs.Select(s => s with { SourceSpan = MapSpan(s.SourceSpan) }).ToArray(),
            };
            motions = motions.Select(m => m with { SourceSpan = MapSpan(m.SourceSpan), Tracks = m.Tracks.Select(t => t with
                { SourceSpan = MapSpan(t.SourceSpan), Curve = t.Curve with { Keys = t.Curve.Keys.Select(k => k with { SourceSpan = MapSpan(k.SourceSpan) }).ToArray() } }).ToArray() }).ToArray();
        }
        ir = ir with { Motions = motions };
        ir = AssemblyAppearanceAuthoring.Bind(ir, source.AppearanceCatalog, diagnostics);
        return new(ir, ReadableNames(diagnostics, source.PatternNames), perf);

        static string SemanticPath(AssemblyInstanceIr instance, SemanticValue value)
        {
            var prefix = instance.SemanticRoot.StableIdentity + ":";
            return value.StableIdentity.StartsWith(prefix, StringComparison.Ordinal)
                ? instance.Path + "." + value.StableIdentity[prefix.Length..]
                : instance.Path + "." + (value.ExposedName ?? value.StableIdentity);
        }
    }

    internal static IReadOnlyDictionary<string, string> BindPublicJointChannels(IReadOnlyDictionary<string, AssemblyExposedMateSource> aliases,
        IReadOnlyList<AssemblyJointIr> joints, string root, List<AssemblyDiagnostic> diagnostics)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (alias, origin) in aliases)
        {
            var target = origin.Target;
            var matches = joints.Where(j => j.PublicNames.Contains(target, StringComparer.Ordinal)
                || j.PublicNames.Contains(root + "." + target, StringComparer.Ordinal)).ToArray();
            if (matches.Length != 1 || matches[0].DegreesOfFreedom != 1)
                diagnostics.Add(new("assembly-expose-mate-unresolved", $"Expose Mate '{alias}' must resolve one movable local Mate or a nested public Mate channel; '{target}' is unavailable.") { SourceSpan = origin.SourceSpan, LocationNote = "Expanded Assembly Expose statement; the legacy definition adapter has no retained original statement span." });
            else if (joints.Any(j => j.MateStableId != matches[0].MateStableId && j.PublicNames.Contains(alias, StringComparer.Ordinal)))
                diagnostics.Add(new("assembly-expose-duplicate-name", $"Public Mate channel '{alias}' conflicts with another realized Mate. Choose a distinct public name.") { SourceSpan = origin.SourceSpan, LocationNote = "Expanded Assembly Expose statement; the legacy definition adapter has no retained original statement span." });
            else result[alias] = matches[0].MateStableId;
        }
        return result;
    }

    private static IEnumerable<AssemblyJointIr> InstantiateRelations(AssemblyMemberSource root, IReadOnlyDictionary<string, AssemblyInstanceIr> byPath, bool frameDependencies = false)
    {
        return Walk(root, new([root.Name]));

        IEnumerable<AssemblyJointIr> Walk(AssemblyMemberSource member, AssemblyPath path)
        {
            if (member.SolvedAssemblyDefinition is { } definition)
            {
                var relations = frameDependencies ? definition.LocalFrameDependencies : definition.LocalJoints;
                if (relations is not { Count: > 0 }) yield break;
                var localRoot = definition.LocalInstances.Single(i => i.ParentStableId is null);
                var byId = definition.LocalInstances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
                // A definition can occur at many sites. Scope the remap to this site,
                // sharing each resolved endpoint between its occurrence and frame references.
                var resolved = new Dictionary<string, AssemblyInstanceIr>(StringComparer.Ordinal);
                AssemblyInstanceIr Occurrence(string id)
                {
                    if (resolved.TryGetValue(id, out var occurrence)) return occurrence;
                    var target = new AssemblyPath([.. path.Segments, .. byId[id].Path.Segments.Skip(localRoot.Path.Segments.Count)]);
                    return resolved[id] = byPath[target.ToString()];
                }
                string Semantic(string id, string owner, AssemblyInstanceIr occurrence) =>
                    occurrence.SemanticRoot.StableIdentity + id[byId[owner].SemanticRoot.StableIdentity.Length..];

                foreach (var joint in relations)
                {
                    var parent = Occurrence(joint.ParentOccurrenceId);
                    var child = Occurrence(joint.ChildOccurrenceId);
                    yield return joint with
                    {
                        MateStableId = joint.MateStableId + ":occurrence:" + path,
                        Name = path + "." + (joint.Name.StartsWith(localRoot.Path + ".", StringComparison.Ordinal)
                            ? joint.Name[(localRoot.Path.ToString().Length + 1)..] : joint.Name),
                        ParentOccurrenceId = parent.StableId,
                        ChildOccurrenceId = child.StableId,
                        ParentFrameSemanticId = Semantic(joint.ParentFrameSemanticId, joint.ParentOccurrenceId, parent),
                        ChildFrameSemanticId = Semantic(joint.ChildFrameSemanticId, joint.ChildOccurrenceId, child),
                        PublicNames = frameDependencies ? [] : definition.PublicJointChannels.Where(c => c.Value == joint.MateStableId)
                            .Select(c => path + "." + c.Key).ToArray()
                    };
                }
                // Each retained relation collection already contains nested definitions.
                yield break;
            }
            foreach (var child in member.Children)
                foreach (var joint in Walk(child, path.Append(child.Name))) yield return joint;
        }
    }

    private static IEnumerable<AssemblyJointIr> BindFrameDependencies(IReadOnlyList<MateIr> mates,
        IReadOnlyDictionary<string, InterfaceDefinition> interfaces, IReadOnlyList<AssemblyInstanceIr> instances,
        IReadOnlyDictionary<string, AssemblyInstanceIr> bySemanticRoot,
        IReadOnlyList<PlacementConstraintIr> constraints)
    {
        var values = Flatten(instances.Select(i => i.SemanticRoot)).ToDictionary(v => v.StableIdentity, StringComparer.Ordinal);
        foreach (var mate in mates.Where(m => m.ValidationStatus == "valid"))
        {
            var definition = interfaces[mate.InterfaceStableId];
            if (!definition.IsFramePlacement) continue;
            var moving = mate.Roles.SingleOrDefault(r => r.Role == "Moving");
            var target = mate.Roles.SingleOrDefault(r => r.Role == "Target");
            var constraint = constraints.SingleOrDefault(c => c.MateStableId == mate.StableId && c.Kind == PlacementConstraintKind.FrameCoincident);
            if (moving is null || target is null || constraint is null) continue;
            var child = OwnerInstance(moving.ParticipantSemanticValueId, bySemanticRoot);
            var parent = OwnerInstance(target.ParticipantSemanticValueId, bySemanticRoot);
            if (child is null || parent is null
                || !values[moving.ParticipantSemanticValueId].TryBinding<ExactDatumFrameBinding>(out var from)
                || !values[target.ParticipantSemanticValueId].TryBinding<ExactDatumFrameBinding>(out var to)) continue;
            yield return new(mate.StableId, mate.Name, MechanicalInterfaceFamily.Fixed, parent.StableId, child.StableId,
                target.ParticipantSemanticValueId, moving.ParticipantSemanticValueId,
                new(AssemblyFrameAuthoring.Matrix(to).ToRowMajor()), new(AssemblyFrameAuthoring.Matrix(from).ToRowMajor()), 0);
        }
    }

    private static IReadOnlyList<MateIr> ValidateInterfaceRequirements(IReadOnlyList<MateIr> mates,
        IReadOnlyDictionary<string, InterfaceDefinition> interfaces, IReadOnlyDictionary<string, AssemblyInstanceIr> byPath, List<AssemblyDiagnostic> diagnostics)
    {
        return mates.Select(mate =>
        {
            var definition = interfaces[mate.InterfaceStableId];
            var results = (definition.PredicateRequirements ?? []).Select(requirement =>
            {
                if (requirement.Between is { } between)
                {
                    if (mate.ValidationStatus != "valid") return new InterfaceRequirementResultIr(requirement.Name, requirement.Expression, "failed");
                    var (holds, found, wrong) = AssemblyInterfaceNumbers.Check(between, role => mate.Roles.FirstOrDefault(r => r.Role == role) is { } at
                        && TryResolve(at.ParticipantPath, byPath, out var reference) ? (at.ParticipantPath.ToString(), reference!.Value) : null,
                        // A Mate sets the ports X to X, turned by its clocking.
                        (_, _) => (definition.Seating?.ClockingDegrees ?? 0, null));
                    if (!holds) diagnostics.Add(new("assembly-interface-requirement-failed", $"Interface '{definition.Name}' on Mate '{mate.Name}' failed Require '{requirement.Name}': {wrong ?? found}."));
                    return new InterfaceRequirementResultIr(requirement.Name, found, holds ? "passed" : "failed");
                }
                if (!requirement.Passed)
                    diagnostics.Add(new("assembly-interface-requirement-failed",
                        $"Interface '{definition.Name}' on Mate '{mate.Name}' failed Require '{requirement.Name}': {requirement.Expression}."));
                return new InterfaceRequirementResultIr(requirement.Name, requirement.Expression, requirement.Passed ? "passed" : "failed");
            }).ToArray();
            return mate with
            {
                RequirementResults = results,
                ValidationStatus = mate.ValidationStatus == "valid" && results.All(item => item.Status == "passed") ? "valid" : "invalid"
            };
        }).ToArray();
    }

    private static IReadOnlyList<AssemblyInstanceIr> BindInstances(AssemblySource source, List<AssemblyDiagnostic> diagnostics)
    {
        var pending = new Queue<(AssemblyMemberSource member, AssemblyPath path, string? parent)>();
        pending.Enqueue((source.Root, new AssemblyPath([source.Root.Name]), null));
        var flat = new List<(AssemblyMemberSource member, AssemblyPath path, string? parent, string id, SemanticValue semantic)>();
        while (pending.TryDequeue(out var item))
        {
            var id = "assembly-instance:" + item.path;
            var semantic = InstanceScope(item.member, item.path, source.SourceIdentity);
            flat.Add((item.member, item.path, item.parent, id, semantic));
            foreach (var child in item.member.Children)
                pending.Enqueue((child, item.path.Append(child.Name), id));
        }
        if (flat.Select(x => x.path.ToString()).Distinct(StringComparer.Ordinal).Count() != flat.Count)
            diagnostics.Add(new("assembly-instance-path-collision", "Assembly contains duplicate deterministic instance paths."));
        var children = flat.ToLookup(c => c.parent, c => c.id, StringComparer.Ordinal);
        return flat.Select(x => new AssemblyInstanceIr(x.id, x.path, x.member.Kind, x.member.DefinitionIdentity, x.parent,
            children[x.id].Order(StringComparer.Ordinal).ToArray(), x.semantic,
            x.member.ExplicitTransform, null, [.. x.member.Provenance ?? [], .. PatternProvenance(x.path)], x.member.PlacementAuthority, x.member.IsEncapsulatedDefinition, x.member.DatumSeat, x.member.MaterialSelection) { Member = x.member.Member, Bent = x.member.Bent, Fitting = x.member.Fitting, Run = x.member.Run, Station = x.member.Station, Centreline = x.member.Centreline, SolidFits = x.member.SolidFits, Clearances = x.member.Clearances }).ToArray();

        IEnumerable<SemanticProvenance> PatternProvenance(AssemblyPath path)
        {
            foreach (var pattern in (source.Patterns ?? []).Where(p => source.Patterns!.Count(o => o.Name == p.Name) == 1
                || flat.Any(f => f.member.DefinitionIdentity == p.Owner && f.path.Segments.Count < path.Segments.Count && f.path.Segments.SequenceEqual(path.Segments.Take(f.path.Segments.Count)))))
                foreach (var association in pattern.Associations ?? [])
                    if (Enumerable.Range(0,Math.Max(0,path.Segments.Count-1)).Any(i => path.Segments[i]==pattern.Name && path.Segments[i+1]==association.SourceEntry))
                        yield return new("assembly-pattern",association.GeneratedId,$"Set:{association.SourceSet};Key:{association.SourceEntry};Row:{association.SourceValue}",
                            new(source.SourceIdentity,association.Provenance.Start,association.Provenance.Length));
        }
    }

    private static SemanticValue InstanceScope(AssemblyMemberSource member, AssemblyPath path, string sourceIdentity)
    {
        SemanticValue Clone(SemanticValue value, string semanticPath, string? exposedName) => new(
            $"assembly-semantic:{path}:{semanticPath}", value.Type, value.Capabilities.Values, value.Bindings,
            value.ExposedMembers.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => Clone(x.Value, semanticPath + "." + x.Key, x.Key)),
            [.. value.Provenance, new("assembly-instance", path.ToString(), value.StableIdentity, SemanticSourceSpan.Generated(sourceIdentity))],
            value.AuthoredSourceSpan, SemanticSourceSpan.Generated(sourceIdentity), exposedName);
        var endpoint = member.TypedEndpoint;
        return new SemanticValue($"assembly-semantic:{path}", endpoint?.Type ?? new(member.Kind.ToString()),
            endpoint?.Capabilities.Values, endpoint?.Bindings,
            exposedMembers: member.ExposedSemantics.OrderBy(x => x.ExposedName, StringComparer.Ordinal).Select(x => Clone(x, x.ExposedName ?? x.StableIdentity, x.ExposedName)),
            provenance: [.. endpoint?.Provenance ?? [], new("assembly-instance", path.ToString(), member.DefinitionIdentity, SemanticSourceSpan.Generated(sourceIdentity))],
            generatedSourceSpan: SemanticSourceSpan.Generated(sourceIdentity));
    }

    private static IReadOnlyList<MateIr> BindMates(AssemblySource source, IReadOnlyDictionary<string, InterfaceDefinition> interfaces,
        IReadOnlyDictionary<string, AssemblyInstanceIr> byPath, List<AssemblyDiagnostic> diagnostics)
    {
        var result = new List<MateIr>();
        foreach (var mate in source.Mates.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            if (!interfaces.TryGetValue(mate.InterfaceName, out var definition))
            { diagnostics.Add(new("assembly-interface-unknown", $"Mate '{mate.Name}' references unknown Interface '{mate.InterfaceName}'.")); continue; }
            var duplicate = mate.Roles.GroupBy(x => x.Role, StringComparer.Ordinal).FirstOrDefault(x => x.Count() > 1);
            if (duplicate is not null) diagnostics.Add(new(DuplicateRole, $"Mate '{mate.Name}' assigns Role '{duplicate.Key}' more than once."));
            var valid = duplicate is null;
            foreach (var assignment in mate.Roles.Where(r => !definition.Roles.Any(d => d.Name == r.Role)))
            {
                valid = false;
                diagnostics.Add(new("assembly-mate-unknown-role", $"Mate '{mate.Name}' assigns undeclared Role '{assignment.Role}'."));
            }
            var endpoints = new List<MateEndpointIr>();
            foreach (var role in definition.Roles)
            {
                var assignment = mate.Roles.FirstOrDefault(x => x.Role == role.Name);
                if (assignment is null) { valid = false; diagnostics.Add(new(MissingRole, $"Mate '{mate.Name}' is missing required Role '{role.Name}'.")); continue; }
                if (!TryResolve(assignment.Participant, byPath, out var reference, out var boundary))
                {
                    diagnostics.Add(boundary is null
                        ? new(OutsideScope, $"Mate '{mate.Name}' Role '{role.Name}' participant '{assignment.Participant}' is not reachable in the Assembly tree.")
                        : new("assembly-internal-member-hidden", $"'{assignment.Participant}' crosses the private boundary of Assembly '{boundary.Path}'. Expose a semantic member from the Assembly if parent assemblies must depend on it."));
                    valid = false;
                    continue;
                }
                var frameRevolute = definition.Family == MechanicalInterfaceFamily.Revolute
                    && reference!.Value.TryBinding<ExactDatumFrameBinding>(out _);
                var requiredCapabilities = frameRevolute ? ["DatumFrameCapable"] : role.RequiredCapabilities;
                if (definition.Seating is not null && (reference!.Value.Type.Name != "AssemblyDatumFrame"
                    || !reference.Value.TryBinding<ExactDatumFrameBinding>(out _)))
                {
                    valid = false;
                    diagnostics.Add(new("assembly-interface-seating-member-type", $"Fixed seating Role '{role.Name}' requires an exact DatumFrame member."));
                }
                var missing = requiredCapabilities.Where(c => !HasCapability(reference!.Value, c)).ToArray();
                if (reference!.Value.Type.Name == "Gear" && definition.Family != MechanicalInterfaceFamily.Gear)
                    missing = [.. missing, $"endpoint type {definition.Family} (Gear is not implicitly coerced)"];
                if (missing.Length > 0)
                {
                    valid = false;
                    diagnostics.Add(new(CapabilityMismatch, $"Mate '{mate.Name}' Role '{role.Name}' participant '{assignment.Participant}' lacks: {string.Join(", ", missing)}."));
                }
                endpoints.Add(new(role.Name, assignment.Participant, reference!.Value.StableIdentity, requiredCapabilities));
            }
            result.Add(new($"mate:{source.Name}:{mate.Name}", mate.Name, definition.StableId, endpoints, [],
                valid && endpoints.Count == definition.Roles.Count ? "valid" : "invalid"));
        }
        return result;
    }

    private static bool HasCapability(SemanticValue value, string capability) =>
        value.Capabilities.Values.Any(x => string.Equals(x.Name, capability, StringComparison.Ordinal))
        // A Region has faces only once its part is built. Until then a contact or Fit that needs a cylinder checks it later.
        || capability is "CylinderCapable" or "BoundaryRegionCapable" && value.ExposedMembers.Values.Append(value).Any(v => v.Capabilities.Supports<BoundaryRegionCapability>()
            && (capability == "BoundaryRegionCapable" || v.Capabilities.Supports<CylinderCapability>() || !v.TryBinding<ExactBrepRegionBinding>(out _)));

    private static IReadOnlyList<MateIr> ValidateGearInterfaces(IReadOnlyList<MateIr> mates,
        IReadOnlyDictionary<string, InterfaceDefinition> interfaces, IReadOnlyList<AssemblyInstanceIr> instances,
        IReadOnlyDictionary<string, AssemblyInstanceIr> bySemanticRoot,
        List<AssemblyDiagnostic> diagnostics)
    {
        var occurrences = instances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
        var values = Flatten(instances.Select(instance => instance.SemanticRoot)).ToDictionary(value => value.StableIdentity, StringComparer.Ordinal);
        return mates.Select(mate =>
        {
            var definition = interfaces[mate.InterfaceStableId];
            if (definition.Family != MechanicalInterfaceFamily.Gear || mate.Roles.Count != 2) return mate;
            var endpointA = mate.Roles.SingleOrDefault(role => role.Role == "A");
            var endpointB = mate.Roles.SingleOrDefault(role => role.Role == "B");
            if (endpointA is null || endpointB is null
                || !values.TryGetValue(endpointA.ParticipantSemanticValueId, out var valueA)
                || !values.TryGetValue(endpointB.ParticipantSemanticValueId, out var valueB)
                || !valueA.TryBinding<TypedSemanticAuthorityBinding<GearAir>>(out var bindingA)
                || !valueB.TryBinding<TypedSemanticAuthorityBinding<GearAir>>(out var bindingB)) return mate;

            var options = definition.GearOptions ?? new(null, null, null);
            var evaluated = GearAuthoring.EvaluateInterface(mate.Name, bindingA.Authority, bindingB.Authority,
                options.ShaftAngleDegrees, options.EngagementPhaseDegrees, options.AllowedDirection,
                new(0, 0));
            var ownerA = OwnerInstance(valueA.StableIdentity, bySemanticRoot)!;
            var ownerB = OwnerInstance(valueB.StableIdentity, bySemanticRoot)!;
            var spatialA = Spatial(endpointA, ownerA, valueA, bindingA.Authority);
            var spatialB = Spatial(endpointB, ownerB, valueB, bindingB.Authority);
            var delta = Vector(spatialB.Origin) - Vector(spatialA.Origin);
            var actualCenter = delta.Length;
            var axisA = Vector(spatialA.Axis);
            var axisB = Vector(spatialB.Axis);
            var axisCross = axisA.Cross(axisB);
            var angle = Math.Atan2(axisCross.Length, Math.Abs(axisA.Dot(axisB))) * 180d / Math.PI;
            var rejection = evaluated.RejectionReasons.ToList();
            var bevel = bindingA.Authority.Family is GearFamily.BevelGear or GearFamily.MiterGear
                && bindingB.Authority.Family is GearFamily.BevelGear or GearFamily.MiterGear;
            if (!bevel && evaluated.Kind != "RatchetPawl" && angle > 1e-5) rejection.Add("axis-relation-mismatch");
            if (!bevel && evaluated.Kind != "RatchetPawl" && Math.Abs(delta.Dot(axisA)) > 1e-5)
                rejection.Add("axis-relation-mismatch");
            if (bevel && evaluated.ShaftAngleDegrees is { } expectedAngle
                && Math.Abs(angle - Math.Min(expectedAngle, 180d - expectedAngle)) > 1e-5) rejection.Add("axis-relation-mismatch");
            if (bevel && axisCross.Length > 1e-6 && Math.Abs(delta.Dot(axisCross) / axisCross.Length) > 1e-5)
                rejection.Add("axis-relation-mismatch");
            if (evaluated.ExpectedCenterDistanceMm is { } expectedCenter && Math.Abs(actualCenter - expectedCenter) > 1e-5)
                rejection.Add("center-distance-mismatch");
            rejection = rejection.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            foreach (var reason in rejection)
                diagnostics.Add(new("firmament-gear-interface-incompatible", $"Interface<Gear> '{mate.Name}' between '{spatialA.HierarchicalPath}' and '{spatialB.HierarchicalPath}' is incompatible: {reason}."));
            var result = new GearInterfaceResultIr(spatialA, spatialB, evaluated.Kind, evaluated.Ratio, evaluated.RotationSign,
                evaluated.AxisRelation, evaluated.ExpectedCenterDistanceMm, actualCenter, rejection.Count == 0 ? "compatible" : "incompatible", rejection);
            bool assertionFailed = false;
            if (rejection.Count == 0 && evaluated.Kind is ("ExternalExternal" or "ExternalInternal"))
            {
                var engagement = Engage(bindingA.Authority, bindingB.Authority, delta, axisA, axisB,
                    occurrences.GetValueOrDefault(spatialA.OccurrenceIdentity)?.ResolvedTransform,
                    occurrences.GetValueOrDefault(spatialB.OccurrenceIdentity)?.ResolvedTransform, options.EngagementPhaseDegrees);
                result = result with { Engagement = engagement };
                if (engagement?.Status != "aligned")
                {
                    assertionFailed = options.EngagementPhaseDegrees.HasValue;
                    var detail = engagement?.Status switch
                    {
                        null => "The placed tooth frames could not be resolved.",
                        "no-face-overlap" => "The gear faces extend in opposite axial directions. Align both positive spindle axes.",
                        "target-outside-backlash" => "The requested phase exceeds the available backlash. Set EngagementPhase to 0deg for centered engagement.",
                        _ => FormattableString.Invariant($"Pitch offset {engagement.PitchErrorMm:G7} mm (allowance +/-{engagement.AllowanceMm:G7} mm). Phase residual {engagement.ResidualDegrees:G7} deg. Adjust A ({spatialA.HierarchicalPath}) by {engagement.CorrectionADegrees:G7} deg modulo one tooth.")
                    };
                    diagnostics.Add(new("firmament-gear-engagement-mismatch", $"Interface<Gear> '{mate.Name}' between '{spatialA.HierarchicalPath}' and '{spatialB.HierarchicalPath}': {detail}",
                        assertionFailed ? AssemblyDiagnosticSeverity.Error : AssemblyDiagnosticSeverity.Warning));
                }
            }
            return mate with { GearResult = result, ValidationStatus = mate.ValidationStatus == "valid" && rejection.Count == 0 && !assertionFailed ? "valid" : "invalid" };
        }).ToArray();

        static Vector3D Vector(double[] xyz) => new(xyz[0], xyz[1], xyz[2]);

        static GearEndpointIr Spatial(MateEndpointIr endpoint, AssemblyInstanceIr owner, SemanticValue value, GearAir gear)
        {
            var transform = owner.ResolvedTransform is null ? Transform3D.Identity : Transform3D.FromRowMajor(owner.ResolvedTransform.Matrix);
            value.TryBinding<ExactAxisBinding>(out var localAxis);
            var origin = transform.Apply(localAxis is null ? new Point3D(0, 0, 0) : new Point3D(localAxis.OriginX, localAxis.OriginY, localAxis.OriginZ));
            var localDirection = localAxis is null ? new Vector3D(gear.Axis[0], gear.Axis[1], gear.Axis[2])
                : new Vector3D(localAxis.DirectionX, localAxis.DirectionY, localAxis.DirectionZ);
            transform.Apply(localDirection).TryNormalize(out var direction);
            var exposedPath = string.Join('/', endpoint.ParticipantPath.Segments);
            var occurrenceSegments = bindingPath(value) is { Count: > 0 } relative ? owner.Path.Segments.Concat(relative).ToArray() : owner.Path.Segments.ToArray();
            var hierarchyPath = string.Join('/', occurrenceSegments);
            return new(exposedPath, hierarchyPath, gear.Name, "assembly-instance:" + string.Join('.', occurrenceSegments), gear.Family, gear.Teeth,
                gear.ModuleMm, gear.PressureAngleDegrees, gear.PitchDiameterMm, gear.PhaseDegrees,
                [origin.X, origin.Y, origin.Z], [direction.X, direction.Y, direction.Z]);

            static IReadOnlyList<string>? bindingPath(SemanticValue semantic) =>
                semantic.TryBinding<TypedSemanticAuthorityBinding<GearAir>>(out var binding) ? binding.RelativeOccurrencePath : null;
        }
    }

    // Measure each tooth in its own placed datum frame. An external contact
    // looks along opposing rays. A ring and pinion share the same outward ray.
    private static GearEngagementIr? Engage(GearAir a, GearAir b, Vector3D delta, Vector3D axisA, Vector3D axisB,
        AssemblyTransform? placedA, AssemblyTransform? placedB, double? expected)
    {
        if (a.Teeth is not > 0 || b.Teeth is not > 0 || a.ModuleMm is not > 0) return null;
        var internalA = a.Family == GearFamily.InternalSpurGear;
        var internalB = b.Family == GearFamily.InternalSpurGear;
        var rayA = internalB ? -delta : delta;
        var rayB = internalA ? delta : -delta;
        if (placedA is null || placedB is null) return null;
        var alpha = Bearing(placedA, rayA);
        var beta = Bearing(placedB, rayB);
        var pitchA = 360d / a.Teeth.Value;
        var pitchB = 360d / b.Teeth.Value;
        var sign = internalA || internalB ? -1 : 1;
        // A tooth center must meet a space center (half a pitch). Clocking by
        // a whole tooth preserves that condition.
        var turns = (a.PhaseDegrees - alpha) / pitchA + sign * (b.PhaseDegrees - beta) / pitchB;
        // Choose the same correction for equivalent half-pitch ties on a multi-planet carrier.
        static double Wrap(double pitches)
        {
            var r = Math.IEEERemainder(pitches, 1d);
            if (Math.Abs(Math.Abs(r) - 0.5) < 1e-10) return -0.5;
            return Math.Abs(r) < 1e-11 ? 0 : r;
        }
        var offset = Wrap(turns - 0.5);
        var actual = offset * pitchA;
        var target = Wrap((expected ?? 0) / pitchA);
        var residual = Wrap(offset - target) * pitchA;
        var error = offset * Math.PI * a.ModuleMm.Value;
        var allowance = (a.BacklashMm + b.BacklashMm) / 2;
        var fits = Math.Abs(error) <= allowance + 1e-6;
        var matches = expected is null || Math.Abs(residual) <= 1e-5;
        var status = axisA.Dot(axisB) < 0 ? "no-face-overlap"
            : Math.Abs(target * Math.PI * a.ModuleMm.Value) > allowance + 1e-6 ? "target-outside-backlash"
            : !fits ? "outside-backlash" : !matches ? "phase-mismatch" : "aligned";
        return new(status, expected, actual, residual, -residual, error, allowance);

        static double Bearing(AssemblyTransform placement, Vector3D ray)
        {
            // Gear profiles measure phase from definition-local +X around +Z.
            // Use the leaf occurrence: a published spindle axis loses axial spin.
            var placed = Transform3D.FromRowMajor(placement.Matrix);
            var x = placed.Apply(new Vector3D(1, 0, 0));
            var y = placed.Apply(new Vector3D(0, 1, 0));
            return Math.Atan2(ray.Dot(y), ray.Dot(x)) * 180d / Math.PI;
        }
    }

    private static IReadOnlyList<PanelMateEvidenceIr> ValidatePanelEdgeMates(
        IReadOnlyList<MateIr> mates,IReadOnlyDictionary<string,InterfaceDefinition> interfaces,
        IReadOnlyList<AssemblyInstanceIr> instances,List<AssemblyDiagnostic> diagnostics)
    {
        var values=Flatten(instances.Select(instance=>instance.SemanticRoot)).ToDictionary(value=>value.StableIdentity,StringComparer.Ordinal);
        var evidence=new List<PanelMateEvidenceIr>();var used=new HashSet<string>(StringComparer.Ordinal);
        foreach(var mate in mates.OrderBy(item=>item.StableId,StringComparer.Ordinal))
        {
            var definition=interfaces[mate.InterfaceStableId];
            if(definition.Roles.Count!=2||definition.Roles.Any(role=>!role.RequiredCapabilities.Contains("BoundaryEdgeCapable",StringComparer.Ordinal)))continue;
            if(mate.Roles.Count!=2)continue;
            var first=values.GetValueOrDefault(mate.Roles[0].ParticipantSemanticValueId);var second=values.GetValueOrDefault(mate.Roles[1].ParticipantSemanticValueId);
            if(first is null||second is null||!first.TryBinding<ExactCurveBinding>(out var a)||!second.TryBinding<ExactCurveBinding>(out var b))
            {diagnostics.Add(new("assembly-panel-mate-missing-exact-edge-binding",$"Panel Mate '{mate.Name}' requires two exact directed curve bindings."));continue;}
            foreach(var edge in new[]{first.StableIdentity,second.StableIdentity})if(!used.Add(edge))diagnostics.Add(new("assembly-panel-mate-edge-already-mated",$"Panel edge '{edge}' is already used by a one-to-one Mate."));
            var opposite=definition.EdgeCorrespondence=="OppositeDirections";
            var endpoint=Math.Max(Distance(Evaluate(a,0),Evaluate(b,opposite?1:0)),Distance(Evaluate(a,1),Evaluate(b,opposite?0:1)));
            var residual=0d;for(var i=0;i<=16;i++){var t=i/16d;residual=Math.Max(residual,Distance(Evaluate(a,t),Evaluate(b,opposite?1-t:t)));}
            if(endpoint>definition.GapToleranceMm)diagnostics.Add(new("assembly-panel-mate-endpoint-mismatch",$"Panel Mate '{mate.Name}' endpoint residual {endpoint:G6} mm exceeds {definition.GapToleranceMm:G6} mm."));
            if(residual>definition.GapToleranceMm)
            {diagnostics.Add(new("assembly-panel-mate-edge-shape-mismatch",$"Panel Mate '{mate.Name}' edge residual {residual:G6} mm exceeds {definition.GapToleranceMm:G6} mm."));diagnostics.Add(new("assembly-panel-mate-g0-failure",$"Panel Mate '{mate.Name}' failed G0 continuity."));}
            if(definition.Continuity=="G1")diagnostics.Add(new("assembly-panel-mate-g1-unsupported",$"Panel Mate '{mate.Name}' requests G1; Panel M0 verifies G0 only."));
            var valid=endpoint<=definition.GapToleranceMm&&residual<=definition.GapToleranceMm&&definition.Continuity!="G1";
            evidence.Add(new(mate.StableId,first.StableIdentity,second.StableIdentity,definition.Continuity??"G0",definition.EdgeCorrespondence,endpoint,residual,valid?"valid":"invalid"));
        }
        return evidence;

        static Aetheris.Kernel.Core.Math.Point3D Evaluate(ExactCurveBinding binding,double normalized)
        {var parameter=binding.ParameterStart+Math.Clamp(normalized,0,1)*(binding.ParameterEnd-binding.ParameterStart);return binding.Curve.Kind switch{CurveGeometryKind.Line3=>binding.Curve.Line3!.Value.Evaluate(parameter),CurveGeometryKind.Circle3=>binding.Curve.Circle3!.Value.Evaluate(parameter),CurveGeometryKind.BSpline3=>binding.Curve.BSpline3!.Value.Evaluate(parameter),_=>throw new NotSupportedException($"Unsupported Panel edge family {binding.Curve.Kind}.")};}
        static double Distance(Aetheris.Kernel.Core.Math.Point3D a,Aetheris.Kernel.Core.Math.Point3D b)=>(a-b).Length;
    }

    private static IReadOnlyList<PlacementConstraintIr> LowerConstraints(IReadOnlyList<MateIr> mates,
        IReadOnlyDictionary<string, InterfaceDefinition> interfaces, IReadOnlyList<AssemblyInstanceIr> instances,
        List<AssemblyDiagnostic> diagnostics)
    {
        var result = new List<PlacementConstraintIr>();
        // BUILD-PERF-M2: instances do not change while constraints lower; index their semantic values
        // once (first occurrence wins, as FirstOrDefault did; the unique index throws on a duplicate
        // exactly where ToDictionary did) instead of flattening every instance per role and requirement.
        Dictionary<string, SemanticValue>? firstById = null, uniqueById = null;
        SemanticValue? FirstById(string id)
        {
            if (firstById is null)
            {
                firstById = new(StringComparer.Ordinal);
                foreach (var value in Flatten(instances.Select(instance => instance.SemanticRoot))) firstById.TryAdd(value.StableIdentity, value);
            }
            return firstById.GetValueOrDefault(id);
        }
        Dictionary<string, SemanticValue> UniqueById() =>
            uniqueById ??= Flatten(instances.Select(instance => instance.SemanticRoot)).ToDictionary(value => value.StableIdentity, StringComparer.Ordinal);
        foreach (var mate in mates)
        {
            var definition = interfaces[mate.InterfaceStableId];
            var frameRevolute = definition.Family == MechanicalInterfaceFamily.Revolute && mate.Roles.Count == 2
                && mate.Roles.All(role => (role.ParticipantSemanticValueId is { } participant ? FirstById(participant)
                    : Flatten(instances.Select(instance => instance.SemanticRoot)).FirstOrDefault(value => value.StableIdentity == role.ParticipantSemanticValueId))?
                    .TryBinding<ExactDatumFrameBinding>(out _) == true);
            var authoredFrame = definition.Requirements.Count == 1
                && definition.Requirements[0].Kind == PlacementConstraintKind.FrameCoincident;
            var defaultLegacyRevolute = definition.Requirements.Count == 2
                && definition.Requirements[0] is { Kind: PlacementConstraintKind.AxisCoincident, FirstRole: "A", FirstMember: "Axis", SecondRole: "B", SecondMember: "Axis" }
                && definition.Requirements[1] is { Kind: PlacementConstraintKind.PlaneCoincident, FirstRole: "A", FirstMember: "Seat", SecondRole: "B", SecondMember: "Seat" };
            if (frameRevolute && !authoredFrame && !defaultLegacyRevolute)
            {
                diagnostics.Add(new("assembly-interface-invalid-contract-lowering",
                    $"Interface<Revolute> '{definition.Name}' Mate '{mate.Name}' has frame-capable participants; use their DatumFrames directly or one authored FrameCoincident relation."));
                continue;
            }
            var requirements = frameRevolute
                ? authoredFrame ? definition.Requirements
                    : [new InterfaceRequirementDefinition(PlacementConstraintKind.FrameCoincident, "A", ".", "B", ".")]
                : definition.Requirements;
            foreach (var (requirement, index) in requirements.Select((x, i) => (x, i)))
            {
                var first = mate.Roles.FirstOrDefault(x => x.Role == requirement.FirstRole);
                var second = mate.Roles.FirstOrDefault(x => x.Role == requirement.SecondRole);
                if (first is null || second is null) continue;
                var firstId = ResolveRelativeSemantic(first.ParticipantSemanticValueId, requirement.FirstMember, instances);
                var secondId = ResolveRelativeSemantic(second.ParticipantSemanticValueId, requirement.SecondMember, instances);
                if (firstId is null || secondId is null)
                { diagnostics.Add(new(InvalidParticipant, $"Interface '{definition.Name}' requirement '{requirement.Kind}' cannot resolve exposed members '{requirement.FirstMember}'/'{requirement.SecondMember}'.")); continue; }
                if (requirement.Kind == PlacementConstraintKind.FrameCoincident)
                {
                    var values = UniqueById();
                    if (!values[firstId].TryBinding<ExactDatumFrameBinding>(out var firstFrame) || !values[secondId].TryBinding<ExactDatumFrameBinding>(out var secondFrame))
                    {
                        diagnostics.Add(new("assembly-interface-missing-frame", $"Interface '{definition.Name}' Mate '{mate.Name}' requires an exact DatumFrame on both participants."));
                        continue;
                    }
                    if (!ValidJointFrame(firstFrame) || !ValidJointFrame(secondFrame))
                    {
                        diagnostics.Add(new("assembly-interface-invalid-frame", $"Interface '{definition.Name}' Mate '{mate.Name}' requires finite, orthonormal, right-handed participant frames."));
                        continue;
                    }
                }
                result.Add(new($"constraint:{mate.StableId}:{index:D2}", requirement.Kind, mate.StableId, firstId, secondId, requirement.OffsetMm, 0, "admitted", requirement.Orientation,
                    definition.Seating is null ? null : firstId,definition.Seating));
            }
        }
        return result;
    }

    private static bool ValidJointFrame(ExactDatumFrameBinding frame)
    {
        var x = new[] { frame.XAxisX, frame.XAxisY, frame.XAxisZ };
        var y = new[] { frame.YAxisX, frame.YAxisY, frame.YAxisZ };
        var z = new[] { frame.ZAxisX, frame.ZAxisY, frame.ZAxisZ };
        if (x.Concat(y).Concat(z).Append(frame.OriginX).Append(frame.OriginY).Append(frame.OriginZ)
            .Any(value => !double.IsFinite(value))) return false;
        static double Dot(double[] a, double[] b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
        if (Math.Abs(Dot(x, x) - 1) > 1e-6 || Math.Abs(Dot(y, y) - 1) > 1e-6
            || Math.Abs(Dot(z, z) - 1) > 1e-6 || Math.Abs(Dot(x, y)) > 1e-6
            || Math.Abs(Dot(x, z)) > 1e-6 || Math.Abs(Dot(y, z)) > 1e-6) return false;
        var cross = new[] { x[1] * y[2] - x[2] * y[1], x[2] * y[0] - x[0] * y[2], x[0] * y[1] - x[1] * y[0] };
        return Dot(cross, z) > 1 - 1e-6;
    }

    private static string? ResolveRelativeSemantic(string rootId, string member, IReadOnlyList<AssemblyInstanceIr> instances)
    {
        var root = Flatten(instances.Select(x => x.SemanticRoot)).FirstOrDefault(x => x.StableIdentity == rootId);
        if (root is null) return null;
        if (string.IsNullOrWhiteSpace(member) || member == ".") return root.StableIdentity;
        var current = root;
        foreach (var segment in member.Split('.', StringSplitOptions.RemoveEmptyEntries))
            if (!current.ExposedMembers.TryGetValue(segment, out current!)) return null;
        return current.StableIdentity;
    }

    private static IReadOnlyList<AssemblyJointIr> BindJoints(AssemblyPath anchorPath, IReadOnlyList<MateIr> mates,
        IReadOnlyDictionary<string, InterfaceDefinition> interfaces, IReadOnlyList<AssemblyInstanceIr> instances,
        IReadOnlyDictionary<string, AssemblyInstanceIr> bySemanticRoot,
        IReadOnlyList<PlacementConstraintIr> constraints, List<AssemblyDiagnostic> diagnostics, IReadOnlyList<AssemblyJointIr> retainedJoints)
    {
        var values = Flatten(instances.Select(instance => instance.SemanticRoot))
            .ToDictionary(value => value.StableIdentity, StringComparer.Ordinal);
        var anchor = instances.Where(instance => anchorPath.ToString() == instance.Path.ToString()
                || anchorPath.ToString().StartsWith(instance.Path + ".", StringComparison.Ordinal))
            .OrderByDescending(instance => instance.Path.Segments.Count).FirstOrDefault();
        var result = new List<AssemblyJointIr>();
        foreach (var mate in mates.Where(mate => mate.ValidationStatus == "valid"))
        {
            var family = interfaces[mate.InterfaceStableId].Family;
            if (family is not (MechanicalInterfaceFamily.Fixed or MechanicalInterfaceFamily.Revolute or MechanicalInterfaceFamily.Prismatic)) continue;
            var frame = constraints.SingleOrDefault(constraint => constraint.MateStableId == mate.StableId
                && constraint.Kind == PlacementConstraintKind.FrameCoincident);
            if (frame is null) continue; // Legacy axis/seat Revolute retains its existing placement semantics.
            var a = mate.Roles.SingleOrDefault(role => role.Role == "A");
            var b = mate.Roles.SingleOrDefault(role => role.Role == "B");
            if (a is null || b is null) continue;
            var parent = OwnerInstance(a.ParticipantSemanticValueId, bySemanticRoot);
            var child = OwnerInstance(b.ParticipantSemanticValueId, bySemanticRoot);
            if (parent is null || child is null || parent.StableId == child.StableId)
            {
                diagnostics.Add(new("assembly-interface-invalid-occurrences", $"Interface '{mate.Name}' requires distinct occurrence participants."));
                continue;
            }
            if (!values[frame.FirstSemanticValueId].TryBinding<ExactDatumFrameBinding>(out var aFrame)
                || !values[frame.SecondSemanticValueId].TryBinding<ExactDatumFrameBinding>(out var bFrame)) continue;
            var parentSemanticId = frame.FirstSemanticValueId;
            var childSemanticId = frame.SecondSemanticValueId;
            if (OwnerInstance(parentSemanticId, bySemanticRoot)?.StableId == child.StableId
                && OwnerInstance(childSemanticId, bySemanticRoot)?.StableId == parent.StableId)
            {
                (aFrame, bFrame) = (bFrame, aFrame);
                (parentSemanticId, childSemanticId) = (childSemanticId, parentSemanticId);
            }
            // Historical Fixed declarations often placed the moving endpoint in A.
            // Preserve their anchored direction while new A-parent/B-child joints stay direct.
            var reverseFixed = family == MechanicalInterfaceFamily.Fixed && anchor?.StableId == child.StableId;
            if (reverseFixed)
            {
                (parent, child) = (child, parent);
                (aFrame, bFrame) = (bFrame, aFrame);
                (parentSemanticId, childSemanticId) = (childSemanticId, parentSemanticId);
            }
            if (!AssemblyKinematics.IsRigidPort(child, values[childSemanticId], instances, retainedJoints))
            {
                diagnostics.Add(new("assembly-kinematic-moving-mount-unsupported", $"Mate '{mate.Name}' must seat the complete occurrence through a rigid public mount; its B port moves internally."));
                continue;
            }
            var parentIsSeat = frame.SeatFrameSemanticId == parentSemanticId;
            // An A port exported by an articulated definition follows its actual
            // local occurrence. B still seats the complete child occurrence.
            var parentValue = values[parentSemanticId];
            var aliases = new HashSet<string>(StringComparer.Ordinal);
            while (parentValue.TryBinding<AssemblyExposedSemanticBinding>(out var alias) && aliases.Add(parentValue.StableIdentity))
            {
                var target = AssemblyWorldQuery.ExposedTarget(instances, parent, alias);
                parent = target.Owner;
                parentValue = target.Value;
                parentSemanticId = parentValue.StableIdentity;
                if (parentValue.TryBinding<ExactDatumFrameBinding>(out var exact)) aFrame = exact;
            }
            result.Add(new(mate.StableId, mate.Name, family, parent.StableId, child.StableId,
                parentSemanticId, childSemanticId,
                new((frame.Seating is null ? FrameMatrix(aFrame,frame.Orientation) : parentIsSeat ? SeatMatrix(aFrame,frame.Seating) : FrameMatrix(aFrame,DatumOrientationRelation.SameDirection)).ToRowMajor()),
                new((frame.Seating is not null && frame.SeatFrameSemanticId==childSemanticId ? SeatMatrix(bFrame,frame.Seating) : FrameMatrix(bFrame, DatumOrientationRelation.SameDirection)).ToRowMajor()),
                family == MechanicalInterfaceFamily.Fixed ? 0 : 1) { PublicNames = [mate.Name] });
        }
        return result;
    }

    /// <summary>Diagnostics name a Pattern entry's declarations by their occurrence path, never their private expansion name.</summary>
    private static List<AssemblyDiagnostic> ReadableNames(List<AssemblyDiagnostic> diagnostics, IReadOnlyDictionary<string, string> names)
    {
        if (names.Count == 0) return diagnostics;
        return diagnostics.Select(d => d.Message.Contains("__Pattern_", StringComparison.Ordinal)
            ? d with { Message = System.Text.RegularExpressions.Regex.Replace(d.Message, @"__Pattern_[0-9A-F]{20}_\w+", m => names.GetValueOrDefault(m.Value, m.Value)) }
            : d).ToList();
    }

    /// <summary>A joint's authored <c>state:</c> is its coordinate in the compiled configuration; its zero is still
    /// the authored frame coincidence that every motion is measured from.</summary>
    private static AssemblyJointIr[] ApplyStates(IReadOnlyList<MateSource> mates, IReadOnlyList<AssemblyJointIr> joints, List<AssemblyDiagnostic> diagnostics)
    {
        var states = mates.Where(m => m.State is not null).GroupBy(m => m.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var result = joints.ToArray();
        foreach (var (name, mate) in states)
        {
            var index = Array.FindIndex(result, j => j.Name == name && j.PublicNames.Contains(name, StringComparer.Ordinal));
            var expected = index < 0 ? null : result[index].Family switch
            {
                MechanicalInterfaceFamily.Revolute => "deg", MechanicalInterfaceFamily.Prismatic => "mm", _ => null
            };
            if (expected is null)
            { diagnostics.Add(new("assembly-joint-state-invalid", $"Mate '{name}' declares state, which only a Revolute or Prismatic joint has.") { SourceSpan = mate.SourceSpan }); continue; }
            if (mate.State!.Value.Unit != expected)
            { diagnostics.Add(new("assembly-joint-state-invalid", $"Mate '{name}' state requires {(expected == "deg" ? "an Angle" : "a Length")}.") { SourceSpan = mate.SourceSpan }); continue; }
            result[index] = result[index] with { DefaultState = mate.State.Value.Number };
        }
        return result;
    }

    private static IReadOnlyList<PlacementResultIr> ResolvePlacements(AssemblySource source, IReadOnlyList<AssemblyInstanceIr> instances,
        IReadOnlyDictionary<string, AssemblyInstanceIr> bySemanticRoot,
        IReadOnlyList<MateIr> mates, IReadOnlyDictionary<string, InterfaceDefinition> interfaces,
        IReadOnlyList<PlacementConstraintIr> constraints, List<AssemblyDiagnostic> diagnostics)
    {
        var anchor = instances.Where(x => source.Anchor.ToString().StartsWith(x.Path + ".", StringComparison.Ordinal) || source.Anchor.ToString() == x.Path.ToString())
            .OrderByDescending(x => x.Path.Segments.Count).FirstOrDefault();
        if (anchor is null) diagnostics.Add(new("assembly-anchor-invalid", $"Anchor '{source.Anchor}' is outside the Assembly tree."));
        var known = new Dictionary<string, AssemblyTransform>(StringComparer.Ordinal);
        var overconstrained = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, SemanticValue>? valueIndex = null;
        IReadOnlyDictionary<string, SemanticValue> ValueIndex() =>
            valueIndex ??= Flatten(instances.Select(x => x.SemanticRoot)).ToDictionary(x => x.StableIdentity, StringComparer.Ordinal);
        var root = instances.Single(instance => instance.ParentStableId is null);
        known[root.StableId] = AssemblyTransform.Identity;
        if (anchor is not null) known[anchor.StableId] = AssemblyTransform.Identity;
        var explicitLocals = instances.Where(i => i.LocalTransform is not null).OrderBy(i => i.Path.Segments.Count);
        bool PlaceLocal(AssemblyInstanceIr instance)
        {
            AssemblyTransform? parentWorld = null;
            if (instance.ParentStableId is { } parent && !known.TryGetValue(parent, out parentWorld)) return false;
            var local = Transform3D.FromRowMajor(instance.LocalTransform!.Matrix);
            var world = parentWorld is null ? local : local * Transform3D.FromRowMajor(parentWorld.Matrix);
            known[instance.StableId] = new(world.ToRowMajor());
            return true;
        }
        // Parents precede children, so a single pass covers any depth of local transforms.
        var pending = new List<AssemblyInstanceIr>();
        foreach (var instance in explicitLocals)
            if (!PlaceLocal(instance)) pending.Add(instance);
        var constraintsByMate = constraints.ToLookup(c => c.MateStableId, StringComparer.Ordinal);
        var progress = true;
        while (progress)
        {
            progress = false;
            foreach (var mate in mates.OrderBy(x => x.StableId, StringComparer.Ordinal))
            {
                var mateConstraints = constraintsByMate[mate.StableId].ToArray();
                var owners = mateConstraints.SelectMany(x => new[] { OwnerInstance(x.FirstSemanticValueId, bySemanticRoot), OwnerInstance(x.SecondSemanticValueId, bySemanticRoot) })
                    .Where(x => x is not null).DistinctBy(x => x!.StableId).Cast<AssemblyInstanceIr>().ToArray();
                if (owners.Length != 2 || mateConstraints.Length == 0) continue;
                var firstKnown = known.ContainsKey(owners[0].StableId); var secondKnown = known.ContainsKey(owners[1].StableId);
                if (firstKnown == secondKnown)
                {
                    if (!firstKnown) continue;
                    foreach (var moving in owners)
                    {
                        var target = owners.Single(x => x.StableId != moving.StableId);
                        var oriented = Orient(mateConstraints, moving, bySemanticRoot);
                        var candidate = CandidateTransform(oriented, ValueIndex, known[target.StableId]);
                        if (TransformDistance(candidate, known[moving.StableId]) > 1e-7 && overconstrained.Add(moving.StableId))
                            diagnostics.Add(new(Overconstrained, $"Instance '{moving.Path}' receives a conflicting placement from Mate '{mate.Name}'; transform residual exceeds 1e-7."));
                    }
                    continue;
                }
                var movingInstance = firstKnown ? owners[1] : owners[0];
                var targetInstance = firstKnown ? owners[0] : owners[1];
                var orientedConstraints = Orient(mateConstraints, movingInstance, bySemanticRoot);
                var frameCandidates = orientedConstraints.Where(x => x.Kind == PlacementConstraintKind.FrameCoincident)
                    .Select(x => CandidateTransform([x], ValueIndex, known[targetInstance.StableId])).ToArray();
                if (frameCandidates.Length > 1 && frameCandidates.Skip(1).Any(x => TransformDistance(frameCandidates[0], x) > 1e-7))
                {
                    overconstrained.Add(movingInstance.StableId);
                    diagnostics.Add(new(Overconstrained, $"Instance '{movingInstance.Path}' receives conflicting DatumFrame constraints from Mate '{mate.Name}'."));
                    continue;
                }
                var axisCandidates = orientedConstraints.Where(x => x.Kind == PlacementConstraintKind.AxisCoincident)
                    .Select(x => CandidateTransform([x], ValueIndex, known[targetInstance.StableId])).ToArray();
                if (axisCandidates.Length > 1 && axisCandidates.Skip(1).Any(x => TransformDistance(axisCandidates[0], x) > 1e-7))
                {
                    overconstrained.Add(movingInstance.StableId);
                    diagnostics.Add(new(Overconstrained, $"Instance '{movingInstance.Path}' receives incompatible constraints from Mate '{mate.Name}'; transform residual exceeds 1e-7."));
                    continue;
                }
                known[movingInstance.StableId] = CandidateTransform(orientedConstraints, ValueIndex, known[targetInstance.StableId]);
                progress = true;
            }
        }

        // A parent Mate may have resolved a subassembly occurrence after the
        // first explicit-local pass. Compose its already-solved definition
        // children now; no internal Mate is evaluated in the parent scope.
        foreach (var instance in pending) PlaceLocal(instance);

        var results = new List<PlacementResultIr>();
        foreach (var instance in instances)
        {
            if ((anchor is not null && instance.StableId == anchor.StableId) || instance.ParentStableId is null)
            { results.Add(new(instance.StableId, PlacementStatus.Anchored, AssemblyTransform.Identity, [], [], [], instance.PlacementAuthority)); continue; }
            if (instance.LocalTransform is not null && known.TryGetValue(instance.StableId, out var explicitTransform))
            { results.Add(new(instance.StableId, PlacementStatus.Resolved, explicitTransform, [], [], [], instance.PlacementAuthority)); continue; }
            var participantIds = Flatten([instance.SemanticRoot]).Select(x => x.StableIdentity).ToHashSet(StringComparer.Ordinal);
            var relevant = constraints.Where(x => participantIds.Contains(x.FirstSemanticValueId) || participantIds.Contains(x.SecondSemanticValueId)).ToArray();
            if (overconstrained.Contains(instance.StableId))
            { results.Add(new(instance.StableId, PlacementStatus.Overconstrained, null, [], [], relevant.Select(x => x.StableId).ToArray())); continue; }
            if (relevant.Length == 0 || !known.TryGetValue(instance.StableId, out var transform))
            {
                if (instance.PlacementAuthority==PlacementAuthority.AuthoredFrame)
                    diagnostics.Add(new("assembly-layout-unresolved",$"Authored frame placement '{instance.Path}' is unresolved; check dependency cycles."));
                results.Add(new(instance.StableId, PlacementStatus.Unresolved, null, ["X", "Y", "Z"], ["X", "Y", "Z"], relevant.Select(x => x.StableId).ToArray())); continue;
            }
            var hasFrame = relevant.Any(x => x.Kind == PlacementConstraintKind.FrameCoincident);
            var hasAxis = relevant.Any(x => x.Kind is PlacementConstraintKind.AxisCoincident or PlacementConstraintKind.AxisAligned);
            var hasPlane = relevant.Any(x => x.Kind == PlacementConstraintKind.PlaneCoincident);
            var hasPoint = relevant.Any(x => x.Kind == PlacementConstraintKind.PointCoincident);
            var freeT = hasFrame ? Array.Empty<string>() : hasAxis ? (hasPlane || hasPoint ? Array.Empty<string>() : ["along-axis"]) : (hasPoint ? Array.Empty<string>() : ["X", "Y", "Z"]);
            string[] freeR = hasFrame ? [] : hasAxis ? ["about-axis"] : ["X", "Y", "Z"];
            var involvedInterfaces = mates.Where(m => relevant.Any(c => c.MateStableId == m.StableId)).Select(m => interfaces[m.InterfaceStableId]).ToArray();
            string[] admitted = involvedInterfaces.Length == 0 ? [] : (involvedInterfaces.Select(x => x.AdmittedFreeMotions ?? []).Aggregate((IEnumerable<string>?)null,
                (common, next) => common is null ? next : common.Intersect(next, StringComparer.Ordinal)) ?? []).ToArray();
            var unadmittedT = freeT.Where(x => !admitted.Contains("translation:" + x, StringComparer.Ordinal)).ToArray();
            var unadmittedR = freeR.Where(x => !admitted.Contains("rotation:" + x, StringComparer.Ordinal)).ToArray();
            var status = unadmittedT.Length == 0 && unadmittedR.Length == 0 ? PlacementStatus.Resolved : PlacementStatus.Underconstrained;
            if (status == PlacementStatus.Underconstrained)
                diagnostics.Add(new(Underconstrained, $"Instance '{instance.Path}' retains translations [{string.Join(",", unadmittedT)}] and rotations [{string.Join(",", unadmittedR)}].", AssemblyDiagnosticSeverity.Warning));
            if (instance.PlacementAuthority == PlacementAuthority.AuthoredFrame && status != PlacementStatus.Resolved)
                diagnostics.Add(new("assembly-layout-unresolved", $"Authored frame placement '{instance.Path}' is not resolved; check placement dependency cycles."));
            results.Add(new(instance.StableId, status, transform, unadmittedT, unadmittedR, relevant.Select(x => x.StableId).ToArray(), instance.PlacementAuthority));
        }
        return results;
    }

    private static PlacementConstraintIr[] Orient(IEnumerable<PlacementConstraintIr> constraints, AssemblyInstanceIr moving,
        IReadOnlyDictionary<string, AssemblyInstanceIr> bySemanticRoot) =>
        constraints.Select(x => OwnerInstance(x.FirstSemanticValueId, bySemanticRoot)?.StableId == moving.StableId
            ? x : x with { FirstSemanticValueId = x.SecondSemanticValueId, SecondSemanticValueId = x.FirstSemanticValueId }).ToArray();

    private static AssemblyInstanceIr? OwnerInstance(string semanticId, IReadOnlyDictionary<string, AssemblyInstanceIr> bySemanticRoot)
    {
        // Only a whole root or a colon-delimited ancestor can own this semantic value.
        while (true)
        {
            if (bySemanticRoot.TryGetValue(semanticId, out var owner)) return owner;
            var boundary = semanticId.LastIndexOf(':');
            if (boundary < 0) return null;
            semanticId = semanticId[..boundary];
        }
    }

    private static double TransformDistance(AssemblyTransform a, AssemblyTransform b)
    {
        return Math.Sqrt(Enumerable.Range(0, 16).Sum(i => Math.Pow(a.Matrix[i] - b.Matrix[i], 2)));
    }

    // BUILD-PERF-M2: the caller supplies the semantic-value index of its (unchanging) instances, built
    // once per placement solve instead of once per candidate (it was rebuilt for every constraint).
    private static AssemblyTransform CandidateTransform(IReadOnlyList<PlacementConstraintIr> constraints, Func<IReadOnlyDictionary<string, SemanticValue>> valueIndex, AssemblyTransform? targetWorld = null)
    {
        var values = valueIndex();
        var frameConstraint = constraints.FirstOrDefault(x => x.Kind == PlacementConstraintKind.FrameCoincident);
        if (frameConstraint is not null
            && values[frameConstraint.FirstSemanticValueId].TryBinding<ExactDatumFrameBinding>(out var sourceFrame)
            && values[frameConstraint.SecondSemanticValueId].TryBinding<ExactDatumFrameBinding>(out var targetFrame))
        {
            var source = FrameMatrix(sourceFrame, DatumOrientationRelation.SameDirection);
            var targetFrameMatrix = FrameMatrix(targetFrame, frameConstraint.Orientation);
            if (frameConstraint.Seating is { } seating)
            {
                source = frameConstraint.SeatFrameSemanticId==frameConstraint.FirstSemanticValueId ? SeatMatrix(sourceFrame,seating) : FrameMatrix(sourceFrame,DatumOrientationRelation.SameDirection);
                targetFrameMatrix = frameConstraint.SeatFrameSemanticId==frameConstraint.SecondSemanticValueId ? SeatMatrix(targetFrame,seating) : FrameMatrix(targetFrame,DatumOrientationRelation.SameDirection);
            }
            var transform = source.Inverse() * targetFrameMatrix;
            if (targetWorld is not null) transform *= Aetheris.Kernel.Core.Math.Transform3D.FromRowMajor(targetWorld.Matrix);
            return new(transform.ToRowMajor());
        }
        var axis = constraints.FirstOrDefault(x => x.Kind == PlacementConstraintKind.AxisCoincident);
        if (axis is null || !values[axis.FirstSemanticValueId].TryBinding<ExactAxisBinding>(out var a) || !values[axis.SecondSemanticValueId].TryBinding<ExactAxisBinding>(out var b))
            return targetWorld ?? AssemblyTransform.Identity;
        new Aetheris.Kernel.Core.Math.Vector3D(a.DirectionX, a.DirectionY, a.DirectionZ).TryNormalize(out var from);
        new Aetheris.Kernel.Core.Math.Vector3D(b.DirectionX, b.DirectionY, b.DirectionZ).TryNormalize(out var to);
        // The shortest turn that lays one axis on the other. Opposed axes turn half round about a line square to them.
        var cross = from.Cross(to); var dot = Math.Clamp(from.Dot(to), -1, 1);
        if (cross.Length < 1e-9 && dot < 0)
        {
            var side = Math.Abs(from.X) < .9 ? new Aetheris.Kernel.Core.Math.Vector3D(1, 0, 0) : new(0, 1, 0);
            (side - from * side.Dot(from)).TryNormalize(out cross);
        }
        Aetheris.Kernel.Core.Math.Vector3D Turn(Aetheris.Kernel.Core.Math.Vector3D v) => cross.Length < 1e-9 ? v
            : dot < 0 && Math.Abs(cross.Length - 1) < 1e-12 && from.Cross(to).Length < 1e-9 ? cross * (2 * cross.Dot(v)) - v
            : v * dot + cross.Cross(v) + cross * (cross.Dot(v) / (1 + dot));
        Aetheris.Kernel.Core.Math.Vector3D x = Turn(new(1, 0, 0)), y = Turn(new(0, 1, 0)), z = Turn(new(0, 0, 1));
        var move = new Aetheris.Kernel.Core.Math.Vector3D(b.OriginX, b.OriginY, b.OriginZ) - Turn(new(a.OriginX, a.OriginY, a.OriginZ));
        var plane = constraints.FirstOrDefault(c => c.Kind == PlacementConstraintKind.PlaneCoincident);
        if (plane is not null && values[plane.FirstSemanticValueId].TryBinding<ExactPlaneBinding>(out var sourcePlane)
            && values[plane.SecondSemanticValueId].TryBinding<ExactPlaneBinding>(out var targetPlane))
            move += to * (new Aetheris.Kernel.Core.Math.Vector3D(targetPlane.OriginX, targetPlane.OriginY, targetPlane.OriginZ)
                - Turn(new(sourcePlane.OriginX, sourcePlane.OriginY, sourcePlane.OriginZ)) - move).Dot(to);
        var placed = Aetheris.Kernel.Core.Math.Transform3D.FromRowMajor([x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, move.X, move.Y, move.Z, 1]);
        if (targetWorld is not null) placed *= Aetheris.Kernel.Core.Math.Transform3D.FromRowMajor(targetWorld.Matrix);
        return new(placed.ToRowMajor());
    }

    internal static Aetheris.Kernel.Core.Math.Transform3D SeatMatrix(ExactDatumFrameBinding frame,FixedSeatingOptions seating)
    {
        var flip=seating.Orientation==DatumOrientationRelation.OpposedDirection
            ? Aetheris.Kernel.Core.Math.Transform3D.CreateRotationX(Math.PI) : Aetheris.Kernel.Core.Math.Transform3D.Identity;
        return flip * Aetheris.Kernel.Core.Math.Transform3D.CreateRotationZ(seating.ClockingDegrees*Math.PI/180)
            * Aetheris.Kernel.Core.Math.Transform3D.CreateTranslation(new(0,0,seating.GapMm))
            * FrameMatrix(frame,DatumOrientationRelation.SameDirection);
    }

    private static Aetheris.Kernel.Core.Math.Transform3D FrameMatrix(ExactDatumFrameBinding frame, DatumOrientationRelation orientation)
    {
        new Aetheris.Kernel.Core.Math.Vector3D(frame.XAxisX, frame.XAxisY, frame.XAxisZ).TryNormalize(out var x);
        new Aetheris.Kernel.Core.Math.Vector3D(frame.YAxisX, frame.YAxisY, frame.YAxisZ).TryNormalize(out var y);
        new Aetheris.Kernel.Core.Math.Vector3D(frame.ZAxisX, frame.ZAxisY, frame.ZAxisZ).TryNormalize(out var z);
        if (orientation == DatumOrientationRelation.OpposedDirection) { y = -y; z = -z; }
        return Aetheris.Kernel.Core.Math.Transform3D.FromRowMajor([x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0,
            frame.OriginX, frame.OriginY, frame.OriginZ, 1]);
    }

    private static IReadOnlyList<DimensionalRelationIr> BindDimensionalRelations(AssemblySource source,
        IReadOnlyList<AssemblyInstanceIr> instances, List<AssemblyDiagnostic> diagnostics)
    {
        var result = new List<DimensionalRelationIr>();
        foreach (var relation in source.DimensionalRelations)
        {
            if (!TryResolve(relation.From, instances, out var from) || !TryResolve(relation.To, instances, out var to))
            { diagnostics.Add(new(TolerancePathMissing, $"Dimensional relation '{relation.Name}' references an endpoint outside the Assembly tree.")); continue; }
            var origin = OwnerPath(from!.Value.StableIdentity, instances);
            var mateId = relation.Provenance.StartsWith("Mate:", StringComparison.Ordinal) ? "mate-reference:" + relation.Provenance[5..] : null;
            result.Add(new($"dimension-relation:{source.Name}:{relation.Name}", from.Value.StableIdentity, to!.Value.StableIdentity,
                relation.Nominal, relation.LowerTolerance, relation.UpperTolerance, relation.Unit, 1, origin, relation.Provenance, mateId));
        }
        return result;
    }

    private static IReadOnlyList<DimensionalRelationIr> LowerAssemblyDefinitionRelations(AssemblySource source, IReadOnlyList<AssemblyInstanceIr> instances)
    {
        var definitions = source.Root.Flatten().Where(member => member.SolvedAssemblyDefinition is not null)
            .Select(member => member.SolvedAssemblyDefinition!).DistinctBy(definition => definition.DefinitionIdentity)
            .ToDictionary(definition => definition.DefinitionIdentity, StringComparer.Ordinal);
        var result = new List<DimensionalRelationIr>();
        foreach (var instance in instances.Where(item => item.IsEncapsulatedDefinition))
        {
            if (!definitions.TryGetValue(instance.DefinitionIdentity, out var definition)) continue;
            foreach (var relation in definition.PublicDimensionalRelations)
            {
                if (!instance.SemanticRoot.ExposedMembers.TryGetValue(relation.FromSemanticValueId, out var from)
                    || !instance.SemanticRoot.ExposedMembers.TryGetValue(relation.ToSemanticValueId, out var to)) continue;
                result.Add(relation with
                {
                    StableId = relation.StableId + ":occurrence:" + instance.StableId,
                    FromSemanticValueId = from.StableIdentity,
                    ToSemanticValueId = to.StableIdentity,
                    OriginInstancePath = instance.Path.ToString(),
                    AssemblyDefinitionStableId = definition.StableId,
                    SourceProvenance = [.. relation.SourceProvenance ?? [], .. instance.Provenance]
                });
            }
        }
        return result;
    }

    private static IReadOnlyList<InterfaceFitResultIr> AnalyzeFits(IReadOnlyList<MateIr> mates,
        IReadOnlyDictionary<string, InterfaceDefinition> interfaces, IReadOnlyList<AssemblyInstanceIr> instances,
        List<AssemblyDiagnostic> diagnostics)
    {
        var values = Flatten(instances.Select(x => x.SemanticRoot)).ToDictionary(x => x.StableIdentity, StringComparer.Ordinal);
        var result = new List<InterfaceFitResultIr>();
        foreach (var mate in mates)
        {
            var definition = interfaces[mate.InterfaceStableId];
            if (definition.Fit is not { Limits: null } fit) continue; // a Fit between surfaces is measured on the built parts
            var shaft = mate.Roles.FirstOrDefault(x => x.Role == fit.ShaftRole);
            var bore = mate.Roles.FirstOrDefault(x => x.Role == fit.BoreRole);
            if (shaft is null || bore is null) continue;
            var shaftId = ResolveRelativeSemantic(shaft.ParticipantSemanticValueId, fit.ShaftDimension, instances);
            var boreId = ResolveRelativeSemantic(bore.ParticipantSemanticValueId, fit.BoreDimension, instances);
            if (shaftId is null || boreId is null || !values[shaftId].TryBinding<TolerancedDimensionBinding>(out var sd) || !values[boreId].TryBinding<TolerancedDimensionBinding>(out var bd))
            { diagnostics.Add(new(CapabilityMismatch, $"Mate '{mate.Name}' fit requires toleranced dimensions '{fit.ShaftDimension}' and '{fit.BoreDimension}'.")); continue; }
            if (sd.Unit != bd.Unit) { diagnostics.Add(new("assembly-tolerance-unit-mismatch", $"Mate '{mate.Name}' fit dimensions use '{sd.Unit}' and '{bd.Unit}'.")); continue; }
            var nominal = fit.ClearanceScale * (bd.Nominal - sd.Nominal);
            var min = fit.ClearanceScale * (bd.Minimum - sd.Maximum);
            var max = fit.ClearanceScale * (bd.Maximum - sd.Minimum);
            var contributions = Array.Empty<FitContributionIr>();
            if (fit.Variation is { } variation)
            {
                var bend = 2d * variation.EngagementLengthMm * Math.Tan(variation.BendAngleToleranceDegrees * Math.PI / 180d);
                contributions =
                [
                    new("linear dimension tolerance", $"{shaft.ParticipantPath}/{bore.ParticipantPath}", variation.LinearToleranceMm),
                    new("sheet thickness tolerance", $"{shaft.ParticipantPath}/{bore.ParticipantPath}.Thickness", 2d * variation.ThicknessToleranceMm),
                    new("bend location tolerance", $"{shaft.ParticipantPath}/{bore.ParticipantPath}.Bends", 2d * variation.BendLocationToleranceMm),
                    new("bend angle envelope", $"{shaft.ParticipantPath}/{bore.ParticipantPath}.Bends", bend),
                    new("two coated fit surfaces", $"{shaft.ParticipantPath}/{bore.ParticipantPath}.Coating", 2d * (variation.CoatingThicknessMm + variation.CoatingThicknessToleranceMm))
                ];
                var reduction = contributions.Sum(item => item.WorstCaseClearanceReductionMm);
                var symmetric = reduction - 2d * (variation.CoatingThicknessMm + variation.CoatingThicknessToleranceMm);
                min = nominal - reduction;
                max = nominal + symmetric - 2d * Math.Max(0, variation.CoatingThicknessMm - variation.CoatingThicknessToleranceMm);
            }
            var compatible = min >= 0;
            // With a Variation, a sheet-metal product judges its policy itself and reports how to repair it.
            if (fit is { Policy: { } policy, Variation: null })
            {
                compatible = min >= policy.MinimumClearanceMm - 1e-9 && max <= policy.MaximumClearanceMm + 1e-9;
                if (!compatible) diagnostics.Add(new("assembly-fit-out-of-range", $"Mate '{mate.Name}': clearance is {min:0.######} to {max:0.######} mm at the tolerance limits (nominal {nominal:0.######}); "
                    + $"Interface '{definition.Name}' allows {policy.MinimumClearanceMm:0.######} to {policy.MaximumClearanceMm:0.######} mm."));
            }
            else if (!compatible) diagnostics.Add(new(IncompatibleDimensions, $"Mate '{mate.Name}' fit ranges from {min:G6} to {max:G6} {sd.Unit} (nominal {nominal:G6}).", AssemblyDiagnosticSeverity.Warning));
            result.Add(new(mate.StableId, nominal, min, max, sd.Unit, compatible,
                Classify(nominal, nominal), Classify(min, max), Math.Max(0, -min),
                contributions.OrderByDescending(item => item.WorstCaseClearanceReductionMm).ThenBy(item => item.Source, StringComparer.Ordinal).ToArray(),
                fit.Variation is null ? "toleranced semantic dimensions" : "worst-case analytic interval over authored dimensions, thickness, bend and coating allowances"));
        }
        return result;

        static FitClassification Classify(double minimum, double maximum)
        {
            const double engineeringNoiseFloor = 1e-6;
            return minimum > engineeringNoiseFloor ? FitClassification.GuaranteedClearance
                : maximum < -engineeringNoiseFloor ? FitClassification.GuaranteedInterference
                : minimum < -engineeringNoiseFloor ? FitClassification.PossibleInterference
                : FitClassification.PossibleContact;
        }
    }

    private static IReadOnlyList<DimensionalRelationIr> LowerInterfaceDimensionalRelations(
        IReadOnlyList<MateIr> mates,
        IReadOnlyDictionary<string, InterfaceDefinition> interfaces,
        IReadOnlyList<AssemblyInstanceIr> instances,
        List<AssemblyDiagnostic> diagnostics)
    {
        var values = Flatten(instances.Select(instance => instance.SemanticRoot)).ToDictionary(value => value.StableIdentity, StringComparer.Ordinal);
        var result = new List<DimensionalRelationIr>();
        foreach (var mate in mates.OrderBy(item => item.StableId, StringComparer.Ordinal))
        {
            var definition = interfaces[mate.InterfaceStableId];
            if (definition.Fit is not { Limits: null } fit) continue;
            var shaft = mate.Roles.FirstOrDefault(role => role.Role == fit.ShaftRole);
            var bore = mate.Roles.FirstOrDefault(role => role.Role == fit.BoreRole);
            if (shaft is null || bore is null) continue;
            var shaftId = ResolveRelativeSemantic(shaft.ParticipantSemanticValueId, fit.ShaftDimension, instances);
            var boreId = ResolveRelativeSemantic(bore.ParticipantSemanticValueId, fit.BoreDimension, instances);
            if (shaftId is null || boreId is null
                || !values[shaftId].TryBinding<TolerancedDimensionBinding>(out var shaftDimension)
                || !values[boreId].TryBinding<TolerancedDimensionBinding>(out var boreDimension)
                || !string.Equals(shaftDimension.Unit, boreDimension.Unit, StringComparison.Ordinal)) continue;
            result.Add(new(
                $"dimension-relation:{mate.StableId}:fit-clearance",
                shaftId,
                boreId,
                fit.ClearanceScale * (boreDimension.Nominal - shaftDimension.Nominal),
                fit.ClearanceScale * (boreDimension.LowerTolerance - shaftDimension.UpperTolerance),
                fit.ClearanceScale * (boreDimension.UpperTolerance - shaftDimension.LowerTolerance),
                shaftDimension.Unit,
                1,
                OwnerPath(shaftId, instances),
                $"Interface:{definition.Name}.Fit",
                mate.StableId,
                definition.StableId,
                values[shaftId].Provenance.Concat(values[boreId].Provenance)
                    .DistinctBy(item => (item.Stage, item.Identity, item.Evidence)).ToArray()));
        }
        return result;
    }

    private static IReadOnlyList<ToleranceStackupResultIr> AnalyzeStackups(AssemblySource source,
        IReadOnlyList<DimensionalRelationIr> relations, IReadOnlyList<AssemblyInstanceIr> instances,
        List<AssemblyDiagnostic> diagnostics)
    {
        var result = new List<ToleranceStackupResultIr>();
        foreach (var assertion in source.StackupAsserts)
        {
            void Error(string code, string message) => diagnostics.Add(new(code, message)
                { SourceSpan = assertion.SourceSpan, LocationNote = assertion.LocationNote });
            if (!TryResolve(assertion.From, instances, out var from) || !TryResolve(assertion.To, instances, out var to))
            { Error(TolerancePathMissing, $"Assert ToleranceStackup '{assertion.Name}' endpoints '{assertion.From}' and '{assertion.To}' cannot be resolved."); continue; }
            var paths = FindPaths(from!.Value.StableIdentity, to!.Value.StableIdentity, relations, 2);
            if (paths.Count == 0) { Error(TolerancePathMissing, $"Assert ToleranceStackup '{assertion.Name}' has no dimensional path."); continue; }
            if (paths.Count > 1) { Error(TolerancePathAmbiguous, $"Assert ToleranceStackup '{assertion.Name}' has multiple valid dimensional paths."); continue; }
            var contributions = paths[0].Select(step => WorstCaseStackup.Orient(new(step.edge.StableId, 1,
                step.edge.Nominal, step.edge.LowerTolerance, step.edge.UpperTolerance,
                step.edge.Unit, step.edge.OriginInstancePath, step.edge.Provenance, step.edge.MateStableId, step.edge.InterfaceStableId, step.edge.SourceProvenance,
                step.edge.ExpandedContributors), step.sign)).ToArray();
            if (contributions.Any(x => x.Unit != assertion.Unit))
            { Error("assembly-tolerance-unit-mismatch", $"Assert ToleranceStackup '{assertion.Name}' mixes units."); continue; }
            var stack = WorstCaseStackup.Evaluate(assertion.Name, from.Value.StableIdentity, to.Value.StableIdentity,
                assertion.RequiredMinimum, assertion.Unit, contributions);
            if (!stack.Passed) Error(ToleranceAssertionFailure,
                $"Assert ToleranceStackup '{assertion.Name}' failed: worst-case minimum {stack.WorstCaseMinimum:G6} {assertion.Unit} < required {assertion.RequiredMinimum:G6} {assertion.Unit}.");
            result.Add(stack);
        }
        return result;
    }

    private static List<List<(DimensionalRelationIr edge, int sign)>> FindPaths(string start, string end,
        IReadOnlyList<DimensionalRelationIr> edges, int limit)
    {
        var result = new List<List<(DimensionalRelationIr, int)>>();
        void Visit(string node, HashSet<string> visited, List<(DimensionalRelationIr, int)> path)
        {
            if (result.Count >= limit) return;
            if (node == end) { result.Add([.. path]); return; }
            foreach (var edge in edges.OrderBy(x => x.StableId, StringComparer.Ordinal))
            {
                var next = edge.FromSemanticValueId == node ? edge.ToSemanticValueId : edge.ToSemanticValueId == node ? edge.FromSemanticValueId : null;
                if (next is null || visited.Contains(next)) continue;
                visited.Add(next); path.Add((edge, edge.FromSemanticValueId == node ? 1 : -1));
                Visit(next, visited, path); path.RemoveAt(path.Count - 1); visited.Remove(next);
            }
        }
        Visit(start, new([start], StringComparer.Ordinal), []);
        return result;
    }

    internal static bool TryResolve(AssemblyPath path, IEnumerable<AssemblyInstanceIr> instances, out SemanticReference? reference) =>
        TryResolve(path, instances.ToDictionary(i => i.Path.ToString(), StringComparer.Ordinal), out reference);

    internal static bool TryResolve(AssemblyPath path, IReadOnlyDictionary<string, AssemblyInstanceIr> byPath, out SemanticReference? reference) =>
        TryResolve(path, byPath, out reference, out _);

    private static bool TryResolve(AssemblyPath path, IReadOnlyDictionary<string, AssemblyInstanceIr> byPath,
        out SemanticReference? reference, out AssemblyInstanceIr? boundary)
    {
        reference = null;
        var instance = PathOwner(path, byPath, out boundary);
        if (boundary is not null) return false;
        if (instance is null) return false;
        var current = instance.SemanticRoot;
        var resolved = new List<SemanticPathSegment>();
        foreach (var segment in path.Segments.Skip(instance.Path.Segments.Count))
        {
            if (!current.ExposedMembers.TryGetValue(segment, out current!)) return false;
            resolved.Add(new(segment, SemanticSourceSpan.Generated(path.ToString())));
        }
        reference = new(current, resolved, SemanticSourceSpan.Generated(path.ToString()));
        return true;
    }

    // Resolve the longest occurrence prefix and the innermost private boundary in one
    // walk. A public semantic member is not an occurrence, even if it names a port.
    internal static AssemblyInstanceIr? PathOwner(AssemblyPath path, IReadOnlyDictionary<string, AssemblyInstanceIr> byPath,
        out AssemblyInstanceIr? boundary)
    {
        boundary = null;
        AssemblyInstanceIr? owner = null;
        AssemblyInstanceIr? previous = null;
        string key = "";
        foreach (var segment in path.Segments)
        {
            key = key.Length == 0 ? segment : key + "." + segment;
            if (byPath.TryGetValue(key, out var current))
            {
                if (previous is { IsEncapsulatedDefinition: true } && current.ParentStableId == previous.StableId)
                    boundary = previous;
                owner = current;
            }
            previous = current;
        }
        // The compiler can publish a generated target on the part behind a public port.
        if (path.Segments.Count > 0 && path.Segments[^1].StartsWith("__LayoutTarget", StringComparison.Ordinal))
            boundary = null;
        return owner;
    }

    private static IEnumerable<SemanticValue> Flatten(IEnumerable<SemanticValue> roots)
    {
        foreach (var root in roots)
        {
            yield return root;
            foreach (var child in Flatten(root.ExposedMembers.Values)) yield return child;
        }
    }

    private static string OwnerPath(string semanticId, IReadOnlyList<AssemblyInstanceIr> instances) =>
        instances.Where(x => semanticId == x.SemanticRoot.StableIdentity || semanticId.StartsWith(x.SemanticRoot.StableIdentity + ":", StringComparison.Ordinal))
            .OrderByDescending(x => x.Path.Segments.Count).Select(x => x.Path.ToString()).FirstOrDefault() ?? "unknown";
}
