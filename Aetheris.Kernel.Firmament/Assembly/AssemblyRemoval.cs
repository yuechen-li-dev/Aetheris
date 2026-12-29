using Aetheris.Kernel.Core.Judgment;
using Aetheris.Semantics;
using static Aetheris.Kernel.Firmament.Assembly.AssemblyPullSweep;

namespace Aetheris.Kernel.Firmament.Assembly;

public sealed record AssemblyPull(string Path, string Direction)
{
    public AssemblyDriveTool? Tool { get; init; }
}
public sealed record AssemblyPlanRequest(string Name, string Base, bool Required, IReadOnlyList<AssemblyPull> Prefix,
    SemanticSourceSpan? SourceSpan = null);
public sealed record AssemblyBlock(string Part, string Direction, string Obstacle);
public sealed record AssemblyRemovalStep(string Id, string Path, string Direction, double[] OffsetMm);
public sealed record AssemblyRemovalResult(string Status, string Base, string Message,
    IReadOnlyList<AssemblyRemovalStep> Steps, IReadOnlyList<AssemblyBlock> Blocks)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<AssemblyToolCheck>? ToolChecks { get; init; }
}

/// <summary>Only rigid, independent parts and straight principal-axis translations.
/// A part that leaves removes constraints, so choosing a feasible move cannot close
/// another part's exit. Assembly is the exact time reversal of the removal sequence.</summary>
public static class AssemblyRemoval
{
    internal static readonly string[] Directions = ["+X","-X","+Y","-Y","+Z","-Z"];
    private sealed record Move(Part Part, int Direction);
    private sealed record Choice(Move Move, Part? Obstacle, double Score);

    /// <summary>Bound opportunistic planning to small, unposed viewer builds. Authored
    /// plans are always evaluated by the compiler, including on larger assemblies.</summary>
    public static AssemblyDisplayMeshDocument PrepareViewer(AssemblyDisplayMeshDocument mesh)
    {
        if (mesh.RemovalPlan != null || mesh.Occurrences.Count(o => o.DefinitionId != null) is < 2 or > 16 ||
            mesh.Definitions.Any(d => d.Prism != null) || mesh.Definitions.Sum(d => (long)d.Indices.Length) > 150_000)
            return mesh;
        return mesh with { RemovalPlan = Plan(mesh) };
    }

