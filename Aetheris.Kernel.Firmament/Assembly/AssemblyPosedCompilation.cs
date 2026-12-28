using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed partial class AssemblyM1Pipeline
{
    /// <summary>
    /// A compiled assembly with its parts where a Motion puts them at one moment. Placements, contacts and overlaps are those
    /// of that moment; everything else is as compiled. A Spring that is compressed or stretched there has no body, because
    /// its shape is only drawn.
    /// </summary>
    public static AssemblyM1CompilationResult At(AssemblyM1CompilationResult compiled, string motion, double seconds, out IReadOnlyList<string> deformed)
    {
        ArgumentNullException.ThrowIfNull(compiled);
        if (compiled.Ir is not { } ir || compiled.Geometry is not { } geometry) throw new ArgumentException("A pose needs a compiled Assembly.", nameof(compiled));
        var pose = AssemblyMotion.Evaluate(ir, motion, seconds, preserveEndpoint: true); var diagnostics = pose.Diagnostics.ToList(); deformed = [];
        if (!pose.IsSuccess) return compiled with { Diagnostics = diagnostics };
        var bent = pose.Deformations.Where(d => Math.Abs(d.Scale - 1) > 1e-9).Select(d => d.OccurrenceId).ToHashSet(StringComparer.Ordinal);
        deformed = pose.Instances.Where(i => bent.Contains(i.StableId)).Select(i => i.Path.ToString()).ToArray();
        var before = ir.Instances.ToDictionary(i => i.StableId, StringComparer.Ordinal);
        var bodies = new Dictionary<string, BrepBody>(StringComparer.Ordinal);
        foreach (var part in pose.Instances.Where(i => geometry.InstanceBodies.ContainsKey(i.StableId) && !bent.Contains(i.StableId)))
            bodies[part.StableId] = part.ResolvedTransform!.Matrix.SequenceEqual(before[part.StableId].ResolvedTransform!.Matrix) ? geometry.InstanceBodies[part.StableId]
                : FirmasmAssemblyExecutor.TransformBody(geometry.DefinitionBodies[part.DefinitionIdentity], Transform3D.FromRowMajor(part.ResolvedTransform.Matrix));
        var there = geometry with { InstanceBodies = bodies }; ir = ir with { Instances = pose.Instances, Contacts = [] };
        // A contact of a deformed Spring has nothing to be measured on.
        if (bent.Count > 0) ir = Without(ir, deformed);
        var surfaces = new AssemblyContactGeometry(ir, there);
        ir = ir with { Contacts = AssemblyContactAuthoring.Measure(ir, there, surfaces, diagnostics, posed: true) };
        ir = ir with { OpenCascadeAssertions = AssemblyOpenCascade.Measure(ir, there, diagnostics, compiled.Ir), Diagnostics = diagnostics };
        ir = ValidateSolidOverlap(ir, there, surfaces, diagnostics, AssemblyDiagnosticSeverity.Error, null, new Dictionary<string, string>());
        return compiled with { Ir = ir, Geometry = there, Diagnostics = diagnostics };
    }

    private static AssemblyIr Without(AssemblyIr ir, IReadOnlyList<string> occurrences)
    {
        IReadOnlyList<AssemblyContactSource> Kept(IReadOnlyList<AssemblyContactSource> contacts, IEnumerable<string> scopes) => contacts
            .Where(c => !scopes.Any(scope => c.A.Concat(c.B).Any(path => occurrences.Any(o => (scope + "." + string.Join('.', path.Split('.').Skip(1)) + ".").StartsWith(o + ".", StringComparison.Ordinal))))).ToArray();
        return ir with
        {
            ContactSources = Kept(ir.ContactSources, [ir.Instances.Single(i => i.ParentStableId is null).Path.ToString()]),
            AssemblyDefinitions = ir.AssemblyDefinitions?.Select(d => d.LocalContacts.Count == 0 ? d : d with
            { LocalContacts = Kept(d.LocalContacts, ir.Instances.Where(i => i.ParentStableId is not null && i.DefinitionIdentity == d.SpecializationIdentity).Select(i => i.Path.ToString())) }).ToArray(),
        };
    }
}
