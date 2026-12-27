using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>A part bent along a path of a layout, as a bender needs it: straight, turn the plane, bend, and so on to the last straight.</summary>
/// <param name="LengthMm">Of the centreline: what to cut before bending.</param>
public sealed record AssemblyBentPart(string Path, string Section, double DiameterMm, double WallMm, double LengthMm, IReadOnlyList<Path3Bend> Bends, double LastStraightMm);

/// <summary>What a part that stands along a Path3 waits for until the parts that the path names are placed.</summary>
internal sealed record AssemblyPathSource(string Path, string Section, string Parameter, Path3Source Route, Path3Sweep Sweep, SemanticSourceSpan? Span)
{
    /// <summary>Made of straight pipes and elbows, not bent in one piece.</summary>
    internal bool IsRun { get; init; }
}

/// <summary>A pipe run: a group of straight pipes and elbows, welded end to end.</summary>
/// <param name="First">The piece that it starts with, and Last the one that it ends with.</param>
public sealed record AssemblyPipeRun(string Path, string Section, double DiameterMm, double WallMm, double LengthMm, int Pipes, int Elbows, string First, string Last);

/// <summary>An elbow. The radius is that of its centreline.</summary>
public sealed record AssemblyFitting(string Section, double DiameterMm, double WallMm, double AngleDegrees, double RadiusMm);

/// <summary>
/// <c>Placement { along: lines.Supply }</c> with a Path3. Parts are placed first, then their ports are read, then the paths, then the
/// parts along them are made. It goes one way: a path never moves a part, so there is no order to paths and nothing to solve.
/// </summary>
internal static class AssemblyPaths
{
    /// <summary>What the Struct sweeps, or why it cannot stand along a path.</summary>
    internal static Path3Sweep? Sweep(string catalog, string template, string application, Path3Geometry probe, out string? refusal)
    {
        var declarations = AssemblyDeclarationScope.Closure(catalog, template, application) ?? catalog;
        var expanded = FirmamentTemplateSourceCompiler.Expand($"Model __PathPart {{\nUnits: mm\n{declarations}\nStruct __Swept = {application}\n}}\n", out var errors);
        if (expanded is null || errors.Count > 0) { refusal = "could not be specialized: " + string.Join("; ", errors); return null; }
        var parsed = Path3Sweep.TryParse(expanded.ExpandedSource);
        if (parsed is null) { refusal = "is not one Sweep whose path is its Path3 parameter"; return null; }
        if (!parsed.IsSuccess) { refusal = "cannot be swept: " + string.Join("; ", parsed.Diagnostics.Select(d => d.Message.Split(": ", 2)[^1])); return null; }
        refusal = parsed.Value.Path.Write() == probe.Write() ? null : "sweeps along a path of its own, not along its Path3 parameter";
        return refusal is null ? parsed.Value : null;
    }

