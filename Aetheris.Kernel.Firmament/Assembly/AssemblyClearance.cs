using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.FirmamentV2;
using Aetheris.Kernel.Firmament.FirmamentV2.Syntax;
using Aetheris.Kernel.Firmament.Materializer;
using Aetheris.Semantics;

namespace Aetheris.Kernel.Firmament.Assembly;

/// <summary>A required distance round a tube or a pipe run, and the least that was found.</summary>
/// <param name="Nearest">The part that comes nearest. Null when there is nothing to compare with.</param>
public sealed record AssemblyClearanceIr(string Name, string Of, double RequiredMm, double? LeastMm, string? Nearest);

/// <param name="Against">Empty for everything but the parts that it ends at or is declared to touch.</param>
internal sealed record AssemblyClearanceSource(string Name, string Of, IReadOnlyList<string> Against, double RequiredMm, SemanticSourceSpan? Span);

/// <summary>The exact centreline of a tube, a wire or a pipe run in its own axes, and the parts whose ports it runs between.</summary>
internal sealed record AssemblyCentreline(IReadOnlyList<WireFormOperationAir> Operations, double RadiusMm, IReadOnlyList<string> EndsAt);

/// <summary><c>Require Clear => Clearance(Supply, [Motor, Frame]) >= 30mm</c>, inside an Assembly.</summary>
internal static class AssemblyClearance
{
    private const double Resolution = 1e-3;
    private const string Form = "Write Clearance(Supply, [Motor, Frame]) >= 30mm, or Clearance(Supply) >= 30mm for everything round it.";

    internal static bool Is(DeclarationSyntax d) => d is { Type.Name.Text: "Require", Body: null, Initializer: { } value } && Called(value);
    private static bool Called(ExpressionSyntax value) => value switch
    {
        CallSyntax { Target: ReferenceSyntax { Name.Text: "Clearance" } } => true,
        BinarySyntax b => Called(b.Left) || Called(b.Right),
        UnarySyntax u => Called(u.Operand),
        _ => false,
    };

    internal static IReadOnlyDictionary<string, IReadOnlyList<AssemblyClearanceSource>> Extract(DocumentSyntax document, ref string source, Func<FirmamentV2SourceSpan, SemanticSourceSpan?> map, List<AssemblyDiagnostic> diagnostics)
    {
        var found = new Dictionary<string, IReadOnlyList<AssemblyClearanceSource>>(StringComparer.Ordinal);
        if (!source.Contains("Clearance", StringComparison.Ordinal)) return found;
        var chars = source.ToCharArray();
        foreach (var owner in document.Statements.OfType<DeclarationSyntax>().Where(d => d is { Type.Name.Text: "Assembly" or "Subassembly", Body: not null, Name: not null }))
        {
            var root = owner.Body!.Statements.OfType<DeclarationSyntax>().FirstOrDefault(d => d.Occurrence)?.Name?.Text; var own = new List<AssemblyClearanceSource>();
            foreach (var require in owner.Body.Statements.OfType<DeclarationSyntax>().Where(Is))
            {
                for (var i = require.Span.Start; i < require.Span.Start + require.Span.Length; i++) if (chars[i] is not ('\r' or '\n')) chars[i] = ' ';
                if (Read(require, root) is { } read) own.Add(read);
                else diagnostics.Add(new("assembly-clearance-invalid", $"Require '{require.Name?.Text}' is not a clearance. {Form}") { SourceSpan = map(require.Span) });
            }
            if (own.Count > 0) found[owner.Name!.Text] = own;
        }
        source = new(chars); return found;

        AssemblyClearanceSource? Read(DeclarationSyntax require, string? root)
        {
            if (require.Name is null || require.Initializer is not BinarySyntax { Operator: BinaryOperator.GreaterEqual, Left: CallSyntax { Arguments: { Count: 1 or 2 } arguments }, Right: var least }
                || arguments.Any(a => a.Name is not null) || !FirmamentSyntaxValues.TryMeasure(least, "mm", out var mm) || !double.IsFinite(mm) || mm < 0) return null;
            string? Path(ExpressionSyntax e) => FirmamentSyntaxValues.Reference(e) is not { } path ? null : root is not null && path.StartsWith(root + ".", StringComparison.Ordinal) ? path[(root.Length + 1)..] : path;
            var against = arguments.Count == 1 ? [] : arguments[1].Value is SequenceSyntax { Kind: SequenceKind.List } list ? list.Items.Select(i => Path(i.Value)).ToArray() : [Path(arguments[1].Value)];
            return Path(arguments[0].Value) is not { } of || against.Any(p => p is null) || arguments.Count == 2 && against.Length == 0 ? null : new(require.Name.Text, of, against!, mm, map(require.Span));
        }
    }

