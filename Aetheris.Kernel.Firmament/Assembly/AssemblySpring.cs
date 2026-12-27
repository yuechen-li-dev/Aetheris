using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>
/// An axial compression spring: a coil seated on its own winding origin whose free end bears on a retainer
/// that moves. The coil's height, pitch and wire diameter come from its published winding; the compiler checks
/// that the coil exactly fills the gap at the compiled configuration and, at any other pose, reports the coil
/// compressed along its winding axis about its seat. This is prescribed geometry, not a force model.
/// </summary>
/// <param name="WindingOrigin">The winding axis origin (the coil's seated end, wire centreline) in the spring occurrence's coordinates, mm.</param>
/// <param name="WindingAxis">The winding axis direction in the spring occurrence's coordinates.</param>
/// <param name="SeatOrigin">The retainer face the coil bears on, in the retainer occurrence's coordinates, mm.</param>
/// <param name="HeightMm">The coil's centreline height along its axis at the compiled configuration.</param>
public sealed record AssemblySpringIr(string Name, string Kind, string SpringOccurrenceId, string RetainerOccurrenceId,
    double[] WindingOrigin, double[] WindingAxis, double[] SeatOrigin,
    double HeightMm, double PitchMm, double WireDiameterMm, SemanticSourceSpan? SourceSpan)
{
    /// <summary>Coils touching: the centreline height at which the spring is solid.</summary>
    public double SolidHeightMm => HeightMm / PitchMm * WireDiameterMm;
}

/// <summary>A non-rigid display pose: the occurrence's rigid matrix scaled by <see cref="Scale"/> along the spring's
/// winding axis about its seat. Row-major, row vectors, as every assembly transform.</summary>
public sealed record AssemblyDeformationIr(string OccurrenceId, string Spring, double Scale, double[] Matrix);

internal static class AssemblySpringAuthoring
{
    internal const double Tolerance = 1e-9;

    internal static IReadOnlyList<AssemblySpringIr> Bind(AssemblySource source, AssemblyIr assembly, List<AssemblyDiagnostic> diagnostics)
    {
        var declarations = source.MotionSyntax.Where(d => d.Type.Name.Text == "Spring").ToArray();
        if (declarations.Length == 0) return [];
        if (diagnostics.Any(d => d.Severity == AssemblyDiagnosticSeverity.Error)) return [];
        var zero = AssemblyKinematics.Pose(assembly, AssemblyClosureAuthoring.Defaults(assembly), []);
        var result = new List<AssemblySpringIr>();
        foreach (var declaration in declarations)
        {
            var span = new SemanticSourceSpan(source.SourceIdentity, declaration.Span.Start, declaration.Span.Length);
            var declared = declaration.Name?.Text ?? "<unnamed>";
            var name = source.PatternNames.GetValueOrDefault(declared, declared);
            void Error(string code, string message) => diagnostics.Add(new("assembly-spring-" + code, $"Spring '{name}': {message}") { SourceSpan = span });
            var kind = declaration.Annotation is ReferenceSyntax reference ? reference.Name.Text : null;
            if (declaration.Name is null || declaration.Body is null || kind is null || declaration.Modifiers.Count > 0 || declaration.Clauses.Count > 0
                || declaration.ResultType is not null || declaration.Initializer is not null || declaration.Target is not null
                || declaration.HasParameterList || declaration.Occurrence || declaration.Type.Arguments.Count > 0)
            { Error("header-invalid", "write 'Spring Name: Axial { winding: ...; retainer: ... }'."); continue; }
            if (kind != "Axial") { Error("kind-unsupported", $"'{kind}' is not a spring kind; Axial is admitted."); continue; }
            var fieldErrors = new List<string>();
            var fields = new FirmamentSyntaxFields(declaration, fieldErrors);
            string? windingPath = fields.Reference("Winding"), retainerPath = fields.Reference("Retainer");
            fields.Complete(admitAnnotation: true);
            foreach (var message in fieldErrors)
                Error("field-invalid", Aetheris.Kernel.Firmament.FirmamentV2.FirmamentInterop.FirmamentV2DiagnosticAdapter.MessageFor(message));
            if (windingPath is null || retainerPath is null) { Error("field-missing", "winding and retainer are required."); continue; }

            if (Port(assembly, windingPath) is not { } winding) { Error("winding-unresolved", $"winding '{windingPath}' is not reachable in the Assembly tree."); continue; }
            var members = winding.Value.ExposedMembers;
            if (!members.TryGetValue("Frame", out var frameValue) || !frameValue.TryBinding<ExactDatumFrameBinding>(out var frame)
                || Length(members, "Height") is not { } height || Length(members, "Pitch") is not { } pitch || Length(members, "WireDiameter") is not { } wire)
            { Error("winding-invalid", $"winding '{windingPath}' must be a coil's published Winding: a Frame with Height, Pitch and WireDiameter."); continue; }
            if (!(height > 0 && pitch > 0 && wire > 0)) { Error("winding-invalid", $"winding '{windingPath}' publishes a non-positive height, pitch or wire diameter."); continue; }
            if (Port(assembly, retainerPath) is not { } retainer
                || (retainer.Value.TryBinding<ExactDatumFrameBinding>(out var seat) ? seat
                    : retainer.Value.ExposedMembers.TryGetValue("Frame", out var seatValue) && seatValue.TryBinding<ExactDatumFrameBinding>(out var member) ? member : null) is not { } seatFrame)
            { Error("retainer-invalid", $"retainer '{retainerPath}' must be an exact DatumFrame (or a Semantic with a Frame) on the face the coil bears on."); continue; }
            if (retainer.Owner.StableId == winding.Owner.StableId)
            { Error("retainer-invalid", $"retainer '{retainerPath}' belongs to the spring '{winding.Owner.Path}' itself."); continue; }

            var ir = new AssemblySpringIr(name, kind, winding.Owner.StableId, retainer.Owner.StableId,
                [frame.OriginX, frame.OriginY, frame.OriginZ], [frame.ZAxisX, frame.ZAxisY, frame.ZAxisZ],
                [seatFrame.OriginX, seatFrame.OriginY, seatFrame.OriginZ], height, pitch, wire, span);
            if (zero is null) { Error("pose-unavailable", "the joint tree has no compiled pose."); continue; }
            // Checked, not assumed: at the compiled configuration the coil's free end bears exactly on the retainer face.
            var (origin, axis, face) = World(ir, zero);
            var normal = Transform3D.FromRowMajor(zero[ir.RetainerOccurrenceId].Matrix).Apply(new Vector3D(seatFrame.ZAxisX, seatFrame.ZAxisY, seatFrame.ZAxisZ));
            var gap = (face - origin).Dot(axis);
            var lateral = ((face - origin) - axis * gap).Length;
            if (normal.Cross(axis).Length > Tolerance * normal.Length || lateral > Tolerance)
            { Error("misaligned", $"the retainer face is {lateral:G6} mm off the winding axis and {Math.Asin(Math.Min(1, normal.Cross(axis).Length / normal.Length)) * 180 / Math.PI:G6} deg from square to it."); continue; }
            var expected = height + wire / 2;
            if (!(Math.Abs(gap - expected) <= Tolerance))
            { Error("unseated", $"the retainer face is {gap:G9} mm from the winding origin; the coil (height {height:G9} mm plus half its {wire:G9} mm wire) needs {expected:G9} mm."); continue; }
            result.Add(ir);
        }
        foreach (var group in result.GroupBy(s => s.SpringOccurrenceId).Where(g => g.Count() > 1))
            diagnostics.Add(new("assembly-spring-conflict", $"Occurrence '{group.Key}' is deformed by more than one Spring: {string.Join(", ", group.Select(s => s.Name))}.") { SourceSpan = group.First().SourceSpan });
        return result;
    }