    /// <param name="refused">Gets the parts that could not be laid.</param>
    internal static AssemblySource? Resolve(AssemblySource source, List<AssemblyDiagnostic> diagnostics, List<string>? refused = null)
    {
        if (!source.Root.Flatten().Any(m => m.AlongPath is not null)) return source;
        var placed = new AssemblyM0Compiler().Compile(source);
        if (!placed.IsSuccess || placed.Ir is not { } ir) { diagnostics.AddRange(placed.Diagnostics); return null; }
        var moves = (ir.Joints ?? []).Any(joint => joint.DegreesOfFreedom > 0); var failed = false; var welds = new List<AssemblyContactSource>();
        var root = Visit(source.Root, source.Root.Name, source.Root.Name, source.Root.Name);
        return failed ? null : source with { Root = root, Contacts = [.. source.Contacts, .. welds] };

        // owner is the assembly whose layout holds the path; its frame is the layout's.
        AssemblyMemberSource Visit(AssemblyMemberSource member, string path, string parent, string owner)
        {
            if (member.IsEncapsulatedDefinition) owner = path;
            var visited = member.Children.Select(c => Visit(c, path + "." + c.Name, path, owner)).ToArray();
            return member.AlongPath is { } along ? Lay(member, along, path, parent, owner) : member with { Children = visited };
        }

        AssemblyMemberSource Lay(AssemblyMemberSource member, AssemblyPathSource along, string path, string parent, string owner)
        {
            AssemblyMemberSource Refuse(string code, string message)
            { failed = true; refused?.Add(path); diagnostics.Add(new("assembly-path-" + code, message) { SourceSpan = along.Span }); return member; }

            var home = World(owner); var ports = new AssemblyPathPorts(ir, owner);
            if (along.Route.Evaluate(ports.Port, out var why) is not { } route) return Refuse("unresolved", $"'{path}' stands along '{along.Path}': {why}");
            if (moves && ports.Any)
                return Refuse("moves", $"'{path}' stands along '{along.Path}', which starts from the ports of placed parts, and this assembly has a joint that moves. A path to moving parts is not supported.");
            foreach (var (end, place) in new[] { ("from", along.Route.From), ("to", along.Route.To) })
            {
                if (!place.IsPort) continue;
                var start = end == "from"; var frame = ports.Port(place.Port!)!.Value; var z = frame.Apply(new Vector3D(0, 0, 1)); z /= z.Length;
                var step = route.Steps.Count == 0 ? null : start ? route.Steps[0] : route.Steps[^1];
                if (step?.Until is not null)
                    return Refuse("port-follow", $"'{along.Path}' goes straight from the port '{place.Port}' to '{step.Name}', which leaves nothing to say where it turns. Put a Corner between them.");
                var other = step?.At ?? (start ? route.To : route.From); var leg = other - (start ? route.From : route.To);
                if (leg.Length < 1e-6) return Refuse("port-direction", $"'{along.Path}' has {(step is null ? "its other end" : $"'{step.Name}'")} at the port '{place.Port}'.");
                var off = Math.Atan2(leg.Cross(z).Length, leg.Dot(z)) * 180 / Math.PI;
                if (off > 1e-4)
                    return Refuse("port-direction", FormattableString.Invariant($"'{along.Path}' {(start ? "leaves" : "arrives at")} the port '{place.Port}' {off:0.###}° off its axis. ")
                        + (step is null ? "Add a Corner in front of it" : $"Place '{step.Name}' in front of it") + $", as {place.Port}.At(0mm, 0mm, 100mm).");
            }

            // The parts whose ports it runs between, as far as those are ports.
            var ends = new[] { along.Route.From, along.Route.To }.Where(p => p.Port is not null).Select(p => ports.Part(p.Port!)).ToArray();
            if (along.IsRun) return Run();
            var (local, origin, zAxis, yAxis) = route.InOwnAxes();
            if ((along.Sweep with { Path = local }).Plan(out var why2) is not { } plan) return Refuse("unbendable", $"'{path}' cannot be bent along '{along.Path}': {why2}");
            var x = yAxis.Cross(zAxis);
            // Tubes bent alike are one definition, whatever their corners are called.
            var shape = local with { Steps = local.Steps.Select((s, i) => s with { Name = "Turn" + (i + 1) }).ToArray() };
            var own = Transform3D.FromRowMajor([x.X, x.Y, x.Z, 0, yAxis.X, yAxis.Y, yAxis.Z, 0, zAxis.X, zAxis.Y, zAxis.Z, 0, origin.X, origin.Y, origin.Z, 1]);
            var bends = Path3Geometry.Bends(plan.Operations, out var last); var prefix = member.DefinitionIdentity[..^1];
            return member with
            {
                AlongPath = null, DefinitionIdentity = prefix + (prefix.EndsWith('<') ? "" : ", ") + along.Parameter + ": " + shape.Write() + ">",
                ExplicitTransform = new((own * home * World(parent).Inverse()).ToRowMajor()), PlacementAuthority = PlacementAuthority.AuthoredFrame,
                Centreline = new(plan.Operations, along.Sweep.DiameterMm / 2, ends),
                Bent = new(along.Path, along.Section, along.Sweep.DiameterMm, along.Sweep.WallMm, Math.Round(plan.TotalWireLengthMm, 6), bends, last),
            };

            AssemblyMemberSource Run()
            {
                if ((along.Sweep with { Path = route }).Plan(out var why) is not { } plan) return Refuse("unbendable", $"'{path}' cannot be laid along '{along.Path}': {why}");
                var toParent = home * World(parent).Inverse(); double outer = along.Sweep.DiameterMm, wall = along.Sweep.WallMm; var size = FormattableString.Invariant($"diameter: {outer:0.#########}mm, wall: {wall:0.#########}mm");
                var pieces = new List<AssemblyMemberSource>(); AssemblyMemberSource pipe = member.Children.Single(c => c.Name == "Pipe"), elbow = member.Children.Single(c => c.Name == "Elbow");
                foreach (var operation in plan.Operations)
                {
                    var bend = operation as WireBendAir; var z = operation.Input.Tangent.ToVector(); var y = bend?.PlaneNormal.ToVector() ?? operation.Input.Up.ToVector(); var x = y.Cross(z); var at = operation.Input.Position;
                    var place = Transform3D.FromRowMajor([x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, at.X, at.Y, at.Z, 1]);
                    var name = bend?.Name ?? "Pipe" + (pieces.Count(p => p.Member is not null) + 1);
                    if (pieces.Any(p => p.Name == name)) return Refuse("run-name", $"'{path}' has a corner called '{name}', which is the name of one of its pipes. Call the corner something else.");
                    var length = Math.Round(operation.LengthMm, 9); var shared = (bend is null ? pipe : elbow) with { Name = name, ExplicitTransform = new(place.ToRowMajor()), PlacementAuthority = PlacementAuthority.AuthoredFrame };
                    string Of(string arguments) => shared.DefinitionIdentity[..(shared.DefinitionIdentity.IndexOf('<') + 1)] + size + arguments + ">";
                    if (bend is null)
                    {
                        var area = Math.PI * wall * (outer - wall); var square = new AssemblyMemberEnd(AssemblyEndCutKind.Square, 0);
                        pieces.Add(shared with { DefinitionIdentity = Of(FormattableString.Invariant($", length: {length:0.#########}mm")), Member = new(along.Path, $"Pipe<{size}>", length, length, length, square, square, area, area * length, wall) { AroundStartMm = Math.PI * outer, AroundEndMm = Math.PI * outer } });
                    }
                    else
                    {
                        var angle = Math.Round(bend.AngleRadians * 180 / Math.PI, 9);
                        pieces.Add(shared with { DefinitionIdentity = Of(FormattableString.Invariant($", bend: {bend.RadiusMm:0.#########}mm, angle: {angle:0.#########}deg")), Fitting = new($"Elbow<{size}>", outer, wall, angle, bend.RadiusMm) });
                    }
                }
                var called = path[(path.IndexOf('.') + 1)..];
                for (var i = 1; i < pieces.Count; i++)
                    welds.Add(new(called + ".Weld" + i, AssemblyContactKind.Welded, [path + "." + pieces[i - 1].Name], [path + "." + pieces[i].Name], null, null, null, along.Span) { AEnd = "End", BEnd = "Start", Weld = new(null, null, AssemblyWeldKind.Butt, null) });
                return member with
                {
                    AlongPath = null, Children = pieces, ExplicitTransform = new(toParent.ToRowMajor()), Centreline = new(plan.Operations, outer / 2, ends),
                    Run = new(along.Path, along.Section, outer, wall, Math.Round(plan.TotalWireLengthMm, 6), pieces.Count(p => p.Member is not null), pieces.Count(p => p.Fitting is not null), pieces[0].Name, pieces[^1].Name),
                };
            }
        }

        Transform3D World(string path) => Transform3D.FromRowMajor((ir.Instances.Single(i => i.Path.ToString() == path).ResolvedTransform ?? AssemblyTransform.Identity).Matrix);
    }
}