    public static AssemblyRemovalResult Plan(AssemblyDisplayMeshDocument document, AssemblyPlanRequest? request = null)
    {
        string anchor = request?.Base ?? "";
        var blocks = new List<AssemblyBlock>();
        var checks = new List<AssemblyToolCheck>();
        AssemblyRemovalResult Stop(string message, string status = "Unresolved") => new(status, anchor, message, [], blocks)
            { ToolChecks = checks.Count == 0 ? null : checks };
        var items = document.Occurrences.Where(o => o.DefinitionId != null).OrderBy(o => o.Path, StringComparer.Ordinal).ToArray();
        if (items.Length is < 2 or > 48) return Stop("Check a rigid assembly with 2 to 48 separate part occurrences.");
        if (request != null && (!items.Any(i => i.Path == anchor) || request.Prefix.Count >= items.Length))
            return Stop("Choose a valid fixed base and leave it in place.");
        var definitions = document.Definitions.ToDictionary(d => d.Id);
        if (items.Any(o => !definitions.ContainsKey(o.DefinitionId!)) ||
            items.Sum(o => (long)definitions[o.DefinitionId!].Indices.Length) > 3 * 180_000)
            return Stop("Check a smaller assembly with complete geometry and at most 180,000 triangles.");
        try
        {
            var parts = items.Select(o => new Part(o, definitions[o.DefinitionId!])).ToArray();
            var remaining = parts.ToList();
            var budget = new Budget();
            var moves = new List<Move>();
            var masks = new Dictionary<(Part,Part,int),int>();
            var extent = Enumerable.Range(0,3).Select(k => parts.Max(p => p.High[k]) - parts.Min(p => p.Low[k])).ToArray();
            double scale = extent.Max();
            if (scale < 1e-5 || !double.IsFinite(scale)) return Stop("Assembly extent is outside the supported range.");

            bool Stops(Part a, Part b, int d)
            {
                int axis = d/2;
                if (!masks.TryGetValue((a,b,axis), out int mask))
                {
                    mask = Blocked(a,b,axis,budget);
                    masks[(a,b,axis)] = mask;
                    masks[(b,a,axis)] = (mask >> 1) | ((mask & 1) << 1);
                }
                return (mask & (1 << (d%2))) != 0;
            }

            while (remaining.Count > 1)
            {
                var forced = request?.Prefix.ElementAtOrDefault(moves.Count);
                var candidates = new List<Choice>();
                foreach (var part in remaining)
                {
                    if (part.Item.Path == anchor || forced != null && part.Item.Path != forced.Path) continue;
                    for (int d = 0; d < 6; d++)
                    {
                        var obstacle = remaining.FirstOrDefault(o => o != part && Stops(part,o,d));
                        if (obstacle != null && (moves.Count == 0 || forced != null))
                            blocks.Add(new(part.Item.Path, Directions[d], obstacle.Item.Path));
                        if (forced != null && forced.Direction != Directions[d]) continue;
                        // Prefer short escapes on the thinnest axis, retain larger members as
                        // supports, and avoid changing approach side when equally accessible.
                        double diameter = Enumerable.Range(0,3).Max(k => part.High[k]-part.Low[k]);
                        double score = 3 - extent[d/2]/scale - diameter/scale
                            + (moves.LastOrDefault()?.Direction == d ? 0.15 : 0) + (d%2 == 0 ? 0.01 : 0);
                        candidates.Add(new(new(part,d), obstacle, score));
                    }
                }
                if (candidates.Count == 0) return Stop("Name a remaining non-base part and use +X, -X, +Y, -Y, +Z or -Z.");
                var options = candidates.Select((c,i) => new JudgmentCandidate<int>(
                    c.Move.Part.Item.Path + " " + Directions[c.Move.Direction], _ => c.Obstacle == null,
                    _ => c.Score, _ => "Blocked by " + c.Obstacle?.Item.Path, i)).ToArray();
                var decision = new JudgmentEngine<int>().Evaluate(moves.Count, options);
                if (decision.Selection is not { } selection)
                {
                    var first = candidates[0];
                    if (forced == null)
                        blocks = candidates.Select(c => new AssemblyBlock(c.Move.Part.Item.Path,
                            Directions[c.Move.Direction], c.Obstacle!.Item.Path)).ToList();
                    var other = Enumerable.Range(0,6).FirstOrDefault(d => remaining.All(o =>
                        o == first.Move.Part || !Stops(first.Move.Part,o,d)), -1);
                    string fix = other >= 0 ? $"Try {Directions[other]}." : forced != null ?
                        "Remove the obstruction first or change the base." :
                        "No remaining single part has a straight principal-axis exit. Check the base, rotating moves or subassemblies.";
                    return Stop($"{first.Move.Part.Item.Path} cannot leave along {Directions[first.Move.Direction]}: " +
                        $"{first.Obstacle!.Item.Path} blocks it. {fix}", "Blocked");
                }
                var move = candidates[Array.IndexOf(options, selection.Candidate)].Move;
                // Tool access is a property of this step. Earlier removals have left the
                // workspace. Display parking positions are not part of the product.
                if (forced?.Tool is { } tool)
                {
                    var check = AssemblyToolAccess.Check(tool, move.Part, move.Direction, remaining, budget);
                    if (check.Witness is { } witness)
                        check = check with { Witness = witness with { RemovedIds = moves.Select(m => m.Part.Item.Id).ToArray() } };
                    checks.Add(check);
                    if (check.Status != "Clear") return Stop(check.Message, check.Status);
                }
                moves.Add(move);
                remaining.Remove(move.Part);
            }
            anchor = remaining.Single().Item.Path;
            // Reserve parking positions in reverse. Earlier withdrawals go farther out.
            // Opposite/orthogonal rays stay outside this lane's original transverse bounds.
            var steps = new AssemblyRemovalStep[moves.Count];
            var parked = new List<(Move Move,double Far)>();
            for (int i = moves.Count-1; i >= 0; i--)
            {
                var move = moves[i];
                var part = move.Part;
                int d = move.Direction, axis = d/2, sign = d%2 == 0 ? 1 : -1;
                double Near(Part p) => sign > 0 ? p.Low[axis] : -p.High[axis];
                double Far(Part p) => sign > 0 ? p.High[axis] : -p.Low[axis];
                double stop = parts.Max(Far);
                foreach (var prior in parked.Where(p => p.Move.Direction == d))
                    if (Enumerable.Range(0,3).All(k => k == axis ||
                        part.Low[k] <= prior.Move.Part.High[k] && prior.Move.Part.Low[k] <= part.High[k]))
                        stop = Math.Max(stop, prior.Far);
                double distance = stop + 0.04*scale - Near(part);
                parked.Add((move, Far(part)+distance));
                var offset = new double[3];
                offset[axis] = sign*distance;
                steps[i] = new(part.Item.Id, part.Item.Path, Directions[d], offset);
            }
            return new("Complete", anchor, "Straight pulls checked on closed meshes. Nominal sliding contact allowed.", steps, blocks)
                { ToolChecks = checks.Count == 0 ? null : checks };
        }
        catch (Unresolved ex) { return Stop(ex.Message); }
    }
}