    /// <summary>The spring's compression at a pose, as a deformed display matrix of its occurrence.</summary>
    internal static AssemblyDeformationIr? Deform(AssemblySpringIr spring, IReadOnlyDictionary<string, AssemblyTransform> world, List<AssemblyDiagnostic> diagnostics)
    {
        var (origin, axis, face) = World(spring, world);
        var height = (face - origin).Dot(axis) - spring.WireDiameterMm / 2;
        if (!(height > spring.SolidHeightMm + Tolerance))
        {
            diagnostics.Add(new("assembly-spring-coil-bind", $"Spring '{spring.Name}' would be {height:G9} mm tall; it is solid at {spring.SolidHeightMm:G9} mm."));
            return null;
        }
        var scale = height / spring.HeightMm;
        var matrix = world[spring.SpringOccurrenceId].Matrix.ToArray();
        for (var i = 0; i < 16; i += 4)
        {
            var row = new Vector3D(matrix[i], matrix[i + 1], matrix[i + 2]);
            var relative = i == 12 ? row - new Vector3D(origin.X, origin.Y, origin.Z) : row;
            row += axis * ((scale - 1) * relative.Dot(axis));
            matrix[i] = row.X; matrix[i + 1] = row.Y; matrix[i + 2] = row.Z;
        }
        return new(spring.SpringOccurrenceId, spring.Name, scale, matrix);
    }

    private static (Point3D Origin, Vector3D Axis, Point3D Face) World(AssemblySpringIr spring, IReadOnlyDictionary<string, AssemblyTransform> world)
    {
        var coil = Transform3D.FromRowMajor(world[spring.SpringOccurrenceId].Matrix);
        var retainer = Transform3D.FromRowMajor(world[spring.RetainerOccurrenceId].Matrix);
        var axis = coil.Apply(new Vector3D(spring.WindingAxis[0], spring.WindingAxis[1], spring.WindingAxis[2]));
        return (coil.Apply(new Point3D(spring.WindingOrigin[0], spring.WindingOrigin[1], spring.WindingOrigin[2])), axis / axis.Length,
            retainer.Apply(new Point3D(spring.SeatOrigin[0], spring.SeatOrigin[1], spring.SeatOrigin[2])));
    }

    private static (AssemblyInstanceIr Owner, SemanticValue Value)? Port(AssemblyIr assembly, string path)
    {
        if (!AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(path), assembly.Instances, out var resolved) || resolved is null) return null;
        var owner = assembly.Instances.Where(i => path == i.Path.ToString() || path.StartsWith(i.Path + ".", StringComparison.Ordinal))
            .OrderByDescending(i => i.Path.Segments.Count).FirstOrDefault();
        var value = resolved.Value;
        var aliases = new HashSet<string>(StringComparer.Ordinal);
        while (owner is not null && value.TryBinding<AssemblyExposedSemanticBinding>(out var alias) && aliases.Add(value.StableIdentity))
            (owner, value) = AssemblyWorldQuery.ExposedTarget(assembly.Instances, owner, alias);
        return owner is null ? null : (owner, value);
    }

    private static double? Length(IReadOnlyDictionary<string, SemanticValue> members, string name) =>
        members.TryGetValue(name, out var value) && value.TryBinding<TolerancedDimensionBinding>(out var dimension) && dimension.Unit == "mm"
            ? dimension.Nominal : null;
}