/// <summary>The published frames that a path of an assembly may name, in the axes of that assembly.</summary>
/// <param name="owner">The assembly whose layout holds the path; its frame is the layout's.</param>
internal sealed class AssemblyPathPorts(AssemblyIr ir, string owner)
{
    private readonly Dictionary<string, Transform3D?> ports = new(StringComparer.Ordinal);
    // An assembly may name the ports of its own parts, however closed it is to others.
    private readonly AssemblyInstanceIr[] open = ir.Instances.Select(i => owner == i.Path.ToString() || owner.StartsWith(i.Path + ".", StringComparison.Ordinal) ? i with { IsEncapsulatedDefinition = false } : i).ToArray();
    private readonly Transform3D toHome = Transform3D.FromRowMajor((ir.Instances.Single(i => i.Path.ToString() == owner).ResolvedTransform ?? AssemblyTransform.Identity).Matrix).Inverse();

    internal bool Any => ports.Count > 0;

    internal Transform3D? Port(string name)
    {
        if (!ports.TryGetValue(name, out var frame)) ports[name] = frame = new[] { owner + "." + name, name }.Select(Frame).FirstOrDefault(f => f is not null);
        return frame;
    }

    /// <summary>The part that publishes a port.</summary>
    internal string Part(string name)
    {
        var full = new[] { owner + "." + name, name }.First(f => Frame(f) is not null);
        return open.Where(i => full.StartsWith(i.Path + ".", StringComparison.Ordinal)).MaxBy(i => i.Path.Segments.Count)!.Path.ToString();
    }

    private Transform3D? Frame(string full)
    {
        if (!AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(full), open, out var reference)) return null;
        var value = reference!.Value;
        if (!value.TryBinding<ExactDatumFrameBinding>(out _))
        {
            // A port that publishes one frame may be named without it.
            var frames = value.ExposedMembers.Values.Where(m => m.TryBinding<ExactDatumFrameBinding>(out _)).ToArray();
            if (frames.Length != 1) return null;
            value = frames[0];
        }
        return AssemblyFrameAuthoring.Matrix((ExactDatumFrameBinding)AssemblyWorldQuery.Resolve(ir, value.StableIdentity)) * toHome;
    }
}