    internal static IReadOnlyList<AssemblyClearanceIr> Measure(AssemblyIr ir, AssemblyExecutedGeometry geometry, AssemblyContactGeometry surfaces, List<AssemblyDiagnostic> diagnostics)
    {
        var result = new List<AssemblyClearanceIr>();
        if (!ir.Instances.Any(i => i.Clearances.Count > 0)) return result;
        var byPath = ir.Instances.ToDictionary(i => i.Path.ToString(), StringComparer.Ordinal); var distances = new AssemblyDistances(ir, geometry, surfaces);
        foreach (var scope in ir.Instances) foreach (var clearance in scope.Clearances)
        {
            void Error(string code, string message) => diagnostics.Add(new("assembly-clearance-" + code, message) { SourceSpan = clearance.Span });
            var name = scope.ParentStableId is null ? clearance.Name : scope.Path + "." + clearance.Name;
            AssemblyInstanceIr? Named(string path) => byPath.GetValueOrDefault(scope.Path + "." + path);
            if (Named(clearance.Of) is not { } of) { Error("unresolved", $"Require '{name}': there is no '{clearance.Of}' in this assembly."); continue; }
            if (of.Centreline is not { } centreline) { Error("not-a-tube", $"Require '{name}' measures round a tube, a wire or a pipe run that stands along a path, and '{clearance.Of}' is none. {Form}"); continue; }
            if (clearance.Against.FirstOrDefault(p => Named(p) is null) is { } missing) { Error("unresolved", $"Require '{name}': there is no '{missing}' in this assembly."); continue; }

            var touching = ir.Contacts.SelectMany(c => new[] { (c.AOccurrenceId, c.BOccurrenceId), (c.BOccurrenceId, c.AOccurrenceId) })
                .Where(p => Within(ir.Instances.Single(i => i.StableId == p.Item1), of.Path.ToString())).Select(p => p.Item2).ToHashSet(StringComparer.Ordinal);
            bool Meets(AssemblyInstanceIr part) => touching.Contains(part.StableId) || centreline.EndsAt.Any(e => Within(part, e));
            var pieces = distances.Pieces(alsoWithoutSolid: clearance.Against.Count > 0).Where(i => !Within(i, of.Path.ToString())).ToArray();
            if (clearance.Against.Count == 0) pieces = pieces.Where(p => !Meets(p) && !ir.Instances.Any(c => touching.Contains(c.StableId) && Within(c, p.Path.ToString()))).ToArray();
            else
            {
                pieces = pieces.Where(p => clearance.Against.Any(a => Within(p, scope.Path + "." + a))).ToArray();
                if (pieces.FirstOrDefault(Meets) is { } met) { Error("touches", $"Require '{name}': '{clearance.Of}' ends at '{met.Path}' or is in contact with it, so there is no distance to keep. Leave it out."); continue; }
            }

            var world = Transform3D.FromRowMajor(of.ResolvedTransform!.Matrix); var least = double.MaxValue; string? nearest = null; Point3D where = default; var failed = false;
            foreach (var piece in pieces)
            {
                if (distances.To(piece) is not { } to) { Error("not-measured", $"Require '{name}': '{piece.Path}' has no solid that can be meshed, so the distance to it is not known."); failed = true; break; }
                if (Least(centreline, world, to, least, distances.Shared(of, piece, clearance.RequiredMm)) is var (d, p) && d < least) (least, nearest, where) = (d, piece.Path.ToString(), p);
            }
            if (failed) continue;
            least = nearest is null ? least : Math.Max(0, least);
            result.Add(new(name, of.Path.ToString(), clearance.RequiredMm, nearest is null ? null : Math.Round(least, 3), nearest));
            if (nearest is not null && least < clearance.RequiredMm - Resolution)
                Error("short", FormattableString.Invariant($"Require '{name}': '{clearance.Of}' comes within {least:0.##} mm of '{nearest}' near [{where.X:0.#}, {where.Y:0.#}, {where.Z:0.#}], and {clearance.RequiredMm:0.###} mm is required."));
        }
        return result;
    }

