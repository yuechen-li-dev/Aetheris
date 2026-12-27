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

/// <summary>A part or an assembly that stands at one place of a path: at one of its stations, or at its from or to.</summary>
internal sealed record AssemblyStationSource(string Path, string Station, Path3Source Route, Vector3D? Up, bool Reverse, SemanticSourceSpan? Span);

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

    /// <summary>
    /// Lays every path whose ends are known, then those that start from what that placed, and so on. A path never moves a machine, and
    /// two paths that start from each other's fittings are an error.
    /// </summary>
    /// <param name="refused">Gets the parts that could not be laid.</param>
    internal static AssemblySource? Resolve(AssemblySource source, List<AssemblyDiagnostic> diagnostics, List<string>? refused = null)
    {
        while (Waiting(source.Root, source.Root.Name).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } waiting)
        {
            if (Lay(source, waiting, diagnostics, refused) is not { } laid) return null;
            if (Waiting(laid.Root, laid.Root.Name).Count() == waiting.Count)
            {
                refused?.AddRange(waiting); diagnostics.Add(new("assembly-path-circle", $"{string.Join(" and ", waiting.Order(StringComparer.Ordinal).Select(w => $"'{w}'"))} stand on paths that start from each other's fittings, so none of them can be laid first.") { SourceSpan = Span(laid.Root) });
                return null;
            }
            source = laid;
        }
        return source;

        static IEnumerable<string> Waiting(AssemblyMemberSource member, string path) =>
            (member.AlongPath is null && member.AtStation is null ? [] : new[] { path }).Concat(member.Children.SelectMany(c => Waiting(c, path + "." + c.Name)));
        static SemanticSourceSpan? Span(AssemblyMemberSource root) => root.Flatten().Select(m => m.AlongPath?.Span ?? m.AtStation?.Span).FirstOrDefault(x => x is not null);
    }

    /// <summary>The fittings that stand on a path, and how long each is between its In and its Out.</summary>
    internal static IReadOnlyList<(string Owner, string Part, string Station, double LengthMm)> Lengths(AssemblySource source, string path, out string? why)
    {
        var result = new List<(string, string, string, double)>(); why = null; string? wrong = null;
        if (!source.Root.Flatten().Any(m => m.AtStation?.Path == path)) return result;
        var compiled = new AssemblyM0Compiler().Compile(source);
        if (compiled.Ir is not { } ir) { why = string.Join("\n", compiled.Diagnostics.Select(d => d.Code + ": " + d.Message)); return result; }
        Visit(source.Root, source.Root.Name, source.Root.Name); why = wrong; return result;

        void Visit(AssemblyMemberSource member, string at, string owner)
        {
            if (member.AtStation is { } station && station.Path == path)
            {
                var own = new AssemblyPathPorts(ir, at);
                if (own.Own("In") is { } a && own.Own("Out") is { } b) result.Add((owner, at, station.Station, (b.Apply(Point3D.Origin) - a.Apply(Point3D.Origin)).Length));
                else wrong ??= $"'{at}' stands on '{path}' and has no In and Out.";
            }
            if (member.IsEncapsulatedDefinition) owner = at;
            foreach (var child in member.Children) Visit(child, at + "." + child.Name, owner);
        }
    }

    private sealed record Fitted(string Path, AssemblyStationSource At, double Length, string InFace, string OutFace, Transform3D InFrame, Transform3D OutFrame);

    private static AssemblySource? Lay(AssemblySource source, IReadOnlySet<string> waiting, List<AssemblyDiagnostic> diagnostics, List<string>? refused)
    {
        var placed = new AssemblyM0Compiler().Compile(source);
        if (!placed.IsSuccess || placed.Ir is not { } ir) { diagnostics.AddRange(placed.Diagnostics); return null; }
        var moves = (ir.Joints ?? []).Any(joint => joint.DegreesOfFreedom > 0); var failed = false; var welds = new List<AssemblyContactSource>();
        var fittings = new Dictionary<(string Owner, string Path), List<Fitted?>>(); Collect(source.Root, source.Root.Name, source.Root.Name);
        var root = Visit(source.Root, source.Root.Name, source.Root.Name, source.Root.Name);
        return failed ? null : source with { Root = root, Contacts = [.. source.Contacts, .. welds] };

        void Fail(string path, string code, string message, SemanticSourceSpan? span)
        { failed = true; refused?.Add(path); diagnostics.Add(new("assembly-path-" + code, message) { SourceSpan = span }); }

        void Collect(AssemblyMemberSource member, string path, string owner)
        {
            if (member.AtStation is { } at)
            {
                if (!fittings.TryGetValue((owner, at.Path), out var there)) fittings[(owner, at.Path)] = there = [];
                there.Add(Measure(at, path));
            }
            if (member.IsEncapsulatedDefinition) owner = path;
            foreach (var child in member.Children) Collect(child, path + "." + child.Name, owner);
        }

        // How long a fitting is, from the face of its In to the face of its Out, in its own axes.
        Fitted? Measure(AssemblyStationSource at, string path)
        {
            var own = new AssemblyPathPorts(ir, path); var names = at.Reverse ? new[] { "Out", "In" } : ["In", "Out"]; var frames = names.Select(own.Own).ToArray();
            if (frames.Any(f => f is null)) { Fail(path, "fitting-ports", $"'{path}' stands at '{at.Path}.{at.Station}', so it needs an In and an Out, each a frame whose Z points out of it, with the Region of its face: Semantic In {{ DatumFrame Frame = ...; Region Face; }}.", at.Span); return null; }
            var (a, b) = (frames[0]!.Value, frames[1]!.Value); Vector3D Z(Transform3D f) { var z = f.Apply(new Vector3D(0, 0, 1)); return z / z.Length; }
            var through = b.Apply(Point3D.Origin) - a.Apply(Point3D.Origin); var length = through.Dot(Z(b));
            if ((Z(a) + Z(b)).Length > 1e-6 || length < 1e-6 || (through - Z(b) * length).Length > 1e-6)
            { Fail(path, "fitting-ports", $"'{path}' stands at '{at.Path}.{at.Station}', and its In and Out do not look away from each other along one line.", at.Span); return null; }
            var faces = names.Select(own.Face).ToArray();
            if (Array.FindIndex(faces, f => f is null) is >= 0 and var bare) { Fail(path, "fitting-ports", $"'{path}.{names[bare]}' has to publish one Region, the face that meets the pipe, so that the joint can be checked.", at.Span); return null; }
            return new(path, at, length, path + "." + faces[0], path + "." + faces[1], a, b);
        }

        // owner is the assembly whose layout holds the path; its frame is the layout's.
        AssemblyMemberSource Visit(AssemblyMemberSource member, string path, string parent, string owner)
        {
            if (member.AtStation is { } at) return Stand(member, at, path, parent, owner);
            if (member.IsEncapsulatedDefinition) owner = path;
            if (member.AlongPath is { } along) return Lay(member, along, path, parent, owner);
            return member with { Children = member.Children.Select(c => Visit(c, path + "." + c.Name, path, owner)).ToArray() };
        }

        AssemblyMemberSource Stand(AssemblyMemberSource member, AssemblyStationSource at, string path, string parent, string owner)
        {
            var ports = new AssemblyPathPorts(ir, owner, waiting); var route = at.Route.Evaluate(ports.Port, out var why);
            if (ports.Waits) return member;
            if (route is null) { Fail(path, "unresolved", $"'{path}' stands on '{at.Path}': {why}", at.Span); return member; }
            if (moves && ports.Any) { Fail(path, "moves", Moving(path, at.Path), at.Span); return member; }
            if (fittings[(owner, at.Path)].FirstOrDefault(f => f?.Path == path) is not { } fitted) return member;
            Point3D end; Vector3D travel; // where its far face is
            if (at.Station == "from") { travel = Unit((route.Steps.Count == 0 ? route.To : route.Steps[0].At) - route.From); end = route.From + travel * fitted.Length; }
            else if (at.Station == "to") { travel = Unit(route.To - (route.Steps.Count == 0 ? route.From : route.Steps[^1].Until ?? route.Steps[^1].At)); end = route.To; }
            else if (Path3Source.Locate(route, at.Route.Stations.Single(s => s.Name == at.Station), out var off) is { } place) { travel = place.Travel; end = place.At + travel * (fitted.Length / 2); }
            else { Fail(path, "station", $"Path3 '{at.Path}': {off}", at.Span); return member; }
            var hint = at.Up ?? new[] { new Vector3D(0, 0, 1), new Vector3D(0, 1, 0), new Vector3D(1, 0, 0) }.OrderBy(v => Math.Abs(v.Dot(travel))).First();
            var y = hint - travel * hint.Dot(travel);
            if (y.Length < 1e-9 * hint.Length) { Fail(path, "up-parallel", $"'{path}' lies along its own up direction at '{at.Path}.{at.Station}', so up does not say how it is turned. Give another.", at.Span); return member; }
            y /= y.Length; var x = y.Cross(travel);
            var there = Transform3D.FromRowMajor([x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, travel.X, travel.Y, travel.Z, 0, end.X, end.Y, end.Z, 1]);
            return member with
            {
                AtStation = null, Station = at.Path + "." + at.Station, PlacementAuthority = PlacementAuthority.AuthoredFrame,
                ExplicitTransform = new((fitted.OutFrame.Inverse() * there * World(owner) * World(parent).Inverse()).ToRowMajor()),
            };
        }

        AssemblyMemberSource Lay(AssemblyMemberSource member, AssemblyPathSource along, string path, string parent, string owner)
        {
            AssemblyMemberSource Refuse(string code, string message) { Fail(path, code, message, along.Span); return member; }

            var home = World(owner); var ports = new AssemblyPathPorts(ir, owner, waiting);
            var evaluated = along.Route.Evaluate(ports.Port, out var why); if (ports.Waits) return member;
            if (evaluated is not { } route) return Refuse("unresolved", $"'{path}' stands along '{along.Path}': {why}");
            if (moves && ports.Any) return Refuse("moves", Moving(path, along.Path));
            foreach (var (end, place) in new[] { ("from", along.Route.From), ("to", along.Route.To) })
            {
                if (!place.IsPort) continue;
                var start = end == "from"; var frame = ports.Port(place.Port!)!.Value; var z = Unit(frame.Apply(new Vector3D(0, 0, 1)));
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

            // What stands on the path takes its length from the pipe.
            var here = fittings.GetValueOrDefault((owner, along.Path)) ?? []; if (here.Any(f => f is null)) return member;
            Fitted? first = here.FirstOrDefault(f => f!.At.Station == "from"), last = here.FirstOrDefault(f => f!.At.Station == "to"); var inline = new List<(Fitted Fitting, Point3D At, Vector3D Travel)>();
            if (here.GroupBy(f => f!.At.Station).FirstOrDefault(g => g.Count() > 1) is { } twice) return Refuse("station-taken", $"{string.Join(" and ", twice.Select(f => $"'{f!.Path}'"))} stand at the same place, '{along.Path}.{twice.Key}'.");
            foreach (var fitting in here.Where(f => f != first && f != last))
            {
                if (Path3Source.Locate(route, along.Route.Stations.Single(s => s.Name == fitting!.At.Station), out var gone) is not { } place) return Refuse("station", $"Path3 '{along.Path}': {gone}");
                inline.Add((fitting!, place.At, place.Travel));
            }
            if (inline.Count > 0 && !along.IsRun) return Refuse("fitting-in-tube", $"'{path}' is bent in one piece, and '{inline[0].Fitting.Path}' stands in the middle of it. Make it a run of pipes, as <Assembly {path.Split('.')[^1]} = ...>.");
            foreach (var (fitting, start) in new[] { (first, true), (last, false) })
            {
                if (fitting is null) continue;
                var next = route.Steps.Count == 0 ? start ? route.To : route.From : start ? route.Steps[0].At : route.Steps[^1].Until ?? route.Steps[^1].At; var from = start ? route.From : route.To;
                if ((next - from).Length <= fitting.Length + 1e-6) return Refuse("fitting-long", FormattableString.Invariant($"'{fitting.Path}' is {fitting.Length:0.###} mm long, and '{along.Path}' is straight for only {(next - from).Length:0.###} mm at its {(start ? "start" : "end")}."));
                from += Unit(next - from) * fitting.Length; route = start ? route with { From = from } : route with { To = from };
            }

            // The parts whose ports it runs between, as far as those are ports.
            var ends = new[] { along.Route.From, along.Route.To }.Where(p => p.Port is not null).Select(p => ports.Part(p.Port!)).Concat(here.Select(f => f!.Path)).ToArray();
            if (along.IsRun) return Run();
            var (local, origin, zAxis, yAxis) = route.InOwnAxes();
            if ((along.Sweep with { Path = local }).Plan(out var why2) is not { } plan) return Refuse("unbendable", $"'{path}' cannot be bent along '{along.Path}'{Less()}: {why2}");
            Join([first is not null ? (first.OutFace, null) : Branch(along.Route.From) is { } root ? (root, null) : null, (path, "")], [(path, ""), last is not null ? (last.InFace, null) : Branch(along.Route.To) is { } tip ? (tip, null) : null]);
            var x = yAxis.Cross(zAxis);
            // Tubes bent alike are one definition, whatever their corners are called.
            var shape = local with { Steps = local.Steps.Select((s, i) => s with { Name = "Turn" + (i + 1) }).ToArray() };
            var own = Transform3D.FromRowMajor([x.X, x.Y, x.Z, 0, yAxis.X, yAxis.Y, yAxis.Z, 0, zAxis.X, zAxis.Y, zAxis.Z, 0, origin.X, origin.Y, origin.Z, 1]);
            var bends = Path3Geometry.Bends(plan.Operations, out var tail); var prefix = member.DefinitionIdentity[..^1];
            return member with
            {
                AlongPath = null, DefinitionIdentity = prefix + (prefix.EndsWith('<') ? "" : ", ") + along.Parameter + ": " + shape.Write() + ">",
                ExplicitTransform = new((own * home * World(parent).Inverse()).ToRowMajor()), PlacementAuthority = PlacementAuthority.AuthoredFrame,
                Centreline = new(plan.Operations, along.Sweep.DiameterMm / 2, ends),
                Bent = new(along.Path, along.Section, along.Sweep.DiameterMm, along.Sweep.WallMm, Math.Round(plan.TotalWireLengthMm, 6), bends, tail),
            };

            // A branch starts at a face of a fitting on another path, and is welded to it like to one of its own.
            string? Branch(Path3Place place) => place.Port is { } port && ports.FittingFace(port) is { } face ? face : null;
            string Less() => first is null && last is null ? "" : $", shortened by {string.Join(" and ", new[] { first, last }.Where(f => f is not null).Select(f => FormattableString.Invariant($"'{f!.Path}' ({f.Length:0.###} mm)")))}";

            // Side by side, each Out with the In after it.
            void Join(IReadOnlyList<(string Path, string? End)?> outs, IReadOnlyList<(string Path, string? End)?> ins)
            {
                var called = path[(path.IndexOf('.') + 1)..]; var number = 0;
                foreach (var (a, b) in outs.Zip(ins))
                    if (a is { } x && b is { } y)
                        welds.Add(new(called + ".Weld" + ++number, AssemblyContactKind.Welded, [x.Path], [y.Path], null, null, null, along.Span)
                        { AEnd = x.End == "" ? "End" : x.End, BEnd = y.End == "" ? "Start" : y.End, Weld = new(null, null, AssemblyWeldKind.Butt, null), IsInner = true });
            }

            AssemblyMemberSource Run()
            {
                if ((along.Sweep with { Path = route }).Plan(out var why, ring: true) is not { } plan) return Refuse("unbendable", $"'{path}' cannot be laid along '{along.Path}'{Less()}: {why}");
                var toParent = home * World(parent).Inverse(); double outer = along.Sweep.DiameterMm, wall = along.Sweep.WallMm; var size = FormattableString.Invariant($"diameter: {outer:0.#########}mm, wall: {wall:0.#########}mm");
                var pieces = new List<AssemblyMemberSource>(); AssemblyMemberSource pipe = member.Children.Single(c => c.Name == "Pipe"), elbow = member.Children.Single(c => c.Name == "Elbow");
                // Pipes, elbows and fittings in order, each with the two sides that a joint names.
                var chain = new List<((string Path, string? End) In, (string Path, string? End) Out)>(); if (first is not null) chain.Add(((first.InFace, null), (first.OutFace, null))); else if (Branch(along.Route.From) is { } root) chain.Add(((root, null), (root, null)));
                var left = inline.ToList(); string? wrong = null;
                foreach (var operation in plan.Operations)
                {
                    if (operation is WireBendAir bend)
                    {
                        var angle = Math.Round(bend.AngleRadians * 180 / Math.PI, 9);
                        Piece(elbow, bend.Name, operation.Input.Position, bend.PlaneNormal.ToVector(), FormattableString.Invariant($", bend: {bend.RadiusMm:0.#########}mm, angle: {angle:0.#########}deg"), p => p with { Fitting = new($"Elbow<{size}>", outer, wall, angle, bend.RadiusMm) });
                        continue;
                    }
                    var at = operation.Input.Position; var way = operation.Input.Tangent.ToVector(); var done = 0d;
                    foreach (var (fitting, middle, _) in inline.Where(f => { var d = f.At - at; var s = d.Dot(way); return (d - way * s).Length < 1e-6 && s > -1e-6 && s < operation.LengthMm + 1e-6; }).OrderBy(f => (f.At - at).Dot(way)).ToArray())
                    {
                        left.RemoveAll(f => f.Fitting == fitting); var from = (middle - at).Dot(way) - fitting.Length / 2; var room = Math.Min(from - done, operation.LengthMm - from - fitting.Length);
                        if (room < -1e-6) { wrong ??= FormattableString.Invariant($"'{fitting.Path}' is {fitting.Length:0.###} mm long, and needs {-room:0.###} mm more straight pipe on one side of '{fitting.At.Path}.{fitting.At.Station}'."); break; }
                        Straight(done, from); chain.Add(((fitting.InFace, null), (fitting.OutFace, null))); done = from + fitting.Length;
                    }
                    Straight(done, operation.LengthMm);

                    void Straight(double from, double to)
                    {
                        var length = Math.Round(to - from, 9); if (length < 1e-6) return;
                        var area = Math.PI * wall * (outer - wall); var square = new AssemblyMemberEnd(AssemblyEndCutKind.Square, 0);
                        Piece(pipe, "Pipe" + (pieces.Count(p => p.Member is not null) + 1), at + way * from, operation.Input.Up.ToVector(), FormattableString.Invariant($", length: {length:0.#########}mm"),
                            p => p with { Member = new(along.Path, $"Pipe<{size}>", length, length, length, square, square, area, area * length, wall) { AroundStartMm = Math.PI * outer, AroundEndMm = Math.PI * outer } });
                    }

                    void Piece(AssemblyMemberSource like, string name, Point3D start, Vector3D y, string arguments, Func<AssemblyMemberSource, AssemblyMemberSource> finish)
                    {
                        if (pieces.Any(p => p.Name == name)) wrong ??= $"'{path}' has a corner called '{name}', which is the name of one of its pipes. Call the corner something else.";
                        var z = operation.Input.Tangent.ToVector(); var x = y.Cross(z);
                        pieces.Add(finish(like with
                        {
                            Name = name, PlacementAuthority = PlacementAuthority.AuthoredFrame, DefinitionIdentity = like.DefinitionIdentity[..(like.DefinitionIdentity.IndexOf('<') + 1)] + size + arguments + ">",
                            ExplicitTransform = new([x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, start.X, start.Y, start.Z, 1]),
                        }));
                        chain.Add(((path + "." + name, "Start"), (path + "." + name, "End")));
                    }
                }
                if (wrong is not null) return Refuse(wrong.Contains("a corner called", StringComparison.Ordinal) ? "run-name" : "fitting-long", wrong);
                if (left.Count > 0) return Refuse("fitting-in-bend", $"'{left[0].Fitting.Path}' stands where '{along.Path}' bends. Move '{left[0].Fitting.At.Station}' along to the straight.");
                if (pieces.Count == 0) return Refuse("run-empty", $"what stands on '{along.Path}' leaves no pipe for '{path}'.");
                if (last is not null) chain.Add(((last.InFace, null), (last.OutFace, null))); else if (Branch(along.Route.To) is { } tip) chain.Add(((tip, null), (tip, null)));
                // A path that ends where it starts is a ring, and one more weld closes it.
                if (WireFormBRepMaterializer.Closes(plan)) chain.Add(chain[0]);
                Join(chain.SkipLast(1).Select(c => ((string, string?)?)c.Out).ToArray(), chain.Skip(1).Select(c => ((string, string?)?)c.In).ToArray());
                return member with
                {
                    AlongPath = null, Children = pieces, ExplicitTransform = new(toParent.ToRowMajor()), Centreline = new(plan.Operations, outer / 2, ends),
                    Run = new(along.Path, along.Section, outer, wall, Math.Round(plan.TotalWireLengthMm, 6), pieces.Count(p => p.Member is not null), pieces.Count(p => p.Fitting is not null), pieces[0].Name, pieces[^1].Name),
                };
            }
        }

        static Vector3D Unit(Vector3D v) => v / v.Length;
        static string Moving(string path, string line) => $"'{path}' stands along '{line}', which starts from the ports of placed parts, and this assembly has a joint that moves. A path to moving parts is not supported.";
        Transform3D World(string path) => Transform3D.FromRowMajor((ir.Instances.Single(i => i.Path.ToString() == path).ResolvedTransform ?? AssemblyTransform.Identity).Matrix);
    }
}

/// <summary>The published frames that a path of an assembly may name, in the axes of that assembly.</summary>
/// <param name="owner">The assembly whose layout holds the path; its frame is the layout's.</param>
/// <param name="waiting">Parts that do not have their place yet.</param>
internal sealed class AssemblyPathPorts(AssemblyIr ir, string owner, IReadOnlySet<string>? waiting = null)
{
    private readonly Dictionary<string, Transform3D?> ports = new(StringComparer.Ordinal);
    // An assembly may name the ports of its own parts, however closed it is to others.
    private readonly AssemblyInstanceIr[] open = ir.Instances.Select(i => owner == i.Path.ToString() || owner.StartsWith(i.Path + ".", StringComparison.Ordinal) ? i with { IsEncapsulatedDefinition = false } : i).ToArray();
    private readonly Transform3D toHome = Transform3D.FromRowMajor((ir.Instances.Single(i => i.Path.ToString() == owner).ResolvedTransform ?? AssemblyTransform.Identity).Matrix).Inverse();

    internal bool Any => ports.Count > 0;
    /// <summary>A port was asked for whose part has no place yet.</summary>
    internal bool Waits { get; private set; }

    internal static AssemblyInstanceIr[] Open(IEnumerable<AssemblyInstanceIr> instances) => instances.Select(i => i.IsEncapsulatedDefinition ? i with { IsEncapsulatedDefinition = false } : i).ToArray();

    /// <summary>A port of the owner itself.</summary>
    internal Transform3D? Own(string name) => Frame(owner + "." + name);

    /// <summary>The one Region that a port of the owner publishes, from the owner on.</summary>
    internal string? Face(string name)
    {
        if (!AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(owner + "." + name), open, out var reference)) return null;
        var regions = reference!.Value.ExposedMembers.Values.Where(v => v.Capabilities.Supports<BoundaryRegionCapability>()).ToArray();
        return regions.Length == 1 ? name + "." + regions[0].ExposedName : null;
    }

    internal Transform3D? Port(string name)
    {
        if (!ports.TryGetValue(name, out var frame)) ports[name] = frame = new[] { owner + "." + name, name }.Select(Frame).FirstOrDefault(f => f is not null);
        if (frame is not null && waiting is not null && Part(name) is var part && waiting.Any(w => part == w || part.StartsWith(w + ".", StringComparison.Ordinal) || w.StartsWith(part + ".", StringComparison.Ordinal))) Waits = true;
        return frame;
    }

    /// <summary>The one Region of a port, in full, when the port is that of a fitting on a path.</summary>
    internal string? FittingFace(string name)
    {
        var full = new[] { owner + "." + name, name }.First(f => Frame(f) is not null); var part = Part(name);
        if (open.Single(i => i.Path.ToString() == part).Station is null && !open.Any(i => i.Station is not null && part.StartsWith(i.Path + ".", StringComparison.Ordinal))
            || !AssemblyM0Compiler.TryResolve(AssemblyPath.Parse(full), open, out var reference)) return null;
        var regions = reference!.Value.ExposedMembers.Values.Where(v => v.Capabilities.Supports<BoundaryRegionCapability>()).ToArray();
        return regions.Length == 1 ? full + "." + regions[0].ExposedName : null;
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
