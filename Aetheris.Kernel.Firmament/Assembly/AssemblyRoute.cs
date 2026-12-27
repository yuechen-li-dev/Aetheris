using System.Globalization;
using System.Text;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <param name="Source">The document with the corners in it. Null when no route was found or it does not compile.</param>
/// <param name="Lines">The corners as written.</param>
/// <param name="Notes">What was left out of account.</param>
/// <param name="LeastMm">The least distance from the finished pipe to anything it was kept away from, and Nearest what that is.</param>
public sealed record AssemblyRouteResult(string? Source, IReadOnlyList<string> Lines, double LengthMm, double ClearanceMm, double? LeastMm, string? Nearest, IReadOnlyList<string> Notes, string? Error);

/// <summary>
/// Finds corners for a <c>Path3</c> and writes them into its source. This is a tool for the author, not part of a build: what it leaves
/// behind are ordinary corners, which stay where they are until someone changes them.
/// </summary>
public static class AssemblyRoute
{
    /// <summary>What an elbow costs, in diameters of straight pipe.</summary>
    private const double ElbowInDiameters = 20;

    /// <param name="path">As <c>lines.Supply</c>, or <c>Loop.lines.Supply</c> when more than one assembly has such a path.</param>
    /// <param name="clearanceMm">Null for what the assembly requires of the pipe with a Clearance.</param>
    /// <param name="between">Two steps of the path, or from and to. What is outside them stays.</param>
    /// <param name="aboveMm">Nothing of the pipe goes below this height of the layout.</param>
    public static AssemblyRouteResult Find(string file, string path, double? clearanceMm = null, (string A, string B)? between = null, double? aboveMm = null)
    {
        file = Path.GetFullPath(file); var text = File.ReadAllText(file); var notes = new List<string>();
        AssemblyRouteResult Fail(string why) => new(null, [], 0, clearanceMm ?? 0, null, null, notes, why);

        // The path as it is written.
        var name = path.Split('.'); if (name.Length is not (2 or 3)) return Fail($"'{path}' does not name a path. Write it as lines.Supply.");
        var found = (from owner in FirmamentSyntaxParser.Parse(text).Document.Statements.OfType<DeclarationSyntax>().Where(d => d is { Type.Name.Text: "Assembly" or "Subassembly", Body: not null })
                     where name.Length == 2 || owner.Name?.Text == name[0]
                     from layout in owner.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d is { Type.Name.Text: "Struct", Body: not null } && d.Name?.Text == name[^2])
                     from drawn in layout.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d is { Type.Name.Text: "Path3", Body: not null } && d.Name?.Text == name[^1])
                     select (Owner: owner.Name!.Text, Path: drawn)).ToArray();
        if (found.Length == 0) return Fail($"there is no Path3 '{path}' in a Concept Struct of an assembly of this file.");
        if (found.Length > 1) return Fail($"'{path}' is in {string.Join(" and in ", found.Select(f => f.Owner))}. Say which, as {found[0].Owner}.{name[^2]}.{name[^1]}.");
        var (home, declared) = found[0]; var reference = name[^2] + "." + name[^1];
        var steps = declared.Body!.Statements.OfType<DeclarationSyntax>().Where(d => d.Name is not null && d.Type.Name.Text != "Station").ToArray();
        var stationed = declared.Body.Statements.OfType<DeclarationSyntax>().Where(d => d.Type.Name.Text == "Station").ToArray();
        var fields = declared.Body.Statements.OfType<FieldSyntax>().ToArray();
        FieldSyntax? Field(string key) => fields.FirstOrDefault(f => FirmamentSyntaxFields.SameField(f.Name.Text, key));
        if (Field("From") is not { } fromField || Field("To") is not { } toField) return Fail($"Path3 '{path}' needs from and to.");
        var (a, b) = between ?? ("from", "to");
        int Place(string step) => step == "from" ? -1 : step == "to" ? steps.Length : Array.FindIndex(steps, s => s.Name!.Text == step) is >= 0 and var i ? i : -2;
        if (new[] { a, b }.FirstOrDefault(s => Place(s) == -2) is { } unknown) return Fail($"Path3 '{path}' has no step '{unknown}'.");
        int first = Place(a), last = Place(b);
        if (first >= last) return Fail($"'{a}' has to come before '{b}' on the path.");
        if (steps[Math.Max(first, 0)..Math.Min(last + 1, steps.Length)].FirstOrDefault(s => s.Type.Name.Text == "Follow") is { } follow)
            return Fail($"'{follow.Name!.Text}' is a Follow, which a route would lose or could not start from. Route a part of the path that has only corners, with --between.");

        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        // The assembly without what goes along the path, and without other paths that do not work yet.
        var routed = new List<(string Path, string Owner, AssemblyPathSource Along, double Required)>(); string? trouble = null;
        AssemblySource? Without(AssemblySource source, List<AssemblyDiagnostic> diagnostics)
        {
            Collect(source.Root, source.Root.Name, source.Root.Name, []);
            if (routed.Count == 0) { trouble = $"nothing stands along '{reference}'. Place a pipe or tube on it first, so that its size and bends are known."; return null; }
            var away = routed.Select(r => r.Path).ToHashSet(StringComparer.Ordinal);
            while (true)
            {
                var refused = new List<string>(); var said = new List<AssemblyDiagnostic>();
                if (AssemblyPaths.Resolve(Prune(source, away), said, refused) is { } laid) { diagnostics.AddRange(said); return laid; }
                if (refused.Count == 0) { diagnostics.AddRange(said); return null; }
                foreach (var other in refused.Where(away.Add)) notes.Add($"'{other}' could not be placed and was left out of account.");
            }
        }
        void Collect(AssemblyMemberSource member, string at, string owner, IReadOnlyList<(string Scope, AssemblyClearanceSource Clearance)> required)
        {
            if (member.IsEncapsulatedDefinition) owner = at;
            required = [.. required, .. member.Clearances.Select(c => (at, c))];
            if (member.AlongPath is { } along && along.Path == reference && Named(member, owner))
                routed.Add((at, owner, along, required.Where(r => r.Scope + "." + r.Clearance.Of == at).Select(r => r.Clearance.RequiredMm).DefaultIfEmpty(-1).Max()));
            foreach (var child in member.Children) Collect(child, at + "." + child.Name, owner, required);
        }
        // Two assemblies may each have a path of this name. A part belongs to the one whose tree it is in.
        bool Named(AssemblyMemberSource member, string owner) => name.Length == 2 || owners.GetValueOrDefault(owner, home) == home;
        var parsed = AssemblyM0Parser.ParseGraph(Modules.FirmamentModuleGraph.Load(text, file));
        if (!parsed.IsSuccess) return Fail(Messages(parsed.Diagnostics));
        Owners(parsed.Source!.Root, parsed.Source.Root.Name);
        var pruned = new AssemblyM1Pipeline { LayPaths = Without }.CompileText(text, file);
        if (pruned is not { Ir: { } ir, Geometry: { } geometry }) return Fail(trouble ?? Messages(pruned.Diagnostics));

        // What cannot be built would be routed through.
        var hollow = ir.Instances.Where(i => i.Kind == AssemblyInstanceKind.Part && !geometry.InstanceBodies.ContainsKey(i.StableId)).Select(i => i.Path.ToString()).ToArray();
        if (hollow.Length > 0 && Messages(pruned.Diagnostics) is { Length: > 0 } unbuilt) return Fail($"{string.Join(", ", hollow)} could not be built.\n{unbuilt}");
        foreach (var part in hollow) notes.Add($"'{part}' has no solid and was left out of account.");

        var sweep = routed.Select(r => r.Along.Sweep).MaxBy(s => s.DiameterMm)!; var radius = sweep.DiameterMm / 2;
        var bend = routed.Max(r => r.Along.Sweep.BendMm ?? 0); if (bend <= 0) return Fail($"what stands along '{reference}' states no bend radius.");
        var clearance = clearanceMm ?? routed.Max(r => r.Required);
        if (clearance < 0) return Fail($"how much room the pipe needs is not said. Add --clearance 30mm, or write Require Clear => Clearance({routed[0].Path.Split('.')[^1]}) >= 30mm; into the assembly.");
        clearanceMm = clearance; var need = radius + clearance; var step = sweep.DiameterMm >= 10 ? 1 : 0.1;

        // A Station on what is replaced can stay where it is measured from an end that is straight to begin with.
        var written_ = routed[0].Along.Route; double held = 0, heldAtEnd = 0; DeclarationSyntax? firstBefore = null;
        var lengths = AssemblyPaths.Lengths(parsed.Source, reference, out var unmeasured); if (unmeasured is not null) return Fail(unmeasured);
        double Long(string station) => lengths.Where(l => l.Station == station && routed.Any(r => r.Owner == l.Owner)).Select(l => l.LengthMm).DefaultIfEmpty(0).Max();
        foreach (var station in written_.Stations.Where(s => s.Leg > first && s.Leg <= last))
        {
            var reach = station.DistanceMm + Long(station.Name) / 2; var here = stationed.First(d => d.Name!.Text == station.Name);
            if (!station.Before && station.Leg == first + 1 && first < 0 && firstBefore is null) held = Math.Max(held, reach);
            else if (station.Before && station.Leg == last && last == steps.Length) { heldAtEnd = Math.Max(heldAtEnd, reach); firstBefore ??= here; }
            else return Fail($"Station '{station.Name}' stands on a part of the path that would be replaced. Route the rest with --between, or measure it from an end of the path: after on the first straight, before on the last.");
        }
        if (first < 0) held = Math.Max(held, Long("from")); if (last == steps.Length) heldAtEnd = Math.Max(heldAtEnd, Long("to"));

        // The ends and the corners that stay, where every occurrence of the assembly has them.
        var route = written_ with { Stations = [] }; var kept = route.Steps.Where((_, i) => i <= first || i >= last).ToArray();
        Path3Geometry? drawnPath = null; AssemblyPathPorts? ports = null;
        foreach (var owner in routed.Select(r => r.Owner).Distinct())
        {
            var here = new AssemblyPathPorts(ir, owner);
            if ((route with { Steps = kept }).Evaluate(here.Port, out var why) is not { } evaluated) return Fail($"'{path}': {why}");
            if (drawnPath is not null && drawnPath.Write() != evaluated.Write()) return Fail($"'{path}' has its ends in different places in different occurrences of '{home}', so no one route fits them all.");
            drawnPath ??= evaluated; ports ??= here;
        }

        var surfaces = new AssemblyContactGeometry(ir, geometry); var distances = new AssemblyDistances(ir, geometry, surfaces); var obstacles = new List<RouteObstacle>();
        foreach (var run in routed.DistinctBy(r => r.Owner))
        {
            var toHome = Transform3D.FromRowMajor(ir.Instances.Single(i => i.Path.ToString() == run.Owner).ResolvedTransform!.Matrix); var home_ = toHome.Inverse();
            var here = new AssemblyPathPorts(ir, run.Owner); var ends = new[] { route.From, route.To }.Select(p => p.Port is null ? null : here.Part(p.Port)).ToArray();
            foreach (var piece in distances.Pieces(alsoWithoutSolid: false))
            {
                var at = piece.Path.ToString();
                if (lengths.Any(l => l.Owner == run.Owner && AssemblyClearance.Within(piece, l.Part))) continue;
                if (Touched(run.Owner, at) && !ends.Any(e => e is not null && AssemblyClearance.Within(piece, e))) continue;
                if (distances.To(piece) is not { } to) { notes.Add($"'{at}' has no solid that can be meshed and was left out of account."); continue; }
                // A branch starts at a fitting of this path, and round that the two pipes are still parting.
                foreach (var (middle, room) in piece.Centreline is { } branch ? distances.Shared(lengths.Where(l => l.Owner == run.Owner).Select(l => l.Part).ToArray(), branch.EndsAt, need + branch.RadiusMm) : [])
                { var there = to; to = p => Math.Max(there(p), room + need - (p - middle).Length); }
                var obstacle = Obstacle(piece, to, toHome, home_);
                foreach (var (place, end) in new[] { (route.From, 0), (route.To, 1) })
                {
                    if (!place.IsPort || !AssemblyClearance.Within(piece, ends[end]!)) continue;
                    var frame = here.Port(place.Port!)!.Value; var p = frame.Apply(Point3D.Origin); var z = Unit(frame.Apply(new Vector3D(0, 0, 1)));
                    // It leaves its machine when it is as far from it as from anything else.
                    var s = 0d; for (var tries = 0; tries < 400; tries++) { var lack = need + 2 * AssemblyRouter.Doubt - obstacle.Distance(p + z * s); if (lack <= 0) break; s += Math.Max(lack, 0.5); if (tries == 399) s = double.NaN; }
                    if (double.IsNaN(s)) return Fail($"straight in front of '{place.Port}' the pipe never gets {clearance.ToString("0.###", CultureInfo.InvariantCulture)} mm away from '{at}'.");
                    obstacle.Leaves.Add((p, z, s));
                }
                obstacles.Add(obstacle);
            }
        }

        double Leave(Point3D p) => obstacles.SelectMany(o => o.Leaves).Where(l => (l.From - p).Length < 1e-6).Select(l => l.Length).DefaultIfEmpty(0).Max();
        var before = new List<Point3D>(); var after = new List<Point3D>(); // Corners that slanted ports add.
        var startStep = first >= 0 ? drawnPath!.Steps[first] : null; var endStep = last < steps.Length ? drawnPath!.Steps[first + 1] : null;
        var start = End(startStep, route.From, drawnPath!.From, first <= 0 ? drawnPath.From : Last(drawnPath.Steps[first - 1]), 1, before, out var bad);
        if (bad is not null) return Fail(bad);
        var stop = End(endStep, route.To, drawnPath.To, endStep is null || first + 2 >= drawnPath.Steps.Count ? drawnPath.To : drawnPath.Steps[first + 2].At, -1, after, out bad);
        if (bad is not null) return Fail(bad);
        if (aboveMm is { } floor && new[] { start.At, stop.At }.FirstOrDefault(p => p.Z - radius < floor - 1e-6) is var low && low.Z - radius < floor - 1e-6)
            return Fail(Inv($"the pipe has to pass [{low.X:0.#}, {low.Y:0.#}, {low.Z:0.#}], where it is not above {floor:0.###} mm."));
        var router = new AssemblyRouter(obstacles, need, bend, ElbowInDiameters * sweep.DiameterMm, step, (aboveMm ?? double.NegativeInfinity) + radius);
        foreach (var (end, port, word) in new[] { (start, drawnPath.From, "leaves"), (stop, drawnPath.To, "arrives at") })
            if (router.Blocked(end.At, end.At) is { } near && !(end.At == port && obstacles.Any(o => o.Name == near && o.Leaves.Count > 0)))
                return Fail(Inv($"where the route {word} [{end.At.X:0.#}, {end.At.Y:0.#}, {end.At.Z:0.#}], '{near}' is nearer than {clearance:0.###} mm."));
        if (router.Find(start, stop, out var none) is not { } points) return Fail(Inv($"with {clearance:0.###} mm of clearance and bends of {bend:0.###} mm, ") + none);

        // Corners in words of the ports where they line up with them, so that they move along when a machine does.
        var corners = before.Concat(points.Skip(1).SkipLast(1)).Concat(after).ToArray(); var taken = kept.Select(s => s.Name).Concat(["from", "to"]).ToHashSet(StringComparer.Ordinal);
        var all = new[] { startStep?.At ?? drawnPath.From }.Concat(corners).Append(endStep?.At ?? drawnPath.To).ToArray();
        var lines = corners.Select((p, i) => $"Corner {Name(all[i + 2] - p)} {{ at: {At(p, i)} }}").ToArray();
        var written = Write(); var compiled = new AssemblyM1Pipeline { LayPaths = Lenient }.CompileText(written, file);
        var known = pruned.Diagnostics.Select(d => d.Code + d.Message).ToHashSet(StringComparer.Ordinal);
        var wrong = compiled.Diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error && !known.Contains(d.Code + d.Message)).ToArray();
        if (wrong.Length > 0 || compiled.Ir is null) return Fail("a route was found, but the assembly does not compile with it, so nothing is written.\n" + Messages(compiled.Diagnostics) + "\n" + string.Join("\n", lines)) with { Lines = lines };
        var (least, nearest) = Measure(compiled.Ir);
        return new(written, lines, compiled.Ir.Instances.Single(i => i.Path.ToString() == routed[0].Path).Centreline!.Operations.Sum(o => o.LengthMm), clearance, least, nearest, notes, null);

        AssemblySource? Lenient(AssemblySource source, List<AssemblyDiagnostic> diagnostics)
        {
            var away = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                var refused = new List<string>(); var said = new List<AssemblyDiagnostic>();
                var laid = AssemblyPaths.Resolve(Prune(source, away), said, refused);
                if (laid is not null || refused.Count == 0 || refused.Any(r => routed.Any(x => x.Path == r))) { diagnostics.AddRange(said); return laid; }
                away.UnionWith(refused);
            }
        }

        void Owners(AssemblyMemberSource member, string at)
        {
            if (member.IsEncapsulatedDefinition) { var id = member.DefinitionIdentity; id = id.Contains('<') ? id[..id.IndexOf('<')] : id; owners[at] = id.EndsWith(home, StringComparison.Ordinal) ? home : id; }
            else if (!at.Contains('.')) owners[at] = parsed.Source!.Name;
            foreach (var child in member.Children) Owners(child, at + "." + child.Name);
        }

        bool Touched(string owner, string piece)
        {
            // Clamps and the like, which the assembly says touch the pipe.
            foreach (var (scope, root, contacts) in Contacts(parsed.Source!, owner))
                foreach (var contact in contacts)
                {
                    bool Is(string side, string part) { return (Full(scope, root, side) + ".").StartsWith(part + ".", StringComparison.Ordinal); }
                    foreach (var (x, y) in new[] { (contact.A, contact.B), (contact.B, contact.A) })
                        if (x.Any(s => routed.Any(r => r.Owner == owner && Is(s, r.Path))) && y.Any(s => Is(s, piece))) return true;
                }
            return false;
        }

        RouteEnd End(Path3Step? corner, Path3Place place, Point3D at, Point3D beyond, int way, List<Point3D> added, out string? wrong_)
        {
            wrong_ = null;
            if (corner is not null)
            {
                // The leg that stays gives the direction, and what its other bend takes is not ours.
                var leg = (corner.At - beyond) * way; var there = way > 0 ? first - 1 : first + 2; var room = leg.Length;
                if (there >= 0 && there < drawnPath!.Steps.Count && drawnPath.Steps[there] is { Until: null } other)
                {
                    var past = way > 0 ? there == 0 ? drawnPath.From : Last(drawnPath.Steps[there - 1]) : there + 1 == drawnPath.Steps.Count ? drawnPath.To : drawnPath.Steps[there + 1].At;
                    room -= AssemblyRouter.Corner(Unit((other.At - past) * way), Unit(leg), other.RadiusMm ?? bend, double.MaxValue) ?? 0;
                }
                return new(corner.At, Unit(leg), true, corner.RadiusMm ?? bend, room, 0);
            }
            var fitted = way > 0 ? held : heldAtEnd; if (fitted > 0) fitted += bend;
            if (!place.IsPort) return new(at, null, false, bend, 0, fitted);
            var z = Unit(ports!.Port(place.Port!)!.Value.Apply(new Vector3D(0, 0, 1))); var leaves = Leave(at);
            if (new[] { z.X, z.Y, z.Z }.Any(c => Math.Abs(Math.Abs(c) - 1) < 1e-9)) return new(at, Snap(z) * way, false, bend, 0, Math.Max(leaves, fitted));
            // A slanted port gets a corner straight in front of it, and from there it goes along the axes.
            var length = Math.Ceiling(Math.Max(Math.Max(leaves, fitted), 1.8 * bend) / step) * step; var turn = at + z * length; added.Add(turn);
            if (router_(at + z * Math.Min(leaves, length), turn) is { } near) wrong_ = Inv($"straight in front of '{place.Port}', '{near}' is nearer than {clearance:0.###} mm.");
            return new(turn, z * way, true, bend, length, 0);
        }
        string? router_(Point3D p, Point3D q) => new AssemblyRouter(obstacles, need, bend, 0, step, double.NegativeInfinity).Blocked(p, q);

        RouteObstacle Obstacle(Aetheris.Kernel.Firmament.Assembly.AssemblyInstanceIr piece, Func<Point3D, double> to, Transform3D toWorld, Transform3D toLayout)
        {
            var place = Transform3D.FromRowMajor(piece.ResolvedTransform!.Matrix) * toLayout; var planes = new List<(int, double, int)>(); var points = new List<Point3D>(); var grown = 0d;
            if (piece.Centreline is { } line)
            {
                foreach (var o in line.Operations) for (var i = 0; i <= 8; i++) points.Add(place.Apply(AssemblyClearance.At(o, i / 8d)));
                // Between two of nine points an arc is out by less than this.
                grown = line.RadiusMm + line.Operations.OfType<WireBendAir>().Select(x => x.RadiusMm * (1 - Math.Cos(x.AngleRadians / 16))).DefaultIfEmpty(0).Max();
            }
            else
            {
                var areas = new Dictionary<(int, long, int), double>();
                foreach (var t in distances.Mesh(piece)!.Triangles)
                {
                    Point3D p = place.Apply(t.A), q = place.Apply(t.B), r = place.Apply(t.C); points.AddRange([p, q, r]); var n = place.Apply(t.Normal); var size = (q - p).Cross(r - p).Length / 2;
                    for (var axis = 0; axis < 3; axis++)
                        if (Math.Abs(axis switch { 0 => n.X, 1 => n.Y, _ => n.Z }) is > 1 - 1e-9)
                        { var key = (axis, (long)Math.Round((axis switch { 0 => p.X, 1 => p.Y, _ => p.Z }) * 1e4), (axis switch { 0 => n.X, 1 => n.Y, _ => n.Z }) > 0 ? 1 : -1); areas[key] = areas.GetValueOrDefault(key) + size; }
                }
                // The middle of a round opening that the pipe fits through.
                var body = geometry.DefinitionBodies[piece.DefinitionIdentity];
                foreach (var face in body.Topology.Faces)
                    if (body.TryGetFaceSurfaceGeometry(face.Id, out var surface) && surface?.Cylinder is { } hole && hole.Radius > need)
                    {
                        var n = place.Apply(hole.Axis.ToVector()); var o = place.Apply(hole.Origin);
                        if (Math.Abs(n.X) < 1e-9) planes.Add((0, o.X, 0)); if (Math.Abs(n.Y) < 1e-9) planes.Add((1, o.Y, 0)); if (Math.Abs(n.Z) < 1e-9) planes.Add((2, o.Z, 0));
                    }
                // Openings are bounded by large faces. The small ones would only fill the grid.
                planes.AddRange(areas.GroupBy(x => x.Key.Item1).SelectMany(g => g.OrderByDescending(x => x.Value).ThenBy(x => x.Key.Item2).Take(12)).Select(x => (x.Key.Item1, x.Key.Item2 / 1e4, x.Key.Item3)));
            }
            // Another pipe may ask for more room round itself than this one does.
            var more = Math.Max(0, (from scope in ir.Instances from c in scope.Clearances
                                    where scope.Path + "." + c.Of == piece.Path.ToString() && (c.Against.Count == 0 || c.Against.Any(x => routed.Any(r => (r.Path + ".").StartsWith(scope.Path + "." + x + ".", StringComparison.Ordinal))))
                                    select c.RequiredMm).DefaultIfEmpty(0).Max() - clearance); grown += more;
            var (min, max) = AssemblyContactGeometry.Bounds(points); var g_ = new Vector3D(grown, grown, grown);
            return new(piece.Path.ToString(), p => to(toWorld.Apply(p)) - more, min - g_, max + g_, planes);
        }

        string Name(Vector3D on)
        {
            var name_ = Math.Abs(on.Z) >= Math.Max(Math.Abs(on.X), Math.Abs(on.Y)) - 1e-9 ? on.Z > 0 ? "Up" : "Down" : Math.Abs(on.X) >= Math.Abs(on.Y) - 1e-9 ? on.X > 0 ? "Right" : "Left" : on.Y > 0 ? "Back" : "Front";
            var unique = name_; for (var i = 2; !taken.Add(unique); i++) unique = name_ + i; return unique;
        }

        string At(Point3D p, int index)
        {
            Point3D? f = startStep is null && route.From.IsPort ? all[0] : null, t = endStep is null && route.To.IsPort ? all[^1] : null;
            if (index == 0 && f is { } port) return $"{route.From.Port}.At(0mm, 0mm, {N((p - port).Length)})";
            if (index == corners.Length - 1 && t is { } other) return $"{route.To.Port}.At(0mm, 0mm, {N((p - other).Length)})";
            string One(int axis, string letter)
            {
                double C(Point3D q) => axis switch { 0 => q.X, 1 => q.Y, _ => q.Z };
                foreach (var (end, near, port_) in new[] { (f, all[1], route.From.Port), (t, all[^2], route.To.Port) })
                {
                    if (end is not { } e) continue;
                    if (Math.Abs(C(p) - C(e)) < 1e-6) return $"{port_}.{letter}";
                    var off = C(near) - C(e); if (Math.Abs(C(p) - C(near)) < 1e-6) return $"{port_}.{letter} {(off < 0 ? "-" : "+")} {N(Math.Abs(off))}";
                }
                return N(C(p));
            }
            return $"Point3({One(0, "X")}, {One(1, "Y")}, {One(2, "Z")})";
        }

        string Write()
        {
            var after_ = first < 0 ? (StatementSyntax)fromField : steps[first]; var next = (StatementSyntax?)firstBefore ?? (last == steps.Length ? toField : steps[last]); var result = new StringBuilder(text);
            var added_ = 0; int Shift(int at) => at < next.Span.Start ? at : at + added_;
            var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n"; var line = text.LastIndexOf('\n', Math.Max(0, next.Span.Start - 1)) + 1; var lead = text[line..next.Span.Start];
            var insert = string.Concat(lines.Select(l => l + (string.IsNullOrWhiteSpace(lead) ? newline + lead : " "))); result.Insert(next.Span.Start, insert); added_ = insert.Length;
            // From the back, so what is in front keeps its place. A line that is left empty goes too.
            foreach (var gone in steps[(first + 1)..last].Reverse())
            {
                int from = gone.Span.Start, to = from + gone.Span.Length; while (to < text.Length && text[to] is ';' or ' ' or '\t') to++;
                var begins = text.LastIndexOf('\n', from - 1) + 1;
                if (string.IsNullOrWhiteSpace(text[begins..from]) && to < text.Length && text[to] is '\r' or '\n') { from = begins; to = text.IndexOf('\n', to) + 1; }
                result.Remove(Shift(from), to - from);
            }
            return result.ToString();
        }

        (double?, string?) Measure(AssemblyIr built)
        {
            double? best = null; string? who = null; var shared = new AssemblyDistances(built, geometry, surfaces);
            foreach (var run in routed.DistinctBy(r => r.Owner))
            {
                var of = built.Instances.Single(i => i.Path.ToString() == run.Path); var world = Transform3D.FromRowMajor(of.ResolvedTransform!.Matrix);
                foreach (var piece in distances.Pieces(alsoWithoutSolid: false).Where(p => !of.Centreline!.EndsAt.Any(e => AssemblyClearance.Within(p, e)) && !Touched(run.Owner, p.Path.ToString())))
                    if (distances.To(piece) is { } to && AssemblyClearance.Least(of.Centreline!, world, to, best ?? double.MaxValue, shared.Shared(of, piece, clearance)) is var (d, _) && (best is null || d < best)) (best, who) = (d, piece.Path.ToString());
            }
            return (best is { } b_ ? Math.Round(b_, 3) : null, who);
        }
    }

    private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;
    private static string Inv(FormattableString text) => FormattableString.Invariant(text);
    private static string N(double value) => (Math.Round(value, 6) + 0.0).ToString("0.######", Culture) + "mm";
    private static Vector3D Unit(Vector3D v) => v / v.Length;
    private static Vector3D Snap(Vector3D v) => new(Math.Round(v.X), Math.Round(v.Y), Math.Round(v.Z));
    private static Point3D Last(Path3Step step) => step.Until ?? step.At;
    private static string Messages(IReadOnlyList<AssemblyDiagnostic> diagnostics) => string.Join("\n", diagnostics.Where(d => d.Severity == AssemblyDiagnosticSeverity.Error).Select(d => d.Code + ": " + d.Message));

    /// <summary>The contacts that can speak of an owner's parts: its own, and those of the whole assembly.</summary>
    private static IEnumerable<(string Scope, string Root, IReadOnlyList<AssemblyContactSource> Contacts)> Contacts(AssemblySource source, string owner)
    {
        yield return (source.Root.Name, source.Root.Name, source.Contacts);
        var member = owner.Split('.').Skip(1).Aggregate((AssemblyMemberSource?)source.Root, (m, n) => m?.Children.FirstOrDefault(c => c.Name == n));
        if (member is not null && source.AssemblyDefinitions?.FirstOrDefault(d => d.DefinitionIdentity == member.DefinitionIdentity || d.Name == member.DefinitionIdentity) is { } definition) yield return (owner, definition.LocalRoot.Name, definition.Contacts);
    }

    /// <summary>A side of a contact may be written with the name of its assembly in front, or without.</summary>
    private static string Full(string scope, string root, string side) => scope + "." + (side.StartsWith(root + ".", StringComparison.Ordinal) ? side[(root.Length + 1)..] : side);

    /// <summary>The source without some of its parts, and without what is said of them.</summary>
    private static AssemblySource Prune(AssemblySource source, IReadOnlySet<string> away)
    {
        if (away.Count == 0) return source;
        return source with { Root = Visit(source.Root, source.Root.Name), Contacts = source.Contacts.Where(c => !c.A.Concat(c.B).Any(side => away.Any(p => (Full(source.Root.Name, source.Root.Name, side) + ".").StartsWith(p + ".", StringComparison.Ordinal)))).ToArray() };
        AssemblyMemberSource Visit(AssemblyMemberSource member, string at) => member with
        {
            Children = member.Children.Where(c => !away.Contains(at + "." + c.Name)).Select(c => Visit(c, at + "." + c.Name)).ToArray(),
            Clearances = member.Clearances.Where(c => !away.Contains(at + "." + c.Of)).ToArray(),
        };
    }
}