    /// <summary>The least distance from a tube to a part, and where on the centreline. What is no less than <paramref name="least"/> is not looked at closely.</summary>
    internal static (double Mm, Point3D At) Least(AssemblyCentreline centreline, Transform3D world, Func<Point3D, double> to, double least, IReadOnlyList<(Point3D Middle, double Radius)>? leaving = null)
    {
        Point3D where = default;
        foreach (var operation in centreline.Operations)
        {
            // A distance changes no faster than the point moves, so a stretch that cannot come nearer is left alone.
            var open = new Stack<(double From, double To)>(); open.Push((0, 1));
            while (open.Count > 0)
            {
                var (from, until) = open.Pop(); var p = world.Apply(At(operation, (from + until) / 2)); var reach = (until - from) * operation.LengthMm / 2;
                // Round a fitting that both stand at, they cannot keep their distance.
                if (leaving is not null && leaving.Any(l => (p - l.Middle).Length + reach <= l.Radius)) continue;
                var d = to(p) - centreline.RadiusMm;
                if (leaving is not null && leaving.Any(l => (p - l.Middle).Length <= l.Radius + Resolution))
                { if (d - reach < least - Resolution && reach >= Resolution / 2) { open.Push((from, (from + until) / 2)); open.Push(((from + until) / 2, until)); } continue; }
                if (d < least) (least, where) = (d, p);
                if (d - reach >= least - Resolution || reach < Resolution / 2) continue;
                open.Push((from, (from + until) / 2)); open.Push(((from + until) / 2, until));
            }
        }
        return (least, where);
    }

    internal static bool Within(AssemblyInstanceIr part, string path) => part.Path.ToString() == path || part.Path.ToString().StartsWith(path + ".", StringComparison.Ordinal);

    internal static Point3D At(WireFormOperationAir operation, double t) => operation is WireBendAir bend
        ? bend.Center + WireFormAuthoring.Rotate(bend.StartRadial.ToVector(), bend.PlaneNormal.ToVector(), bend.AngleRadians * t) * bend.RadiusMm
        : operation.Input.Position + (operation.Output.Position - operation.Input.Position) * t;

    /// <summary>The exact distance from a point to one straight or bend of a centreline.</summary>
    internal static double To(WireFormOperationAir operation, Point3D p)
    {
        if (operation is not WireBendAir bend)
        {
            var along = operation.Output.Position - operation.Input.Position; var t = Math.Clamp((p - operation.Input.Position).Dot(along) / along.Dot(along), 0, 1);
            return (p - (operation.Input.Position + along * t)).Length;
        }
        var from = p - bend.Center; var n = bend.PlaneNormal.ToVector(); var flat = from - n * from.Dot(n); var u = bend.StartRadial.ToVector();
        var angle = Math.Atan2(flat.Dot(n.Cross(u)), flat.Dot(u));
        var ends = Math.Min((p - bend.Input.Position).Length, (p - bend.Output.Position).Length);
        return angle >= 0 && angle <= bend.AngleRadians && flat.Length > 1e-12 ? Math.Min(ends, (p - (bend.Center + flat * (bend.RadiusMm / flat.Length))).Length) : ends;
    }
}

/// <summary>How far a point of the assembly is from a part: from its centreline when it stands along a path, and otherwise from its mesh.</summary>
internal sealed class AssemblyDistances(AssemblyIr ir, AssemblyExecutedGeometry geometry, AssemblyContactGeometry surfaces)
{
    private readonly Dictionary<string, OverlapMesh?> meshes = new(StringComparer.Ordinal);

    /// <summary>What there is to keep away from. A run counts as one thing, by its centreline, and so do the parts of it.</summary>
    internal IEnumerable<AssemblyInstanceIr> Pieces(bool alsoWithoutSolid) =>
        ir.Instances.Where(i => i.Centreline is not null || i.Kind == AssemblyInstanceKind.Part && (alsoWithoutSolid || geometry.InstanceBodies.ContainsKey(i.StableId)))
            .Where(i => !ir.Instances.Any(r => r.Centreline is not null && r != i && AssemblyClearance.Within(i, r.Path.ToString())));

    internal Func<Point3D, double>? To(AssemblyInstanceIr piece)
    {
        var local = Transform3D.FromRowMajor(piece.ResolvedTransform!.Matrix).Inverse();
        if (piece.Centreline is { } other) return p => { var q = local.Apply(p); return other.Operations.Min(o => AssemblyClearance.To(o, q)) - other.RadiusMm; };
        var mesh = Mesh(piece);
        return mesh is null ? null : p => { var q = local.Apply(p); return mesh.Contains(q) ? 0 : mesh.Nearest(q).Distance; };
    }

    /// <summary>The fittings that two pipes both stand at, as a branch and its main do, and how far round them the pipes are still parting.</summary>
    internal IReadOnlyList<(Point3D Middle, double Radius)> Shared(AssemblyInstanceIr a, AssemblyInstanceIr b, double required)
    {
        if (a.Centreline is not { } one || b.Centreline is not { } two) return [];
        return Shared(one.EndsAt, two.EndsAt, required + one.RadiusMm + two.RadiusMm);
    }

    /// <param name="apart">How far the centrelines have to be from each other.</param>
    internal IReadOnlyList<(Point3D Middle, double Radius)> Shared(IReadOnlyList<string> one, IReadOnlyList<string> two, double apart)
    {
        var result = new List<(Point3D, double)>();
        foreach (var shared in one.Intersect(two, StringComparer.Ordinal))
        {
            var points = ir.Instances.Where(i => AssemblyClearance.Within(i, shared) && i.ResolvedTransform is not null && Mesh(i) is not null)
                .SelectMany(i => { var place = Transform3D.FromRowMajor(i.ResolvedTransform!.Matrix); return Mesh(i)!.Triangles.Select(t => place.Apply(t.A)); }).ToArray();
            // Two pipes that leave one machine side by side are not parting. Only a fitting on the path of one of them is what joins them.
            if (points.Length == 0 || ir.Instances.All(i => i.Station is null || i.Path.ToString() != shared)) continue;
            var (min, max) = AssemblyContactGeometry.Bounds(points); var middle = min + (max - min) * 0.5;
            result.Add((middle, Math.Max((max - min).Length / 2, apart)));
        }
        return result;
    }

    internal OverlapMesh? Mesh(AssemblyInstanceIr piece)
    {
        if (!meshes.TryGetValue(piece.DefinitionIdentity, out var mesh))
            meshes[piece.DefinitionIdentity] = mesh = geometry.DefinitionBodies.TryGetValue(piece.DefinitionIdentity, out var body) ? OverlapMesh.Create(body, f => surfaces.Patch(piece.DefinitionIdentity, f)) : null;
        return mesh;
    }
}
